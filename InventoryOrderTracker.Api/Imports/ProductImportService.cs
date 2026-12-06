using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using Microsoft.EntityFrameworkCore;
using InventoryOrderTracker.Api.Data;
using InventoryOrderTracker.Api.Models;
using InventoryOrderTracker.Api.Storage;

namespace InventoryOrderTracker.Api.Imports;

public record ImportedRow(int Row, string Sku, string Action, int? PreviousQuantity, int NewQuantity);

public record RejectedRow(int Row, string? Sku, IReadOnlyList<string> Errors);

public class ImportResult
{
    public int ImportId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public int TotalRows { get; set; }
    public int Inserted { get; set; }
    public int Updated { get; set; }
    public int Unchanged { get; set; }
    public int Rejected { get; set; }
    public int NetQuantityChange { get; set; }
    public List<ImportedRow> Applied { get; set; } = new();
    public List<RejectedRow> Errors { get; set; } = new();
}

/// <summary>Thrown when the file as a whole cannot be imported; no rows are applied.</summary>
public class ImportFileException : Exception
{
    public string Code { get; }

    public ImportFileException(string code, string message) : base(message)
    {
        Code = code;
    }
}

/// <summary>
/// Imports a CSV of products and stock levels:
/// 1. checks the file as a whole (text, header, size),
/// 2. stores the original in Blob Storage,
/// 3. validates each row and applies the good ones in one transaction, matching on SKU,
/// 4. stores a report of the rejected rows next to the original,
/// 5. records the batch with totals that reconcile: every row is counted exactly once.
/// </summary>
public class ProductImportService
{
    public const int MaxFileBytes = 1024 * 1024;
    public const int MaxRows = 5000;
    public const int MaxQuantity = 1_000_000;

    public const string Template =
        "Sku,Name,QuantityOnHand,ReorderThreshold\r\n" +
        "AMX-500,Amoxicillin 500mg,400,50\r\n" +
        "NEW-001,New Product Example,120,25\r\n";

    private static readonly string[] RequiredColumns = { "sku", "quantityonhand" };
    private static readonly string[] KnownColumns = { "sku", "name", "quantityonhand", "reorderthreshold" };

    private readonly AppDbContext _db;
    private readonly IFileStore _files;

    public ProductImportService(AppDbContext db, IFileStore files)
    {
        _db = db;
        _files = files;
    }

    public async Task<ImportResult> ImportAsync(string fileName, byte[] content, string uploadedBy, CancellationToken ct = default)
    {
        var parsed = Parse(content);

        var prefix = $"{DateTime.UtcNow:yyyy/MM}/{Guid.NewGuid():N}";
        await _files.SaveAsync(FileContainers.Imports, $"{prefix}/original.csv", new MemoryStream(content), "text/csv", ct);

        // The retrying execution strategy owns the transaction, so a transient failure
        // replays the whole batch instead of leaving half of it applied.
        var strategy = _db.Database.CreateExecutionStrategy();
        var result = await strategy.ExecuteAsync(() => ApplyAsync(parsed, fileName, prefix, uploadedBy, ct));

        if (result.Errors.Count > 0)
        {
            var report = BuildRejectedReport(parsed, result.Errors);
            await _files.SaveAsync(FileContainers.Imports, $"{prefix}/rejected.csv", new MemoryStream(report), "text/csv", ct);
        }

        return result;
    }

    // ---------- Step 1: read the file ----------

    private record ParsedRow(int Row, string Raw, string Sku, string Name, string Quantity, string Threshold);

    private record ParsedFile(string Header, List<ParsedRow> Rows);

    private static ParsedFile Parse(byte[] content)
    {
        if (content.Length == 0)
            throw new ImportFileException("EMPTY_FILE", "The file is empty.");
        if (content.Length > MaxFileBytes)
            throw new ImportFileException("FILE_TOO_LARGE", "The file is larger than 1 MB.");
        if (Array.IndexOf(content, (byte)0) >= 0)
            throw new ImportFileException("NOT_A_CSV", "The file is not a text CSV file.");

        using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        using var csv = new CsvReader(reader, new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            TrimOptions = TrimOptions.Trim,
            MissingFieldFound = null,   // short rows are reported per row, below
            BadDataFound = null,
        });

        if (!csv.Read() || !csv.ReadHeader() || csv.HeaderRecord is null)
            throw new ImportFileException("EMPTY_FILE", "The file is empty.");

        // "Quantity On Hand", "quantity_on_hand" and "QuantityOnHand" are all accepted.
        var columns = csv.HeaderRecord
            .Select((header, index) => (Key: NormalizeHeader(header), index))
            .Where(c => KnownColumns.Contains(c.Key))
            .GroupBy(c => c.Key)
            .ToDictionary(g => g.Key, g => g.First().index);

        var missing = RequiredColumns.Where(c => !columns.ContainsKey(c)).ToList();
        if (missing.Count > 0)
            throw new ImportFileException("INVALID_HEADER",
                "The header row must include the columns Sku and QuantityOnHand (Name and ReorderThreshold are optional).");

        var headerLine = csv.Parser.RawRecord.TrimEnd('\r', '\n');
        var rows = new List<ParsedRow>();
        while (csv.Read())
        {
            if (rows.Count == MaxRows)
                throw new ImportFileException("TOO_MANY_ROWS", $"The file has more than {MaxRows:N0} rows.");

            string Field(string key) =>
                columns.TryGetValue(key, out var index) ? csv.GetField(index) ?? string.Empty : string.Empty;

            rows.Add(new ParsedRow(
                Row: csv.Parser.Row,
                Raw: csv.Parser.RawRecord.TrimEnd('\r', '\n'),
                Sku: Field("sku"),
                Name: Field("name"),
                Quantity: Field("quantityonhand"),
                Threshold: Field("reorderthreshold")));
        }

        if (rows.Count == 0)
            throw new ImportFileException("EMPTY_FILE", "The file has a header row but no data rows.");

        return new ParsedFile(headerLine, rows);
    }

    private static string NormalizeHeader(string header) =>
        new string(header.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    // ---------- Step 3: validate and apply ----------

    private async Task<ImportResult> ApplyAsync(ParsedFile file, string fileName, string prefix, string uploadedBy, CancellationToken ct)
    {
        _db.ChangeTracker.Clear();
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        var skus = file.Rows.Select(r => r.Sku).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var existing = (await _db.Products.Where(p => skus.Contains(p.Sku)).ToListAsync(ct))
            .ToDictionary(p => p.Sku, StringComparer.OrdinalIgnoreCase);

        var result = new ImportResult { FileName = fileName, TotalRows = file.Rows.Count };
        var firstRowForSku = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var now = DateTime.UtcNow;

        foreach (var row in file.Rows)
        {
            var errors = new List<string>();

            if (row.Sku.Length == 0)
                errors.Add("Sku is required.");
            else if (row.Sku.Length > 50)
                errors.Add("Sku is longer than 50 characters.");
            else if (firstRowForSku.TryGetValue(row.Sku, out var firstRow))
                errors.Add($"Duplicate Sku: already on row {firstRow} of this file.");

            if (row.Name.Length > 200)
                errors.Add("Name is longer than 200 characters.");

            var quantity = ParseWholeNumber(row.Quantity, "QuantityOnHand", required: true, errors);
            var threshold = ParseWholeNumber(row.Threshold, "ReorderThreshold", required: false, errors);

            existing.TryGetValue(row.Sku, out var product);
            if (product is null && row.Sku.Length > 0 && row.Name.Length == 0)
                errors.Add("Name is required for a Sku that does not exist yet.");

            if (errors.Count > 0)
            {
                result.Errors.Add(new RejectedRow(row.Row, row.Sku.Length > 0 ? row.Sku : null, errors));
                continue;
            }

            firstRowForSku[row.Sku] = row.Row;

            if (product is null)
            {
                product = new Product
                {
                    Sku = row.Sku,
                    Name = row.Name,
                    QuantityOnHand = quantity!.Value,
                    ReorderThreshold = threshold ?? 0,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                _db.Products.Add(product);
                existing[row.Sku] = product;
                result.Applied.Add(new ImportedRow(row.Row, row.Sku, "Inserted", null, product.QuantityOnHand));
                result.NetQuantityChange += product.QuantityOnHand;
                continue;
            }

            // Blank Name or ReorderThreshold means "leave as it is".
            var previousQuantity = product.QuantityOnHand;
            var newName = row.Name.Length > 0 ? row.Name : product.Name;
            var newThreshold = threshold ?? product.ReorderThreshold;
            var changed = newName != product.Name || quantity != product.QuantityOnHand || newThreshold != product.ReorderThreshold;

            if (changed)
            {
                product.Name = newName;
                product.QuantityOnHand = quantity!.Value;
                product.ReorderThreshold = newThreshold;
                product.UpdatedAt = now;
            }

            result.Applied.Add(new ImportedRow(row.Row, product.Sku, changed ? "Updated" : "Unchanged", previousQuantity, product.QuantityOnHand));
            result.NetQuantityChange += product.QuantityOnHand - previousQuantity;
        }

        result.Inserted = result.Applied.Count(r => r.Action == "Inserted");
        result.Updated = result.Applied.Count(r => r.Action == "Updated");
        result.Unchanged = result.Applied.Count(r => r.Action == "Unchanged");
        result.Rejected = result.Errors.Count;

        var batch = new ImportBatch
        {
            FileName = fileName,
            BlobPrefix = prefix,
            UploadedBy = uploadedBy,
            UploadedAt = now,
            TotalRows = result.TotalRows,
            InsertedCount = result.Inserted,
            UpdatedCount = result.Updated,
            UnchangedCount = result.Unchanged,
            RejectedCount = result.Rejected,
            NetQuantityChange = result.NetQuantityChange,
        };
        _db.ImportBatches.Add(batch);

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        result.ImportId = batch.Id;
        return result;
    }

    /// <summary>Accepts "1200", " 1200 " and "1,200". Rejects decimals, negatives and text.</summary>
    private static int? ParseWholeNumber(string text, string column, bool required, List<string> errors)
    {
        if (text.Length == 0)
        {
            if (required) errors.Add($"{column} is required.");
            return null;
        }

        if (!int.TryParse(text, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var value))
        {
            errors.Add($"{column} must be a whole number of 0 or more (got '{Shorten(text)}').");
            return null;
        }

        if (value > MaxQuantity)
        {
            errors.Add($"{column} must be {MaxQuantity:N0} or less.");
            return null;
        }

        return value;
    }

    private static string Shorten(string text) => text.Length <= 20 ? text : text[..20] + "…";

    // ---------- Step 4: rejected-rows report ----------

    /// <summary>The original header and rejected lines, unchanged, with two columns in front: Row and Errors.</summary>
    private static byte[] BuildRejectedReport(ParsedFile file, List<RejectedRow> errors)
    {
        var rawByRow = file.Rows.ToDictionary(r => r.Row, r => r.Raw);
        var report = new StringBuilder();
        report.Append("Row,Errors,").Append(file.Header).Append("\r\n");
        foreach (var error in errors)
        {
            var reasons = string.Join(" ", error.Errors).Replace("\"", "\"\"");
            report.Append(error.Row).Append(",\"").Append(reasons).Append("\",").Append(rawByRow[error.Row]).Append("\r\n");
        }
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetBytes(report.ToString());
    }
}

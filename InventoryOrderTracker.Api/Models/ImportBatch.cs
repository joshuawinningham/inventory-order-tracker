namespace InventoryOrderTracker.Api.Models;

/// <summary>One uploaded product CSV file and what happened to its rows.</summary>
public class ImportBatch
{
    public int Id { get; set; }
    public string FileName { get; set; } = string.Empty;

    /// <summary>Folder in the imports container holding original.csv and, if any rows failed, rejected.csv.</summary>
    public string BlobPrefix { get; set; } = string.Empty;

    public string UploadedBy { get; set; } = string.Empty;
    public DateTime UploadedAt { get; set; }

    // TotalRows always equals the four counts below added together.
    public int TotalRows { get; set; }
    public int InsertedCount { get; set; }
    public int UpdatedCount { get; set; }
    public int UnchangedCount { get; set; }
    public int RejectedCount { get; set; }

    /// <summary>Units added to (or removed from) stock across every applied row.</summary>
    public int NetQuantityChange { get; set; }
}

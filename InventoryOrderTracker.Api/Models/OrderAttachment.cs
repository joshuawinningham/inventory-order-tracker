using System.Text.Json.Serialization;

namespace InventoryOrderTracker.Api.Models;

/// <summary>A file attached to an order. The bytes live in Blob Storage; this row describes them.</summary>
public class OrderAttachment
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }

    /// <summary>Generated blob name. Never built from user input and never sent to clients.</summary>
    [JsonIgnore]
    public string BlobName { get; set; } = string.Empty;

    public string UploadedBy { get; set; } = string.Empty;
    public DateTime UploadedAt { get; set; }

    [JsonIgnore]
    public Order Order { get; set; } = null!;
}

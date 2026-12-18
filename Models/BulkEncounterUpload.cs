using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace CTSHIPDashboard.Models;

public class BulkEncounterUpload
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int HmoId { get; set; }
    public int ProviderId { get; set; }
    [MaxLength(20)] public string EncounterLevel { get; set; } = "Primary";
    [MaxLength(20)] public string DateOrder { get; set; } = "DayFirst";
    [MaxLength(255)] public string FileName { get; set; } = "encounters.xlsx";
    [MaxLength(450)] public string CreatedByUserId { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public byte[] SourceWorkbook { get; set; } = [];
    public string RowsJson { get; set; } = "[]";
    public string Message { get; set; } = "Saved for later";
    public List<BulkEncounterUploadRow> ReadRows() => JsonSerializer.Deserialize<List<BulkEncounterUploadRow>>(RowsJson) ?? [];
    public void WriteRows(List<BulkEncounterUploadRow> rows) => RowsJson = JsonSerializer.Serialize(rows);
}

public class BulkEncounterUploadRow
{
    public int RowNumber { get; set; }
    public Dictionary<string, string> Values { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int? EncounterId { get; set; }
    public List<string> Notes { get; set; } = [];
}

public sealed record BulkEncounterUploadSummary(Guid Id, string FileName, string EncounterLevel, DateTime CreatedAt, string Message);

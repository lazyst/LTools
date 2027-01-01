using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;

namespace LTools.UnitConversion;

internal sealed class ConversionReport
{
    public int SchemaVersion { get; set; } = 1;
    public string Mode { get; set; } = "dry-run";
    public string ToolVersion { get; set; } = ToolInfo.Version;
    public string MappingHash { get; set; } = "";
    public string StartedAt { get; set; } = "";
    public string? BackupDir { get; set; }
    public string? Status { get; set; }
    public int Scanned { get; set; }
    public int Converted { get; set; }
    public int Unchanged { get; set; }
    public List<ManualItem> Manual { get; set; } = new();
    public List<SkippedItem> Skipped { get; set; } = new();
    public List<IssueItem> Issues { get; set; } = new();
    public List<FileReport> Files { get; set; } = new();
}

internal sealed class ManualItem
{
    public string File { get; set; } = "";
    public string Path { get; set; } = "";
    public string Unit { get; set; } = "";
    public string Issue { get; set; } = "";
    public string Suggestion { get; set; } = "";
}

internal sealed class SkippedItem
{
    public string File { get; set; } = "";
    public string Path { get; set; } = "";
    public string Unit { get; set; } = "";
    public string Reason { get; set; } = "";
}

internal sealed class IssueItem
{
    public string File { get; set; } = "";
    public string Path { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Message { get; set; } = "";
}

internal sealed class FileReport
{
    public string File { get; set; } = "";
    public string Status { get; set; } = "unchanged";
    public List<StepChange> Steps { get; set; } = new();
}

internal sealed class StepChange
{
    public string Path { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
}

internal sealed class BackupManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string ToolVersion { get; set; } = ToolInfo.Version;
    public string MappingHash { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string Root { get; set; } = "";
    public List<BackupEntry> Files { get; set; } = new();
}

internal sealed class BackupEntry
{
    public string Path { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
}

internal static class ToolInfo
{
    public const string Version = "1.0.0";

    public static readonly JsonSerializerOptions ReportJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static readonly JsonSerializerOptions BackupJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string SerializeReport(ConversionReport report) =>
        JsonSerializer.Serialize(report, ReportJson);
}

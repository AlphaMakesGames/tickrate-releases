namespace UnityTimeTracker.Models;

public class Session
{
    public long Id { get; set; }
    public long? ProjectId { get; set; }
    public string? StandaloneAppName { get; set; }
    public string? DetailLabel { get; set; }
    public string StartTime { get; set; } = string.Empty;
    public string EndTime { get; set; } = string.Empty;
    public long TotalActiveSeconds { get; set; }
    public long UnityEditorSeconds { get; set; }
    public long CodeIdeSeconds { get; set; }
    public long Art3DSeconds { get; set; }
    public long AudioSeconds { get; set; }
    public long ResearchDocsSeconds { get; set; }
    public string? Note { get; set; }
}

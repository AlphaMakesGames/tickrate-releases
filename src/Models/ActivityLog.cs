namespace UnityTimeTracker.Models;

public class ActivityLog
{
    public long Id { get; set; }
    public long SessionId { get; set; }
    public long? ProjectId { get; set; }
    public string BucketStart { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public long Seconds { get; set; }
    public string AppName { get; set; } = string.Empty;
    public string? StandaloneAppName { get; set; }
    public string? DetailLabel { get; set; }
}

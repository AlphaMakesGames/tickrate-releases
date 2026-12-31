namespace UnityTimeTracker.Models;

public class AppRule
{
    public long Id { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string? TitleKeyword { get; set; }
}

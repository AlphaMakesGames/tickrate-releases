namespace UnityTimeTracker.Models;

public class Project
{
    public long Id { get; set; }
    public string? ProjectGuid { get; set; }
    public string FolderPath { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string EngineName { get; set; } = "Unity";
    public string? UnityVersion { get; set; }
    public bool IsPinned { get; set; }
    public bool IsArchived { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string LastWorkedAt { get; set; } = string.Empty;
}

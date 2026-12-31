namespace UnityTimeTracker.Models;

public class TrackingStatusDto
{
    public bool IsTracking { get; set; }
    public bool IsPaused { get; set; }
    public int PauseRemainingSeconds { get; set; }
    public int IdleSeconds { get; set; }
    public int TrackingTier { get; set; }
    public ActiveProjectInfoDto? ActiveProject { get; set; }
    public string? StandaloneAppName { get; set; }
    public string? DetailLabel { get; set; }
    public string CurrentCategory { get; set; } = "Ignored";
    public string CurrentCategoryDisplayName { get; set; } = "Ignored";
    public string CurrentProcess { get; set; } = string.Empty;
    public string CurrentWindowTitle { get; set; } = string.Empty;
    public long SessionDurationSeconds { get; set; }
    public long TodayActiveSeconds { get; set; }
    public string LiveStatusText { get; set; } = "Idle";
}

public class ActiveProjectInfoDto
{
    public long Id { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string EngineName { get; set; } = "Unity";
    public string? UnityVersion { get; set; }
    public string FolderPath { get; set; } = string.Empty;
}

public class ProjectSummaryDto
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
    public long TotalActiveSeconds { get; set; }
    public long UnityEditorSeconds { get; set; }
    public long CodeIdeSeconds { get; set; }
    public long Art3DSeconds { get; set; }
    public long AudioSeconds { get; set; }
    public long ResearchDocsSeconds { get; set; }
    public int SessionCount { get; set; }
}

public class CategoryBreakdownDto
{
    public string Category { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string ColorHex { get; set; } = string.Empty;
    public long Seconds { get; set; }
    public double Percentage { get; set; }
}

public class HeatmapDayDto
{
    public string Date { get; set; } = string.Empty;
    public long Seconds { get; set; }
    public int Level { get; set; }
}

public class HourlyDistributionDto
{
    public int Hour { get; set; }
    public long Seconds { get; set; }
}

public class ProjectKpiDto
{
    public double TotalHours { get; set; }
    public double AverageSessionMinutes { get; set; }
    public int LongestStreakDays { get; set; }
    public int CurrentStreakDays { get; set; }
    public string TopTool { get; set; } = "None";
    public int TotalSessions { get; set; }
}

public class ProjectAnalyticsDto
{
    public ProjectSummaryDto Project { get; set; } = new();
    public ProjectKpiDto Kpi { get; set; } = new();
    public List<CategoryBreakdownDto> CategoryBreakdown { get; set; } = new();
    public List<HourlyDistributionDto> HourlyDistribution { get; set; } = new();
    public List<Session> RecentSessions { get; set; } = new();
}

public class MonthlyProjectTimeDto
{
    public long ProjectId { get; set; }
    public string ProjectName { get; set; } = string.Empty;
    public long Seconds { get; set; }
}

public class MonthlyBreakdownDto
{
    public string Month { get; set; } = string.Empty;
    public long TotalSeconds { get; set; }
    public List<MonthlyProjectTimeDto> Projects { get; set; } = new();
}

public class GlobalAnalyticsDto
{
    public long LifetimeSeconds { get; set; }
    public double LifetimeHours { get; set; }
    public int TotalProjects { get; set; }
    public int TotalSessions { get; set; }
    public int TotalActiveDays { get; set; }
    public int LongestStreakDays { get; set; }
    public int CurrentStreakDays { get; set; }
    public string MostProductiveDayOfWeek { get; set; } = "None";
    public List<CategoryBreakdownDto> CategoryTotals { get; set; } = new();
    public List<MonthlyBreakdownDto> MonthlyBreakdown { get; set; } = new();
    public List<MonthlyBreakdownDto> WeeklyBreakdown { get; set; } = new();
    public List<MonthlyBreakdownDto> DailyBreakdown { get; set; } = new();
    public List<HeatmapDayDto> Heatmap { get; set; } = new();
}

public class TrimSessionRequest
{
    public int? TrimLastMinutes { get; set; }
    public string? NewStartTime { get; set; }
    public string? NewEndTime { get; set; }
}

public class MergeProjectsRequest
{
    public long SourceProjectId { get; set; }
}

public class UpdateProjectRequest
{
    public string? DisplayName { get; set; }
    public bool? IsPinned { get; set; }
    public bool? IsArchived { get; set; }
}

public class CreateRuleRequest
{
    public string ProcessName { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string? TitleKeyword { get; set; }
}

public class UpdateSettingsRequest
{
    public int? IdleThresholdSeconds { get; set; }
    public int? Port { get; set; }
    public bool? BrowserKeywordFilterEnabled { get; set; }
    public bool? StartWithWindows { get; set; }
    public string? DisplayName { get; set; }
    public string? SupabaseUrl { get; set; }
    public string? SupabaseAnonKey { get; set; }
}

public class PauseTrackingRequest
{
    public int? DurationMinutes { get; set; }
}

public class CreativeFileStatDto
{
    public string DetailLabel { get; set; } = string.Empty;
    public long TotalSeconds { get; set; }
    public string LastWorkedAt { get; set; } = string.Empty;
}

public class CreativeAppSummaryDto
{
    public string AppName { get; set; } = string.Empty;
    public string Discipline { get; set; } = string.Empty;
    public string DisciplineColorHex { get; set; } = "#8b5cf6";
    public long TotalSeconds { get; set; }
    public string LastWorkedAt { get; set; } = string.Empty;
    public int SessionCount { get; set; }
    public List<CreativeFileStatDto> RecentFiles { get; set; } = new();
}

public class BundleCreativeFilesRequest
{
    public string StandaloneAppName { get; set; } = string.Empty;
    public List<string> DetailLabels { get; set; } = new();
    public long? TargetProjectId { get; set; }
    public string? NewProjectName { get; set; }
}

using System.Text.Json.Serialization;

namespace UnityTimeTracker.Models;

public class StreakStatsDto
{
    public int CurrentStreakDays { get; set; }
    public int LongestStreakDays { get; set; }
    public int RestShields { get; set; }
    public string? MilestoneBadge { get; set; }
    public bool TodayQualified { get; set; }
    public long TodaySeconds { get; set; }
}

public class DevLevelDto
{
    public int Level { get; set; } = 1;
    public long TotalSeconds { get; set; }
    public long SecondsIntoCurrentLevel { get; set; }
    public long SecondsPerLevel { get; set; } = 18000;
    public double ProgressPercent { get; set; }
}

public class AchievementTagDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Tooltip { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#cba6f7";
    public string IconType { get; set; } = "code";
    public string RequirementLabel { get; set; } = string.Empty;
    public bool IsAnimated { get; set; }
    public bool IsUnlocked { get; set; }
    public bool IsNaturallyUnlocked { get; set; }
    public bool IsEquipped { get; set; }
    public string? UnlockedAt { get; set; }
}

public class TopToolStatDto
{
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public long Seconds { get; set; }
}

public class GamificationSummaryDto
{
    public string FriendCode { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string JoinedAt { get; set; } = string.Empty;
    public bool IsCreator { get; set; }
    public StreakStatsDto Streak { get; set; } = new();
    public DevLevelDto DevLevel { get; set; } = new();
    public long WeekSeconds { get; set; }
    public long MonthSeconds { get; set; }
    public long TodaySeconds { get; set; }
    public string? EquippedTag { get; set; }
    public List<AchievementTagDto> Tags { get; set; } = new();
}

public class FriendEntry
{
    public string FriendCode { get; set; } = string.Empty;
    public string? Alias { get; set; }
    public string AddedAt { get; set; } = string.Empty;
}

public class UserStatsSyncPayload
{
    [JsonPropertyName("friend_code")]
    public string FriendCode { get; set; } = string.Empty;

    [JsonPropertyName("display_name")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("live_status")]
    public string LiveStatus { get; set; } = "Idle";

    [JsonPropertyName("current_activity")]
    public string CurrentActivity { get; set; } = string.Empty;

    [JsonPropertyName("is_online")]
    public bool IsOnline { get; set; }

    [JsonPropertyName("today_seconds")]
    public long TodaySeconds { get; set; }

    [JsonPropertyName("today_date")]
    public string TodayDate { get; set; } = string.Empty;

    [JsonPropertyName("week_seconds")]
    public long WeekSeconds { get; set; }

    [JsonPropertyName("week_key")]
    public string WeekKey { get; set; } = string.Empty;

    [JsonPropertyName("month_seconds")]
    public long MonthSeconds { get; set; }

    [JsonPropertyName("month_key")]
    public string MonthKey { get; set; } = string.Empty;

    [JsonPropertyName("total_seconds")]
    public long TotalSeconds { get; set; }

    [JsonPropertyName("current_streak")]
    public int CurrentStreak { get; set; }

    [JsonPropertyName("longest_streak")]
    public int LongestStreak { get; set; }

    [JsonPropertyName("dev_level")]
    public int DevLevel { get; set; } = 1;

    [JsonPropertyName("joined_at")]
    public string JoinedAt { get; set; } = string.Empty;

    [JsonPropertyName("equipped_tag")]
    public string? EquippedTag { get; set; }

    [JsonPropertyName("unlocked_tags")]
    public List<string> UnlockedTags { get; set; } = new();

    [JsonPropertyName("editor_seconds")]
    public long EditorSeconds { get; set; }

    [JsonPropertyName("code_seconds")]
    public long CodeSeconds { get; set; }

    [JsonPropertyName("art_seconds")]
    public long ArtSeconds { get; set; }

    [JsonPropertyName("audio_seconds")]
    public long AudioSeconds { get; set; }

    [JsonPropertyName("research_seconds")]
    public long ResearchSeconds { get; set; }

    [JsonPropertyName("top_tools")]
    public List<TopToolStatDto> TopTools { get; set; } = new();

    [JsonPropertyName("heatmap_days")]
    public Dictionary<string, long> HeatmapDays { get; set; } = new();

    [JsonPropertyName("updated_at")]
    public string UpdatedAt { get; set; } = string.Empty;
}

public class LegacyUserStatsSyncPayload
{
    [JsonPropertyName("friend_code")]
    public string FriendCode { get; set; } = string.Empty;

    [JsonPropertyName("display_name")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("live_status")]
    public string LiveStatus { get; set; } = "Idle";

    [JsonPropertyName("current_activity")]
    public string CurrentActivity { get; set; } = string.Empty;

    [JsonPropertyName("is_online")]
    public bool IsOnline { get; set; }

    [JsonPropertyName("today_seconds")]
    public long TodaySeconds { get; set; }

    [JsonPropertyName("today_date")]
    public string TodayDate { get; set; } = string.Empty;

    [JsonPropertyName("week_seconds")]
    public long WeekSeconds { get; set; }

    [JsonPropertyName("week_key")]
    public string WeekKey { get; set; } = string.Empty;

    [JsonPropertyName("total_seconds")]
    public long TotalSeconds { get; set; }

    [JsonPropertyName("current_streak")]
    public int CurrentStreak { get; set; }

    [JsonPropertyName("longest_streak")]
    public int LongestStreak { get; set; }

    [JsonPropertyName("dev_level")]
    public int DevLevel { get; set; } = 1;

    [JsonPropertyName("updated_at")]
    public string UpdatedAt { get; set; } = string.Empty;
}

public class LeaderboardUserDto
{
    public string FriendCode { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsSelf { get; set; }
    public bool IsOnlineNow { get; set; }
    public string LiveStatus { get; set; } = "Idle";
    public string CurrentActivity { get; set; } = string.Empty;
    public long TodaySeconds { get; set; }
    public long WeekSeconds { get; set; }
    public long MonthSeconds { get; set; }
    public long TotalSeconds { get; set; }
    public int CurrentStreak { get; set; }
    public int LongestStreak { get; set; }
    public string? MilestoneBadge { get; set; }
    public int DevLevel { get; set; } = 1;
    public bool IsCreator { get; set; }
    public string JoinedAt { get; set; } = string.Empty;
    public string? EquippedTag { get; set; }
    public List<string> UnlockedTags { get; set; } = new();
    public string UpdatedAt { get; set; } = string.Empty;
}

public class LeaderboardResponseDto
{
    public bool SupabaseConfigured { get; set; }
    public string? LastSyncAtUtc { get; set; }
    public string? LastSyncError { get; set; }
    public string Scope { get; set; } = "friends";
    public string Period { get; set; } = "weekly";
    public string CurrentWeekKey { get; set; } = string.Empty;
    public string CurrentWeekRangeLabel { get; set; } = string.Empty;
    public string CurrentMonthKey { get; set; } = string.Empty;
    public string CurrentMonthLabel { get; set; } = string.Empty;
    public LeaderboardUserDto Self { get; set; } = new();
    public List<LeaderboardUserDto> Entries { get; set; } = new();
    public List<LeaderboardUserDto> GlobalEntries { get; set; } = new();
    public List<LeaderboardUserDto> OnlinePresence { get; set; } = new();
}

public class PublicProfileDto
{
    public string FriendCode { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsSelf { get; set; }
    public bool IsOnlineNow { get; set; }
    public string LiveStatus { get; set; } = "Idle";
    public string CurrentActivity { get; set; } = string.Empty;
    public string JoinedAt { get; set; } = string.Empty;
    public int DevLevel { get; set; } = 1;
    public bool IsCreator { get; set; }
    public double LevelProgressPercent { get; set; }
    public int CurrentStreak { get; set; }
    public int LongestStreak { get; set; }
    public string? MilestoneBadge { get; set; }
    public long TotalSeconds { get; set; }
    public long MonthSeconds { get; set; }
    public long WeekSeconds { get; set; }
    public long TodaySeconds { get; set; }
    public string? EquippedTag { get; set; }
    public List<AchievementTagDto> Badges { get; set; } = new();
    public List<CategoryBreakdownDto> Categories { get; set; } = new();
    public List<TopToolStatDto> TopTools { get; set; } = new();
    public List<HeatmapDayDto> Heatmap { get; set; } = new();
}

public class AddFriendRequest
{
    public string FriendCode { get; set; } = string.Empty;
    public string? Alias { get; set; }
}

public class UpdateProfileRequest
{
    public string? DisplayName { get; set; }
    public string? SupabaseUrl { get; set; }
    public string? SupabaseAnonKey { get; set; }
}

public class EquipTagRequest
{
    public string? TagId { get; set; }
}

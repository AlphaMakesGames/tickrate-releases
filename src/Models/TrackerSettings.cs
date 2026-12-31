namespace UnityTimeTracker.Models;

public class TrackerSettings
{
    public int IdleThresholdSeconds { get; set; } = 300;
    public int Port { get; set; } = 5142;
    public bool BrowserKeywordFilterEnabled { get; set; } = false;
    public bool StartWithWindows { get; set; } = true;
    public string DisplayName { get; set; } = string.Empty;
    public string JoinedAt { get; set; } = string.Empty;
    public string? EquippedTag { get; set; }
    public string FriendCode { get; set; } = string.Empty;
    public string SupabaseUrl { get; set; } = "https://kcbcfffqkipxhhkakois.supabase.co";
    public string SupabaseAnonKey { get; set; } = "sb_publishable_N5BRmreLHy9C22kh5spRXw_siTubQ6y";
}

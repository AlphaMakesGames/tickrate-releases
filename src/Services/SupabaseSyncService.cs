using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using UnityTimeTracker.Models;

namespace UnityTimeTracker.Services;

public class SupabaseSyncService
{
    private readonly DatabaseService _db;
    private readonly TrackingService _tracking;
    private readonly GamificationService _gamification;
    private readonly HttpClient _http;

    private PeriodicTimer? _timer;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private string? _lastSyncAtUtc;
    private string? _lastSyncError;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public SupabaseSyncService(DatabaseService db, TrackingService tracking, GamificationService gamification)
    {
        _db = db;
        _tracking = tracking;
        _gamification = gamification;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    }

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        _timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        _loopTask = Task.Run(() => SyncLoopAsync(_cts.Token));
        Task.Run(() => SyncNowAsync());
    }

    public void Stop()
    {
        try
        {
            _cts?.Cancel();
            _loopTask?.Wait(2000);
        }
        catch { }
    }

    private async Task SyncLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && await _timer!.WaitForNextTickAsync(ct))
        {
            await SyncNowAsync();
        }
    }

    public UserStatsSyncPayload BuildSelfPayload(bool includeTestTags = false)
    {
        var settings = _db.GetAllSettings();
        var summary = _gamification.GetSummary();
        var status = _tracking.GetStatus();
        var (editorSec, codeSec, artSec, audioSec, researchSec) = _db.GetCumulativeCategoryTotals();
        var topTools = _db.GetTopSoftwareTools(10);
        var heatmapDays = _db.Get365DayHeatmapMap();

        bool isWorkingNow = status.IsTracking ||
                            (!status.IsPaused &&
                             !string.IsNullOrWhiteSpace(status.LiveStatusText) &&
                             !status.LiveStatusText.Equals("Idle", StringComparison.OrdinalIgnoreCase));

        string currentActivity = status.TrackingTier switch
        {
            1 when status.ActiveProject != null => $"{status.CurrentCategoryDisplayName} • {status.ActiveProject.DisplayName}",
            2 when !string.IsNullOrEmpty(status.StandaloneAppName) => $"{status.StandaloneAppName} ({status.DetailLabel ?? "Untitled"})",
            _ when isWorkingNow && !string.IsNullOrEmpty(status.StandaloneAppName) => $"{status.StandaloneAppName} ({status.DetailLabel ?? "Untitled"})",
            _ => status.IsPaused ? "Paused" : "Idle"
        };

        var syncableTags = summary.Tags
            .Where(t => includeTestTags ? t.IsUnlocked : t.IsNaturallyUnlocked)
            .Select(t => t.Id)
            .ToList();

        string? syncedEquippedTag = !string.IsNullOrWhiteSpace(summary.EquippedTag) &&
                                   syncableTags.Contains(summary.EquippedTag, StringComparer.OrdinalIgnoreCase)
            ? summary.EquippedTag
            : null;

        return new UserStatsSyncPayload
        {
            FriendCode = settings.FriendCode,
            DisplayName = string.IsNullOrWhiteSpace(settings.DisplayName) ? settings.FriendCode : settings.DisplayName,
            LiveStatus = status.LiveStatusText,
            CurrentActivity = currentActivity,
            IsOnline = isWorkingNow,
            TodaySeconds = summary.TodaySeconds,
            TodayDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            WeekSeconds = summary.WeekSeconds,
            WeekKey = GamificationService.GetCurrentIsoWeekKey(),
            MonthSeconds = summary.MonthSeconds,
            MonthKey = GamificationService.GetCurrentMonthKey(),
            TotalSeconds = summary.DevLevel.TotalSeconds,
            CurrentStreak = summary.Streak.CurrentStreakDays,
            LongestStreak = summary.Streak.LongestStreakDays,
            DevLevel = summary.DevLevel.Level,
            JoinedAt = summary.JoinedAt,
            EquippedTag = syncedEquippedTag,
            UnlockedTags = syncableTags,
            EditorSeconds = editorSec,
            CodeSeconds = codeSec,
            ArtSeconds = artSec,
            AudioSeconds = audioSec,
            ResearchSeconds = researchSec,
            TopTools = topTools,
            HeatmapDays = heatmapDays,
            UpdatedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
        };
    }

    public async Task<bool> SyncNowAsync()
    {
        var settings = _db.GetAllSettings();
        if (!IsConfigured(settings))
        {
            return false;
        }

        try
        {
            string baseUrl = settings.SupabaseUrl.TrimEnd('/');
            string anonKey = settings.SupabaseAnonKey.Trim();
            var payload = BuildSelfPayload(includeTestTags: false);

            string endpoint = $"{baseUrl}/rest/v1/user_stats?on_conflict=friend_code";
            string json = JsonSerializer.Serialize(payload, JsonOptions);

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            AddSupabaseHeaders(req, anonKey);
            req.Headers.Add("Prefer", "resolution=merge-duplicates,return=minimal");
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var res = await _http.SendAsync(req);
            if (!res.IsSuccessStatusCode)
            {
                string body = await res.Content.ReadAsStringAsync();

                if ((int)res.StatusCode == 400 && body.Contains("PGRST204", StringComparison.OrdinalIgnoreCase))
                {
                    var legacyPayload = ToLegacyPayload(payload);
                    using var retryReq = new HttpRequestMessage(HttpMethod.Post, endpoint);
                    AddSupabaseHeaders(retryReq, anonKey);
                    retryReq.Headers.Add("Prefer", "resolution=merge-duplicates,return=minimal");
                    retryReq.Content = new StringContent(JsonSerializer.Serialize(legacyPayload, JsonOptions), Encoding.UTF8, "application/json");
                    using var retryRes = await _http.SendAsync(retryReq);
                    if (retryRes.IsSuccessStatusCode)
                    {
                        _lastSyncAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                        _lastSyncError = null;
                        return true;
                    }
                }

                _lastSyncError = $"HTTP {(int)res.StatusCode}: {body}";
                return false;
            }

            _lastSyncAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            _lastSyncError = null;
            return true;
        }
        catch (Exception ex)
        {
            _lastSyncError = ex.Message;
            return false;
        }
    }

    public async Task<LeaderboardResponseDto> GetLeaderboardAsync(string scope = "friends", string period = "weekly")
    {
        scope = scope.Equals("everyone", StringComparison.OrdinalIgnoreCase) ? "everyone" : "friends";
        period = period.ToLowerInvariant() switch
        {
            "monthly" => "monthly",
            "alltime" => "alltime",
            _ => "weekly"
        };

        var settings = _db.GetAllSettings();
        bool configured = IsConfigured(settings);
        string currentWeekKey = GamificationService.GetCurrentIsoWeekKey();
        string currentMonthKey = GamificationService.GetCurrentMonthKey();
        string todayLocalStr = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var selfLocalPayload = BuildSelfPayload(includeTestTags: true);
        var selfDto = MapPayloadToLeaderboardUser(selfLocalPayload, isSelf: true, alias: null, currentWeekKey, currentMonthKey, todayLocalStr);
        selfDto.IsOnlineNow = true;

        var friendEntries = new List<LeaderboardUserDto> { selfDto };
        var globalEntries = new List<LeaderboardUserDto>();
        var friends = _db.GetFriends();

        if (configured)
        {
            await SyncNowAsync();

            string baseUrl = settings.SupabaseUrl.TrimEnd('/');
            string anonKey = settings.SupabaseAnonKey.Trim();

            if (friends.Count > 0)
            {
                try
                {
                    string codeList = string.Join(",", friends.Select(f => $"\"{f.FriendCode}\""));
                    string url = $"{baseUrl}/rest/v1/user_stats?friend_code=in.({Uri.EscapeDataString(codeList)})&select=*";

                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    AddSupabaseHeaders(req, anonKey);

                    using var res = await _http.SendAsync(req);
                    if (res.IsSuccessStatusCode)
                    {
                        string json = await res.Content.ReadAsStringAsync();
                        var rows = JsonSerializer.Deserialize<List<UserStatsSyncPayload>>(json, JsonOptions) ?? new();
                        var aliasMap = friends.ToDictionary(f => f.FriendCode, f => f.Alias, StringComparer.OrdinalIgnoreCase);

                        foreach (var row in rows.Where(IsSaneLeaderboardPayload))
                        {
                            if (row.FriendCode.Equals(selfLocalPayload.FriendCode, StringComparison.OrdinalIgnoreCase))
                                continue;

                            aliasMap.TryGetValue(row.FriendCode, out var alias);
                            friendEntries.Add(MapPayloadToLeaderboardUser(row, isSelf: false, alias: alias, currentWeekKey, currentMonthKey, todayLocalStr));
                        }
                    }
                    else
                    {
                        string body = await res.Content.ReadAsStringAsync();
                        _lastSyncError = $"Fetch failed ({(int)res.StatusCode}): {body}";
                    }
                }
                catch (Exception ex)
                {
                    _lastSyncError = ex.Message;
                }
            }

            if (scope == "everyone")
            {
                try
                {
                    string filterAndOrder = period switch
                    {
                        "monthly" => $"month_key=eq.{Uri.EscapeDataString(currentMonthKey)}&order=month_seconds.desc,total_seconds.desc&limit=50",
                        "weekly" => $"week_key=eq.{Uri.EscapeDataString(currentWeekKey)}&order=week_seconds.desc,total_seconds.desc&limit=50",
                        _ => "order=total_seconds.desc&limit=50"
                    };

                    string url = $"{baseUrl}/rest/v1/user_stats?select=*&{filterAndOrder}";
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    AddSupabaseHeaders(req, anonKey);

                    using var res = await _http.SendAsync(req);
                    if (!res.IsSuccessStatusCode && period == "monthly")
                    {
                        using var fallbackReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/rest/v1/user_stats?select=*&order=total_seconds.desc&limit=50");
                        AddSupabaseHeaders(fallbackReq, anonKey);
                        using var fallbackRes = await _http.SendAsync(fallbackReq);
                        if (fallbackRes.IsSuccessStatusCode)
                        {
                            string json = await fallbackRes.Content.ReadAsStringAsync();
                            var rows = JsonSerializer.Deserialize<List<UserStatsSyncPayload>>(json, JsonOptions) ?? new();
                            PopulateGlobalEntries(globalEntries, rows, selfDto, currentWeekKey, currentMonthKey, todayLocalStr);
                        }
                    }
                    else if (res.IsSuccessStatusCode)
                    {
                        string json = await res.Content.ReadAsStringAsync();
                        var rows = JsonSerializer.Deserialize<List<UserStatsSyncPayload>>(json, JsonOptions) ?? new();
                        PopulateGlobalEntries(globalEntries, rows, selfDto, currentWeekKey, currentMonthKey, todayLocalStr);
                    }
                    else
                    {
                        string body = await res.Content.ReadAsStringAsync();
                        _lastSyncError = $"Global fetch failed ({(int)res.StatusCode}): {body}";
                    }
                }
                catch (Exception ex)
                {
                    _lastSyncError = ex.Message;
                }
            }
        }

        if (globalEntries.Count == 0 && scope == "everyone")
        {
            globalEntries.Add(selfDto);
        }

        foreach (var f in friends)
        {
            if (!friendEntries.Any(e => e.FriendCode.Equals(f.FriendCode, StringComparison.OrdinalIgnoreCase)))
            {
                friendEntries.Add(new LeaderboardUserDto
                {
                    FriendCode = f.FriendCode,
                    DisplayName = !string.IsNullOrWhiteSpace(f.Alias) ? f.Alias : f.FriendCode,
                    IsSelf = false,
                    IsOnlineNow = false,
                    LiveStatus = configured ? "Not synced yet" : "Supabase not connected",
                    CurrentActivity = "Waiting for first sync",
                    DevLevel = 1
                });
            }
        }

        var onlinePresence = friendEntries
            .Where(e => e.IsOnlineNow && (!e.IsSelf || e.LiveStatus != "Idle"))
            .OrderByDescending(e => !e.IsSelf)
            .ThenByDescending(e => e.TodaySeconds)
            .ToList();

        return new LeaderboardResponseDto
        {
            SupabaseConfigured = configured,
            LastSyncAtUtc = _lastSyncAtUtc,
            LastSyncError = _lastSyncError,
            Scope = scope,
            Period = period,
            CurrentWeekKey = currentWeekKey,
            CurrentWeekRangeLabel = GamificationService.GetCurrentWeekRangeLabel(),
            CurrentMonthKey = currentMonthKey,
            CurrentMonthLabel = GamificationService.GetCurrentMonthLabel(),
            Self = selfDto,
            Entries = friendEntries,
            GlobalEntries = globalEntries,
            OnlinePresence = onlinePresence
        };
    }

    public async Task<PublicProfileDto?> GetPublicProfileAsync(string friendCodeOrSelf)
    {
        var settings = _db.GetAllSettings();
        bool isSelf = string.IsNullOrWhiteSpace(friendCodeOrSelf) ||
                      friendCodeOrSelf.Equals("self", StringComparison.OrdinalIgnoreCase) ||
                      friendCodeOrSelf.Equals(settings.FriendCode, StringComparison.OrdinalIgnoreCase);

        if (isSelf)
        {
            return BuildSelfPublicProfile();
        }

        if (!IsConfigured(settings))
        {
            return null;
        }

        try
        {
            string baseUrl = settings.SupabaseUrl.TrimEnd('/');
            string anonKey = settings.SupabaseAnonKey.Trim();
            string normalizedCode = friendCodeOrSelf.Trim().ToUpperInvariant();
            string url = $"{baseUrl}/rest/v1/user_stats?friend_code=eq.{Uri.EscapeDataString(normalizedCode)}&select=*";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            AddSupabaseHeaders(req, anonKey);

            using var res = await _http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return null;

            string json = await res.Content.ReadAsStringAsync();
            var rows = JsonSerializer.Deserialize<List<UserStatsSyncPayload>>(json, JsonOptions) ?? new();
            var row = rows.FirstOrDefault();
            if (row == null || !IsSaneLeaderboardPayload(row)) return null;

            return BuildRemotePublicProfile(row);
        }
        catch
        {
            return null;
        }
    }

    private PublicProfileDto BuildSelfPublicProfile()
    {
        var summary = _gamification.GetSummary();
        var status = _tracking.GetStatus();
        var global = _db.GetGlobalAnalytics();
        var topTools = _db.GetTopSoftwareTools(12);

        bool isSelfWorking = !status.IsPaused &&
                           !string.IsNullOrWhiteSpace(status.LiveStatusText) &&
                           !status.LiveStatusText.Equals("Idle", StringComparison.OrdinalIgnoreCase);

        return new PublicProfileDto
        {
            FriendCode = summary.FriendCode,
            DisplayName = summary.DisplayName,
            IsSelf = true,
            IsOnlineNow = true,
            IsCreator = summary.IsCreator,
            LiveStatus = status.LiveStatusText,
            CurrentActivity = status.TrackingTier switch
            {
                1 when status.ActiveProject != null => $"{status.CurrentCategoryDisplayName} • {status.ActiveProject.DisplayName}",
                2 when !string.IsNullOrEmpty(status.StandaloneAppName) => $"{status.StandaloneAppName} ({status.DetailLabel ?? "Untitled"})",
                _ when isSelfWorking && !string.IsNullOrEmpty(status.StandaloneAppName) => $"{status.StandaloneAppName} ({status.DetailLabel ?? "Untitled"})",
                _ => status.IsPaused ? "Paused" : "Idle"
            },
            JoinedAt = summary.JoinedAt,
            DevLevel = summary.DevLevel.Level,
            LevelProgressPercent = summary.DevLevel.ProgressPercent,
            CurrentStreak = summary.Streak.CurrentStreakDays,
            LongestStreak = summary.Streak.LongestStreakDays,
            MilestoneBadge = summary.Streak.MilestoneBadge,
            TotalSeconds = summary.DevLevel.TotalSeconds,
            MonthSeconds = summary.MonthSeconds,
            WeekSeconds = summary.WeekSeconds,
            TodaySeconds = summary.TodaySeconds,
            EquippedTag = summary.EquippedTag,
            Badges = summary.Tags,
            Categories = global.CategoryTotals,
            TopTools = topTools,
            Heatmap = global.Heatmap
        };
    }

    private static PublicProfileDto BuildRemotePublicProfile(UserStatsSyncPayload row)
    {
        string currentWeekKey = GamificationService.GetCurrentIsoWeekKey();
        string currentMonthKey = GamificationService.GetCurrentMonthKey();
        string todayLocalStr = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var userDto = MapPayloadToLeaderboardUser(row, isSelf: false, alias: null, currentWeekKey, currentMonthKey, todayLocalStr);
        var devLevel = GamificationService.CalculateDevLevel(userDto.TotalSeconds);

        const long ThousandH = 3_600_000L;
        const long TenThousandH = 36_000_000L;
        bool isCreator = DatabaseService.IsCreatorFriendCode(row.FriendCode);
        long maxDisc = Math.Max(row.EditorSeconds, Math.Max(row.CodeSeconds, Math.Max(row.ArtSeconds, Math.Max(row.AudioSeconds, row.ResearchSeconds))));

        var verifiedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (row.CodeSeconds >= ThousandH) verifiedSet.Add("0x3E8");
        if (row.ArtSeconds >= ThousandH) verifiedSet.Add("#FF00FF");
        if (row.AudioSeconds >= ThousandH) verifiedSet.Add("0dBFS");
        if (row.EditorSeconds >= ThousandH) verifiedSet.Add("World Origin");
        if (maxDisc >= TenThousandH) verifiedSet.Add("SINGULARITY");

        string? verifiedEquipped = !string.IsNullOrWhiteSpace(row.EquippedTag) && verifiedSet.Contains(row.EquippedTag)
            ? row.EquippedTag
            : null;

        var badges = DatabaseService.GetTagCatalogDefinitions();
        foreach (var b in badges)
        {
            b.IsNaturallyUnlocked = verifiedSet.Contains(b.Id);
            b.IsUnlocked = b.IsNaturallyUnlocked;
            b.IsEquipped = b.IsUnlocked && string.Equals(b.Id, verifiedEquipped, StringComparison.OrdinalIgnoreCase);
        }

        long catSum = row.EditorSeconds + row.CodeSeconds + row.ArtSeconds + row.AudioSeconds + row.ResearchSeconds;
        long denom = Math.Max(catSum, userDto.TotalSeconds);
        var categoryDefs = new[]
        {
            ("GameEditor", "Game Editor", "#3b82f6", row.EditorSeconds),
            ("CodeIDE", "Code / IDE", "#10b981", row.CodeSeconds),
            ("Art3D", "Art / 3D", "#8b5cf6", row.ArtSeconds),
            ("Audio", "Audio", "#ec4899", row.AudioSeconds),
            ("ResearchDocs", "Research / Docs", "#f59e0b", row.ResearchSeconds)
        };

        var categories = categoryDefs.Select(c => new CategoryBreakdownDto
        {
            Category = c.Item1,
            DisplayName = c.Item2,
            ColorHex = c.Item3,
            Seconds = c.Item4,
            Percentage = denom > 0 ? Math.Round((double)c.Item4 / denom * 100.0, 1) : 0.0
        }).ToList();

        DateTime oneYearAgo = DateTime.Now.Date.AddDays(-364);
        var heatmap = new List<HeatmapDayDto>(365);
        for (int i = 0; i < 365; i++)
        {
            DateTime d = oneYearAgo.AddDays(i);
            string key = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            long sec = row.HeatmapDays != null && row.HeatmapDays.TryGetValue(key, out long v) ? Math.Clamp(v, 0, 86400) : 0;
            int level = sec > 0 && sec < 1800 ? 1 :
                        sec >= 1800 && sec < 7200 ? 2 :
                        sec >= 7200 && sec < 14400 ? 3 :
                        sec >= 14400 ? 4 : 0;
            heatmap.Add(new HeatmapDayDto { Date = key, Seconds = sec, Level = level });
        }

        return new PublicProfileDto
        {
            FriendCode = userDto.FriendCode,
            DisplayName = userDto.DisplayName,
            IsSelf = false,
            IsOnlineNow = userDto.IsOnlineNow,
            LiveStatus = userDto.LiveStatus,
            CurrentActivity = userDto.CurrentActivity,
            JoinedAt = string.IsNullOrWhiteSpace(row.JoinedAt) ? row.UpdatedAt : row.JoinedAt,
            DevLevel = devLevel.Level,
            IsCreator = isCreator,
            LevelProgressPercent = devLevel.ProgressPercent,
            CurrentStreak = userDto.CurrentStreak,
            LongestStreak = userDto.LongestStreak,
            MilestoneBadge = userDto.MilestoneBadge,
            TotalSeconds = userDto.TotalSeconds,
            MonthSeconds = userDto.MonthSeconds,
            WeekSeconds = userDto.WeekSeconds,
            TodaySeconds = userDto.TodaySeconds,
            EquippedTag = verifiedEquipped,
            Badges = badges,
            Categories = categories,
            TopTools = row.TopTools ?? new(),
            Heatmap = heatmap
        };
    }

    private static void PopulateGlobalEntries(
        List<LeaderboardUserDto> globalEntries,
        List<UserStatsSyncPayload> rows,
        LeaderboardUserDto selfDto,
        string currentWeekKey,
        string currentMonthKey,
        string todayLocalStr)
    {
        foreach (var row in rows.Where(IsSaneLeaderboardPayload))
        {
            if (row.FriendCode.Equals(selfDto.FriendCode, StringComparison.OrdinalIgnoreCase))
            {
                globalEntries.Add(selfDto);
            }
            else
            {
                globalEntries.Add(MapPayloadToLeaderboardUser(row, isSelf: false, alias: null, currentWeekKey, currentMonthKey, todayLocalStr));
            }
        }
    }

    public static bool IsSaneLeaderboardPayload(UserStatsSyncPayload p)
    {
        if (string.IsNullOrWhiteSpace(p.FriendCode)) return false;
        if (p.TotalSeconds < 0 || p.TotalSeconds > 315_360_000L) return false;
        if (p.TodaySeconds < 0 || p.TodaySeconds > 86_400L) return false;
        if (p.WeekSeconds < 0 || p.WeekSeconds > 604_800L) return false;
        if (p.MonthSeconds < 0 || p.MonthSeconds > 2_678_400L) return false;
        if (p.CurrentStreak < 0 || p.CurrentStreak > 3650) return false;
        if (p.WeekSeconds > p.TotalSeconds + 60) return false;
        if (p.MonthSeconds > p.TotalSeconds + 60) return false;
        return true;
    }

    private static LeaderboardUserDto MapPayloadToLeaderboardUser(
        UserStatsSyncPayload p,
        bool isSelf,
        string? alias,
        string currentWeekKey,
        string currentMonthKey,
        string todayLocalStr)
    {
        bool isOnlineNow = false;
        if (DateTime.TryParse(p.UpdatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var updatedUtc))
        {
            isOnlineNow = (DateTime.UtcNow - updatedUtc.ToUniversalTime()).TotalMinutes <= 10.0;
        }

        long weekSec = p.WeekKey == currentWeekKey ? p.WeekSeconds : 0;
        long monthSec = p.MonthKey == currentMonthKey ? p.MonthSeconds : 0;
        long todaySec = p.TodayDate == todayLocalStr ? p.TodaySeconds : 0;

        int derivedLevel = GamificationService.CalculateDevLevel(p.TotalSeconds).Level;

        string? verifiedEquipped = p.EquippedTag;
        if (!string.IsNullOrWhiteSpace(verifiedEquipped))
        {
            const long ThousandH = 3_600_000L;
            const long TenThousandH = 36_000_000L;
            long maxDisc = Math.Max(p.EditorSeconds, Math.Max(p.CodeSeconds, Math.Max(p.ArtSeconds, Math.Max(p.AudioSeconds, p.ResearchSeconds))));

            bool allowed = verifiedEquipped switch
            {
                "0x3E8" => p.CodeSeconds >= ThousandH,
                "#FF00FF" => p.ArtSeconds >= ThousandH,
                "0dBFS" => p.AudioSeconds >= ThousandH,
                "World Origin" => p.EditorSeconds >= ThousandH,
                "SINGULARITY" => maxDisc >= TenThousandH,
                _ => false
            };
            if (!allowed) verifiedEquipped = null;
        }

        return new LeaderboardUserDto
        {
            FriendCode = p.FriendCode,
            DisplayName = !string.IsNullOrWhiteSpace(alias) ? alias : p.DisplayName,
            IsSelf = isSelf,
            IsCreator = DatabaseService.IsCreatorFriendCode(p.FriendCode),
            IsOnlineNow = isOnlineNow,
            LiveStatus = isOnlineNow ? p.LiveStatus : "Offline",
            CurrentActivity = isOnlineNow ? p.CurrentActivity : "Last seen " + FormatAge(p.UpdatedAt),
            TodaySeconds = todaySec,
            WeekSeconds = weekSec,
            MonthSeconds = monthSec,
            TotalSeconds = p.TotalSeconds,
            CurrentStreak = p.CurrentStreak,
            LongestStreak = p.LongestStreak,
            MilestoneBadge = GamificationService.GetMilestoneBadge(p.CurrentStreak),
            DevLevel = derivedLevel,
            JoinedAt = p.JoinedAt,
            EquippedTag = verifiedEquipped,
            UnlockedTags = p.UnlockedTags ?? new(),
            UpdatedAt = p.UpdatedAt
        };
    }

    private static LegacyUserStatsSyncPayload ToLegacyPayload(UserStatsSyncPayload p) => new()
    {
        FriendCode = p.FriendCode,
        DisplayName = p.DisplayName,
        LiveStatus = p.LiveStatus,
        CurrentActivity = p.CurrentActivity,
        IsOnline = p.IsOnline,
        TodaySeconds = p.TodaySeconds,
        TodayDate = p.TodayDate,
        WeekSeconds = p.WeekSeconds,
        WeekKey = p.WeekKey,
        TotalSeconds = p.TotalSeconds,
        CurrentStreak = p.CurrentStreak,
        LongestStreak = p.LongestStreak,
        DevLevel = p.DevLevel,
        UpdatedAt = p.UpdatedAt
    };

    private static string FormatAge(string isoUtc)
    {
        if (!DateTime.TryParse(isoUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
            return "recently";
        var mins = (int)Math.Max(1, (DateTime.UtcNow - dt.ToUniversalTime()).TotalMinutes);
        if (mins < 60) return $"{mins}m ago";
        int hrs = mins / 60;
        if (hrs < 24) return $"{hrs}h ago";
        return $"{hrs / 24}d ago";
    }

    private static bool IsConfigured(TrackerSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.SupabaseUrl) &&
        !string.IsNullOrWhiteSpace(settings.SupabaseAnonKey) &&
        settings.SupabaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static void AddSupabaseHeaders(HttpRequestMessage req, string anonKey)
    {
        req.Headers.Add("apikey", anonKey);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", anonKey);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }
}

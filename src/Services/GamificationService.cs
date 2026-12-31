using System.Globalization;
using UnityTimeTracker.Models;

namespace UnityTimeTracker.Services;

public class GamificationService
{
    private readonly DatabaseService _db;

    public GamificationService(DatabaseService db)
    {
        _db = db;
    }

    public GamificationSummaryDto GetSummary(DateTime? nowLocalOverride = null)
    {
        DateTime nowLocal = nowLocalOverride ?? DateTime.Now;
        DateTime todayLocal = nowLocal.Date;

        var settings = _db.GetAllSettings();
        var (totalAllTimeSeconds, dailySeconds) = _db.GetGamificationTimeTotals();

        var streak = CalculateForgivingStreak(dailySeconds, todayLocal);

        long todaySeconds = dailySeconds.GetValueOrDefault(todayLocal);
        int daysSinceMonday = (7 + (todayLocal.DayOfWeek - DayOfWeek.Monday)) % 7;
        DateTime weekStart = todayLocal.AddDays(-daysSinceMonday);
        long weekSeconds = 0;
        for (int i = 0; i < 7; i++)
        {
            weekSeconds += dailySeconds.GetValueOrDefault(weekStart.AddDays(i));
        }

        DateTime monthStart = new DateTime(todayLocal.Year, todayLocal.Month, 1);
        DateTime monthEnd = monthStart.AddMonths(1);
        long monthSeconds = dailySeconds
            .Where(kv => kv.Key >= monthStart && kv.Key < monthEnd)
            .Sum(kv => kv.Value);

        var tags = _db.EvaluateAndGetTags(settings.FriendCode, settings.EquippedTag);
        string? equipped = tags.FirstOrDefault(t => t.IsEquipped)?.Id;

        return new GamificationSummaryDto
        {
            FriendCode = settings.FriendCode,
            DisplayName = settings.DisplayName,
            JoinedAt = string.IsNullOrWhiteSpace(settings.JoinedAt)
                ? DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
                : settings.JoinedAt,
            IsCreator = DatabaseService.IsCreatorFriendCode(settings.FriendCode),
            Streak = streak,
            DevLevel = CalculateDevLevel(totalAllTimeSeconds),
            WeekSeconds = weekSeconds,
            MonthSeconds = monthSeconds,
            TodaySeconds = todaySeconds,
            EquippedTag = equipped,
            Tags = tags
        };
    }

    public static StreakStatsDto CalculateForgivingStreak(Dictionary<DateTime, long> dailySeconds, DateTime todayLocal)
    {
        const long QualifyingSeconds = 1800;
        var qualifyingDays = dailySeconds
            .Where(kv => kv.Value >= QualifyingSeconds)
            .Select(kv => kv.Key.Date)
            .OrderBy(d => d)
            .ToList();

        long todaySec = dailySeconds.GetValueOrDefault(todayLocal.Date);
        bool todayQualified = todaySec >= QualifyingSeconds;

        if (qualifyingDays.Count == 0)
        {
            return new StreakStatsDto
            {
                CurrentStreakDays = 0,
                LongestStreakDays = 0,
                RestShields = 0,
                MilestoneBadge = null,
                TodayQualified = false,
                TodaySeconds = todaySec
            };
        }

        DateTime firstDay = qualifyingDays[0];
        DateTime yesterday = todayLocal.Date.AddDays(-1);

        int streak = 0;
        int longest = 0;
        int shields = 0;
        int consecutiveForShield = 0;

        for (DateTime d = firstDay; d <= yesterday; d = d.AddDays(1))
        {
            if (dailySeconds.TryGetValue(d, out long sec) && sec >= QualifyingSeconds)
            {
                streak++;
                consecutiveForShield++;
                if (consecutiveForShield >= 5)
                {
                    shields = Math.Min(2, shields + 1);
                    consecutiveForShield = 0;
                }
                if (streak > longest) longest = streak;
            }
            else
            {
                if (shields > 0)
                {
                    shields--;
                    consecutiveForShield = 0;
                }
                else
                {
                    streak = 0;
                    consecutiveForShield = 0;
                }
            }
        }

        if (todayQualified)
        {
            streak++;
            consecutiveForShield++;
            if (consecutiveForShield >= 5)
            {
                shields = Math.Min(2, shields + 1);
                consecutiveForShield = 0;
            }
            if (streak > longest) longest = streak;
        }

        return new StreakStatsDto
        {
            CurrentStreakDays = streak,
            LongestStreakDays = longest,
            RestShields = shields,
            MilestoneBadge = GetMilestoneBadge(streak),
            TodayQualified = todayQualified,
            TodaySeconds = todaySec
        };
    }

    public static string? GetMilestoneBadge(int streakDays)
    {
        if (streakDays >= 60) return "60d";
        if (streakDays >= 30) return "30d";
        if (streakDays >= 14) return "14d";
        if (streakDays >= 7) return "7d";
        if (streakDays >= 3) return "3d";
        return null;
    }

    public static DevLevelDto CalculateDevLevel(long totalSeconds)
    {
        const long SecondsPerLevel = 18000;
        int level = 1 + (int)(totalSeconds / SecondsPerLevel);
        long intoLevel = totalSeconds % SecondsPerLevel;
        double pct = Math.Round((double)intoLevel / SecondsPerLevel * 100.0, 1);

        return new DevLevelDto
        {
            Level = level,
            TotalSeconds = totalSeconds,
            SecondsIntoCurrentLevel = intoLevel,
            SecondsPerLevel = SecondsPerLevel,
            ProgressPercent = pct
        };
    }

    public static string GetCurrentIsoWeekKey(DateTime? localDateOverride = null)
    {
        DateTime d = (localDateOverride ?? DateTime.Now).Date;
        return $"{ISOWeek.GetYear(d)}-W{ISOWeek.GetWeekOfYear(d):D2}";
    }

    public static string GetCurrentWeekRangeLabel(DateTime? localDateOverride = null)
    {
        DateTime d = (localDateOverride ?? DateTime.Now).Date;
        int diff = (7 + (d.DayOfWeek - DayOfWeek.Monday)) % 7;
        DateTime mon = d.AddDays(-diff);
        DateTime sun = mon.AddDays(6);
        return $"{mon:MMM d} – {sun:MMM d}";
    }

    public static string GetCurrentMonthKey(DateTime? localDateOverride = null)
    {
        DateTime d = (localDateOverride ?? DateTime.Now).Date;
        return d.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }

    public static string GetCurrentMonthLabel(DateTime? localDateOverride = null)
    {
        DateTime d = (localDateOverride ?? DateTime.Now).Date;
        return d.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
    }
}

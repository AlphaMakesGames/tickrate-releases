using System.Diagnostics;
using System.Globalization;
using UnityTimeTracker.Common;
using UnityTimeTracker.Models;

namespace UnityTimeTracker.Services;

public class TrackingService
{
    private readonly DatabaseService _dbService;
    private readonly UnityProjectInspector _projectInspector;
    private readonly object _stateLock = new();

    private PeriodicTimer? _timer;
    private CancellationTokenSource? _cts;
    private Task? _timerTask;

    private bool _isRunning;
    private bool _isTracking;
    private bool _isPaused;
    private bool _isAfk;
    private DateTime? _pauseUntilUtc;
    private int _currentIdleSeconds;
    private int _trackingTier;

    private Project? _activeProject;
    private string? _activeStandaloneApp;
    private string? _activeDetailLabel;
    private string? _recentStandaloneApp;
    private string? _recentStandaloneDetail;
    private string? _recentStandaloneExe;
    private DateTime _lastStandaloneActiveUtc = DateTime.MinValue;
    private Session? _activeSession;
    private DateTime? _lastCommittedTickTime;

    private ActivityCategory _currentCategory = ActivityCategory.Ignored;
    private string _currentProcess = string.Empty;
    private string _currentWindowTitle = string.Empty;
    private long _todayActiveSecondsCache;
    private DateTime _lastTodayCacheRefresh = DateTime.MinValue;

    private readonly List<BufferedTick> _bufferedTicks = new();

    private TrackerSettings _settings = new();
    private List<AppRule> _rules = new();
    private string _lastBroadcastLiveStatus = "Idle";
    private DateTime _lastStatusSyncTriggerUtc = DateTime.MinValue;

    public event Action? OnLiveStatusChanged;

    private static readonly string[] DevKeywords = new[]
    {
        "unity", "c#", "csharp", "github", "stack overflow", "stackoverflow",
        "shader", "documentation", "blender", "aseprite", "gamedev", "unreal",
        "godot", "gamemaker", "gml", "gdscript", "blueprint", "visual studio",
        "hlsl", "glsl", "directx", "vulkan", "fmod", "audacity", "substance",
        "render", "scripting", "api", "git", "pull request", "issue", "r/unity3d", "r/gamedev"
    };

    private static readonly HashSet<string> KnownBrowsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "arc.exe", "vivaldi.exe"
    };

    public TrackingService(DatabaseService dbService)
    {
        _dbService = dbService;
        _projectInspector = new UnityProjectInspector();
        ReloadSettingsAndRules();
    }

    public void ReloadSettingsAndRules()
    {
        lock (_stateLock)
        {
            _settings = _dbService.GetAllSettings();
            _rules = _dbService.GetAllRules();
        }
    }

    public void Start()
    {
        lock (_stateLock)
        {
            if (_isRunning) return;
            _isRunning = true;
            _cts = new CancellationTokenSource();
            _timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            _timerTask = Task.Run(() => PollingLoopAsync(_cts.Token));
        }
    }

    public void StopAndFlush()
    {
        lock (_stateLock)
        {
            if (!_isRunning) return;
            _isRunning = false;
            _cts?.Cancel();
        }

        try
        {
            _timerTask?.Wait(3000);
        }
        catch { }

        lock (_stateLock)
        {
            FlushPendingTicks(flushAllIfNotAfk: true);
            if (_activeSession != null)
            {
                _dbService.UpdateSession(_activeSession);
                _activeSession = null;
            }
        }
    }

    public void Pause(TimeSpan? duration)
    {
        lock (_stateLock)
        {
            _isPaused = true;
            _pauseUntilUtc = duration.HasValue ? DateTime.UtcNow.Add(duration.Value) : null;
            FlushPendingTicks(flushAllIfNotAfk: true);
            if (_activeSession != null)
            {
                _dbService.UpdateSession(_activeSession);
                _activeSession = null;
            }
        }
    }

    public void Resume()
    {
        lock (_stateLock)
        {
            _isPaused = false;
            _pauseUntilUtc = null;
            _isAfk = false;
        }
    }

    private bool HasActiveStandalonePresence()
    {
        if (_isPaused || _isAfk || _trackingTier == 1) return false;
        if (string.IsNullOrEmpty(_recentStandaloneApp) || string.IsNullOrEmpty(_recentStandaloneExe)) return false;

        if ((DateTime.UtcNow - _lastStandaloneActiveUtc).TotalMinutes > 10.0) return false;

        return IsProcessRunning(_recentStandaloneExe);
    }

    private static bool IsProcessRunning(string exeName)
    {
        try
        {
            string procBase = exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? exeName[..^4]
                : exeName;
            if (string.IsNullOrWhiteSpace(procBase)) return false;
            var procs = Process.GetProcessesByName(procBase);
            try
            {
                return procs.Length > 0;
            }
            finally
            {
                foreach (var p in procs)
                {
                    try { p.Dispose(); } catch { }
                }
            }
        }
        catch
        {
            return false;
        }
    }

    private string BuildLiveStatusText(bool isActuallyTracking, bool hasStandalonePresence)
    {
        if (_isPaused) return "Paused";
        if (isActuallyTracking && _trackingTier == 1 && _activeProject != null)
        {
            return $"Tracking: {_activeProject.DisplayName}";
        }
        if (isActuallyTracking && _trackingTier == 2 && !string.IsNullOrEmpty(_activeStandaloneApp))
        {
            return $"Working: {_activeStandaloneApp}";
        }
        if (hasStandalonePresence && !string.IsNullOrEmpty(_recentStandaloneApp))
        {
            return $"Working: {_recentStandaloneApp}";
        }
        return "Idle";
    }

    public TrackingStatusDto GetStatus()
    {
        lock (_stateLock)
        {
            int pauseRemaining = 0;
            if (_isPaused && _pauseUntilUtc.HasValue)
            {
                pauseRemaining = Math.Max(0, (int)(_pauseUntilUtc.Value - DateTime.UtcNow).TotalSeconds);
            }

            long sessionDuration = _activeSession?.TotalActiveSeconds ?? 0;
            sessionDuration += _bufferedTicks.Where(t => IsSameTarget(_activeSession, t)).Sum(t => t.Seconds);

            if ((DateTime.UtcNow - _lastTodayCacheRefresh).TotalSeconds > 5)
            {
                _todayActiveSecondsCache = _dbService.GetTodayActiveSeconds();
                _lastTodayCacheRefresh = DateTime.UtcNow;
            }

            long totalToday = _todayActiveSecondsCache + _bufferedTicks.Sum(t => t.Seconds);

            bool isActuallyTracking = _isTracking && !_isPaused && !_isAfk;
            bool hasStandalonePresence = !isActuallyTracking && HasActiveStandalonePresence();

            return new TrackingStatusDto
            {
                IsTracking = isActuallyTracking,
                IsPaused = _isPaused,
                PauseRemainingSeconds = pauseRemaining,
                IdleSeconds = _currentIdleSeconds,
                TrackingTier = isActuallyTracking ? _trackingTier : 0,
                ActiveProject = _activeProject != null ? new ActiveProjectInfoDto
                {
                    Id = _activeProject.Id,
                    DisplayName = _activeProject.DisplayName,
                    EngineName = _activeProject.EngineName,
                    UnityVersion = _activeProject.UnityVersion,
                    FolderPath = _activeProject.FolderPath
                } : null,
                StandaloneAppName = isActuallyTracking ? _activeStandaloneApp : (hasStandalonePresence ? _recentStandaloneApp : null),
                DetailLabel = isActuallyTracking ? _activeDetailLabel : (hasStandalonePresence ? _recentStandaloneDetail : null),
                CurrentCategory = _currentCategory.ToString(),
                CurrentCategoryDisplayName = _currentCategory.GetDisplayName(),
                CurrentProcess = _currentProcess,
                CurrentWindowTitle = _currentWindowTitle,
                SessionDurationSeconds = sessionDuration,
                TodayActiveSeconds = totalToday,
                LiveStatusText = BuildLiveStatusText(isActuallyTracking, hasStandalonePresence)
            };
        }
    }

    private async Task PollingLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && await _timer!.WaitForNextTickAsync(ct))
        {
            try
            {
                ProcessTick();
            }
            catch
            {
            }
        }
    }

    private void ProcessTick()
    {
        lock (_stateLock)
        {
            if (_isPaused)
            {
                if (_pauseUntilUtc.HasValue && DateTime.UtcNow >= _pauseUntilUtc.Value)
                {
                    _isPaused = false;
                    _pauseUntilUtc = null;
                }
                else
                {
                    _isTracking = false;
                    _trackingTier = 0;
                    _currentCategory = ActivityCategory.Ignored;
                    return;
                }
            }

            uint idleMs = Win32Helper.GetIdleTimeMilliseconds();
            int idleSec = (int)(idleMs / 1000);
            _currentIdleSeconds = idleSec;
            int idleThreshold = _settings.IdleThresholdSeconds > 0 ? _settings.IdleThresholdSeconds : 300;

            if (idleSec >= idleThreshold)
            {
                DateTime lastInputTime = DateTime.UtcNow.AddSeconds(-idleSec);
                _bufferedTicks.RemoveAll(t => t.TimestampUtc > lastInputTime);

                FlushPendingTicks(flushAllIfNotAfk: false);

                if (_activeSession != null)
                {
                    _activeSession.EndTime = lastInputTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                    _dbService.UpdateSession(_activeSession);
                    _activeSession = null;
                }

                _isAfk = true;
                _isTracking = false;
                _trackingTier = 0;
                _recentStandaloneApp = null;
                _recentStandaloneDetail = null;
                _recentStandaloneExe = null;
                _currentCategory = ActivityCategory.Ignored;
                return;
            }

            if (_isAfk)
            {
                _isAfk = false;
            }

            var openProjects = _projectInspector.GetRunningProjects();
            var (fgPid, fgExe, fgTitle) = Win32Helper.GetForegroundProcessInfo();
            _currentProcess = fgExe;
            _currentWindowTitle = fgTitle;

            if (openProjects.Count > 0)
            {
                _activeStandaloneApp = null;
                _activeDetailLabel = null;

                OpenUnityProjectInfo targetProject;
                ActivityCategory category;

                var focusedUnityProject = openProjects.FirstOrDefault(p => p.ProcessId == fgPid);
                if (focusedUnityProject != null)
                {
                    _projectInspector.MarkProjectFocused(fgPid);
                    targetProject = focusedUnityProject;
                    category = ActivityCategory.GameEditor;
                }
                else
                {
                    targetProject = _projectInspector.GetMostRecentlyFocusedProject() ?? openProjects.First();
                    category = CategorizeProcess(fgExe, fgTitle);
                }

                _currentCategory = category;

                var dbProject = _dbService.GetOrCreateProject(
                    targetProject.FolderPath,
                    targetProject.ProjectName,
                    targetProject.UnityVersion,
                    targetProject.ProjectGuid,
                    targetProject.EngineName);

                _activeProject = dbProject;

                if (category.IsCountable())
                {
                    _trackingTier = 1;
                    _isTracking = true;
                    _bufferedTicks.Add(new BufferedTick
                    {
                        TimestampUtc = DateTime.UtcNow,
                        ProjectId = dbProject.Id,
                        Category = category,
                        AppName = fgExe,
                        Seconds = 2
                    });
                }
                else
                {
                    _trackingTier = 0;
                    _isTracking = false;
                }
            }
            else
            {
                _activeProject = null;

                var category = CategorizeProcess(fgExe, fgTitle);
                if (CreativeTitleParser.IsStandaloneEligible(category, fgExe))
                {
                    string standaloneApp = CreativeTitleParser.GetStandaloneAppName(fgExe);
                    string detailLabel = CreativeTitleParser.ParseDetailLabel(fgExe, fgTitle);

                    _activeStandaloneApp = standaloneApp;
                    _activeDetailLabel = detailLabel;
                    _recentStandaloneApp = standaloneApp;
                    _recentStandaloneDetail = detailLabel;
                    _recentStandaloneExe = fgExe;
                    _lastStandaloneActiveUtc = DateTime.UtcNow;
                    _currentCategory = category;
                    _trackingTier = 2;
                    _isTracking = true;

                    _bufferedTicks.Add(new BufferedTick
                    {
                        TimestampUtc = DateTime.UtcNow,
                        ProjectId = null,
                        StandaloneAppName = standaloneApp,
                        DetailLabel = detailLabel,
                        Category = category,
                        AppName = fgExe,
                        Seconds = 2
                    });
                }
                else
                {
                    _activeStandaloneApp = null;
                    _activeDetailLabel = null;
                    _currentCategory = ActivityCategory.Ignored;
                    _trackingTier = 0;
                    _isTracking = false;
                }
            }

            DateTime confirmedCutoff = DateTime.UtcNow.AddSeconds(-idleSec);
            CommitConfirmedTicks(confirmedCutoff);

            bool nowTracking = _isTracking && !_isPaused && !_isAfk;
            bool nowStandalonePresence = !nowTracking && HasActiveStandalonePresence();
            string currentLive = BuildLiveStatusText(nowTracking, nowStandalonePresence);
            if (!string.Equals(currentLive, _lastBroadcastLiveStatus, StringComparison.Ordinal))
            {
                _lastBroadcastLiveStatus = currentLive;
                if ((DateTime.UtcNow - _lastStatusSyncTriggerUtc).TotalSeconds >= 10)
                {
                    _lastStatusSyncTriggerUtc = DateTime.UtcNow;
                    OnLiveStatusChanged?.Invoke();
                }
            }
        }
    }

    private ActivityCategory CategorizeProcess(string exeName, string windowTitle)
    {
        if (string.IsNullOrWhiteSpace(exeName)) return ActivityCategory.Ignored;

        var rule = _rules.FirstOrDefault(r => r.ProcessName.Equals(exeName, StringComparison.OrdinalIgnoreCase));
        if (rule == null)
        {
            if (exeName.StartsWith("Godot", StringComparison.OrdinalIgnoreCase) &&
                !exeName.Contains("Crash", StringComparison.OrdinalIgnoreCase))
            {
                return ActivityCategory.GameEditor;
            }
            return ActivityCategory.Ignored;
        }

        var cat = ActivityCategoryExtensions.ParseCategory(rule.Category);
        if (cat == ActivityCategory.Ignored)
        {
            return ActivityCategory.Ignored;
        }

        bool isBrowser = KnownBrowsers.Contains(exeName);
        if (isBrowser || cat == ActivityCategory.ResearchDocs)
        {
            if (_settings.BrowserKeywordFilterEnabled)
            {
                bool matches = MatchesDevKeyword(windowTitle) ||
                               (!string.IsNullOrWhiteSpace(rule.TitleKeyword) && windowTitle.Contains(rule.TitleKeyword, StringComparison.OrdinalIgnoreCase));

                if (!matches)
                {
                    return ActivityCategory.Ignored;
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(rule.TitleKeyword))
        {
            if (!windowTitle.Contains(rule.TitleKeyword, StringComparison.OrdinalIgnoreCase))
            {
                return ActivityCategory.Ignored;
            }
        }

        return cat;
    }

    private static bool MatchesDevKeyword(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        foreach (var kw in DevKeywords)
        {
            if (title.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private void CommitConfirmedTicks(DateTime cutoffUtc)
    {
        var readyTicks = _bufferedTicks.Where(t => t.TimestampUtc <= cutoffUtc).ToList();
        if (readyTicks.Count == 0) return;

        foreach (var tick in readyTicks)
        {
            CommitSingleTick(tick);
            _bufferedTicks.Remove(tick);
        }

        if (_activeSession != null)
        {
            _dbService.UpdateSession(_activeSession);
        }
    }

    private void CommitSingleTick(BufferedTick tick)
    {
        string tickTimeIso = tick.TimestampUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        if (_activeSession != null && IsSameTarget(_activeSession, tick))
        {
            if (_lastCommittedTickTime.HasValue && (tick.TimestampUtc - _lastCommittedTickTime.Value).TotalMinutes >= 15)
            {
                _dbService.UpdateSession(_activeSession);
                _activeSession = _dbService.CreateSession(tick.ProjectId, tickTimeIso, tick.StandaloneAppName, tick.DetailLabel);
            }
        }
        else
        {
            if (_activeSession != null)
            {
                _dbService.UpdateSession(_activeSession);
                _activeSession = null;
            }

            Session? latest = tick.ProjectId.HasValue
                ? _dbService.GetLatestSessionForProject(tick.ProjectId.Value)
                : (!string.IsNullOrEmpty(tick.StandaloneAppName)
                    ? _dbService.GetLatestSessionForStandalone(tick.StandaloneAppName, tick.DetailLabel ?? string.Empty)
                    : null);

            if (latest != null && DateTime.TryParse(latest.EndTime, null, DateTimeStyles.RoundtripKind, out var lastEnd) &&
                (tick.TimestampUtc - lastEnd).TotalMinutes < 15)
            {
                _activeSession = latest;
            }
            else
            {
                _activeSession = _dbService.CreateSession(tick.ProjectId, tickTimeIso, tick.StandaloneAppName, tick.DetailLabel);
            }
        }

        _activeSession.TotalActiveSeconds += tick.Seconds;
        _activeSession.EndTime = tickTimeIso;

        switch (tick.Category)
        {
            case ActivityCategory.GameEditor: _activeSession.UnityEditorSeconds += tick.Seconds; break;
            case ActivityCategory.CodeIDE: _activeSession.CodeIdeSeconds += tick.Seconds; break;
            case ActivityCategory.Art3D: _activeSession.Art3DSeconds += tick.Seconds; break;
            case ActivityCategory.Audio: _activeSession.AudioSeconds += tick.Seconds; break;
            case ActivityCategory.ResearchDocs: _activeSession.ResearchDocsSeconds += tick.Seconds; break;
        }

        DateTime dt = tick.TimestampUtc;
        string bucketStart = new DateTime(dt.Year, dt.Month, dt.Day, dt.Hour, dt.Minute, 0, DateTimeKind.Utc)
            .ToString("yyyy-MM-ddTHH:mm:00Z", CultureInfo.InvariantCulture);

        _dbService.RecordActivity(
            _activeSession.Id,
            tick.ProjectId,
            bucketStart,
            tick.Category.ToString(),
            tick.Seconds,
            tick.AppName,
            tick.StandaloneAppName,
            tick.DetailLabel);

        _lastCommittedTickTime = tick.TimestampUtc;
    }

    private static bool IsSameTarget(Session? session, BufferedTick tick)
    {
        if (session == null) return false;

        if (tick.ProjectId.HasValue)
        {
            return session.ProjectId == tick.ProjectId;
        }

        return !session.ProjectId.HasValue &&
               string.Equals(session.StandaloneAppName, tick.StandaloneAppName, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(session.DetailLabel ?? string.Empty, tick.DetailLabel ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    private void FlushPendingTicks(bool flushAllIfNotAfk)
    {
        if (_bufferedTicks.Count == 0) return;

        if (flushAllIfNotAfk)
        {
            foreach (var tick in _bufferedTicks.ToList())
            {
                CommitSingleTick(tick);
                _bufferedTicks.Remove(tick);
            }
        }
        else
        {
            DateTime cutoff = DateTime.UtcNow.AddSeconds(-_currentIdleSeconds);
            CommitConfirmedTicks(cutoff);
        }

        if (_activeSession != null)
        {
            _dbService.UpdateSession(_activeSession);
        }
    }

    private class BufferedTick
    {
        public DateTime TimestampUtc { get; set; }
        public long? ProjectId { get; set; }
        public string? StandaloneAppName { get; set; }
        public string? DetailLabel { get; set; }
        public ActivityCategory Category { get; set; }
        public string AppName { get; set; } = string.Empty;
        public int Seconds { get; set; }
    }
}

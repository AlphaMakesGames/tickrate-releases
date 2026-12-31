using System.Globalization;
using System.Text.RegularExpressions;
using UnityTimeTracker.Common;
using UnityTimeTracker.Models;
using UnityTimeTracker.Services;
using Xunit;

namespace UnityTimeTracker.Tests;

public class TrackerTests : IDisposable
{
    private readonly string _tempDbPath;
    private readonly DatabaseService _db;

    public TrackerTests()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "UnityTimeTrackerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        _tempDbPath = Path.Combine(tempDir, "test_tracker.db");

        _db = new DatabaseService(_tempDbPath);
        _db.Initialize();
    }

    public void Dispose()
    {
        try
        {
            string dir = Path.GetDirectoryName(_tempDbPath)!;
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
        catch { }
    }

    [Fact]
    public void DatabaseInitialization_SeedsDefaultRulesAndSettings()
    {
        Assert.Empty(_db.GetAllProjectsSummary());
        Assert.Empty(_db.GetCreativeStudioSummary());

        var rules = _db.GetAllRules();
        Assert.NotEmpty(rules);
        Assert.Contains(rules, r => r.ProcessName.Equals("Unity.exe", StringComparison.OrdinalIgnoreCase) && r.Category == "GameEditor");
        Assert.Contains(rules, r => r.ProcessName.Equals("UnrealEditor.exe", StringComparison.OrdinalIgnoreCase) && r.Category == "GameEditor");
        Assert.Contains(rules, r => r.ProcessName.Equals("Godot.exe", StringComparison.OrdinalIgnoreCase) && r.Category == "GameEditor");
        Assert.Contains(rules, r => r.ProcessName.Equals("GameMaker.exe", StringComparison.OrdinalIgnoreCase) && r.Category == "GameEditor");
        Assert.Contains(rules, r => r.ProcessName.Equals("blender.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rules, r => r.ProcessName.Equals("ZBrush.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rules, r => r.ProcessName.Equals("Ableton Live.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rules, r => r.ProcessName.Equals("Code.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rules, r => r.ProcessName.Equals("WindowsTerminal.exe", StringComparison.OrdinalIgnoreCase) && r.Category == "CodeIDE");
        Assert.Contains(rules, r => r.ProcessName.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase) && r.Category == "CodeIDE");
        Assert.Contains(rules, r => r.ProcessName.Equals("pwsh.exe", StringComparison.OrdinalIgnoreCase) && r.Category == "CodeIDE");
        Assert.Contains(rules, r => r.ProcessName.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase) && r.Category == "CodeIDE");
        Assert.Contains(rules, r => r.Category == "Ignored" && r.ProcessName.Equals("Discord.exe", StringComparison.OrdinalIgnoreCase));

        var settings = _db.GetAllSettings();
        Assert.Equal(300, settings.IdleThresholdSeconds);
        Assert.Equal(5142, settings.Port);
        Assert.False(settings.BrowserKeywordFilterEnabled);
        Assert.True(settings.StartWithWindows);
    }

    [Fact]
    public void GetOrCreateProject_CreatesAndPreservesMovedRenamedFolders()
    {
        string originalPath = Path.Combine(Path.GetTempPath(), "MyGame_Old");
        string movedPath = Path.Combine(Path.GetTempPath(), "MyGame_Renamed");
        string guid = "guid-" + Guid.NewGuid().ToString("N");

        var p1 = _db.GetOrCreateProject(originalPath, "MyGame", "2022.3.10f1", guid);
        Assert.NotNull(p1);
        Assert.True(p1.Id > 0);
        Assert.Equal(guid, p1.ProjectGuid);

        var p2 = _db.GetOrCreateProject(movedPath, "MyGame_Renamed", "2022.3.11f1", guid);
        Assert.NotNull(p2);
        Assert.Equal(p1.Id, p2.Id);
        Assert.Equal(Path.GetFullPath(movedPath).TrimEnd(Path.DirectorySeparatorChar), p2.FolderPath);
        Assert.Equal("2022.3.11f1", p2.UnityVersion);
    }

    [Fact]
    public void SessionsAndActivityLogs_TrackAndTrimAccurately()
    {
        var proj = _db.GetOrCreateProject(Path.GetTempPath(), "TestProject", "6000.0.1f1", "guid-test-1");
        string startTime = DateTime.UtcNow.AddMinutes(-60).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        var session = _db.CreateSession(proj.Id, startTime);
        Assert.True(session.Id > 0);

        DateTime t = DateTime.Parse(startTime, CultureInfo.InvariantCulture).ToUniversalTime();
        for (int i = 0; i < 30; i++)
        {
            string bucket = t.AddMinutes(i).ToString("yyyy-MM-ddTHH:mm:00Z", CultureInfo.InvariantCulture);
            _db.RecordActivity(session.Id, proj.Id, bucket, "UnityEditor", 60, "Unity.exe");
            session.UnityEditorSeconds += 60;
            session.TotalActiveSeconds += 60;
        }
        for (int i = 30; i < 60; i++)
        {
            string bucket = t.AddMinutes(i).ToString("yyyy-MM-ddTHH:mm:00Z", CultureInfo.InvariantCulture);
            _db.RecordActivity(session.Id, proj.Id, bucket, "CodeIDE", 60, "Code.exe");
            session.CodeIdeSeconds += 60;
            session.TotalActiveSeconds += 60;
        }
        session.EndTime = t.AddMinutes(60).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        _db.UpdateSession(session);

        var savedSession = _db.GetSessionById(session.Id);
        Assert.NotNull(savedSession);
        Assert.Equal(3600, savedSession.TotalActiveSeconds);
        Assert.Equal(1800, savedSession.UnityEditorSeconds);
        Assert.Equal(1800, savedSession.CodeIdeSeconds);

        bool trimSuccess = _db.TrimSession(session.Id, 20, null, null);
        Assert.True(trimSuccess);

        var trimmed = _db.GetSessionById(session.Id);
        Assert.NotNull(trimmed);
        Assert.Equal(2400, trimmed.TotalActiveSeconds);
        Assert.Equal(1800, trimmed.UnityEditorSeconds);
        Assert.Equal(600, trimmed.CodeIdeSeconds);
    }

    [Fact]
    public void MergeProjects_ReassignsSessionsAndDeletesDuplicate()
    {
        var targetProj = _db.GetOrCreateProject(Path.Combine(Path.GetTempPath(), "Target"), "Target", "2022.3", "guid-target");
        var sourceProj = _db.GetOrCreateProject(Path.Combine(Path.GetTempPath(), "Source"), "Source", "2022.3", "guid-source");

        var s1 = _db.CreateSession(targetProj.Id, DateTime.UtcNow.AddHours(-3).ToString("o"));
        s1.TotalActiveSeconds = 3600;
        _db.UpdateSession(s1);

        var s2 = _db.CreateSession(sourceProj.Id, DateTime.UtcNow.AddHours(-1).ToString("o"));
        s2.TotalActiveSeconds = 1800;
        _db.UpdateSession(s2);

        bool merged = _db.MergeProjects(targetProj.Id, sourceProj.Id);
        Assert.True(merged);

        Assert.Null(_db.GetProjectById(sourceProj.Id));

        var checkS2 = _db.GetSessionById(s2.Id);
        Assert.NotNull(checkS2);
        Assert.Equal(targetProj.Id, checkS2.ProjectId);

        var targetSummary = _db.GetAllProjectsSummary().FirstOrDefault(p => p.Id == targetProj.Id);
        Assert.NotNull(targetSummary);
        Assert.Equal(2, targetSummary.SessionCount);
        Assert.Equal(5400, targetSummary.TotalActiveSeconds);
    }

    [Fact]
    public void ProjectAnalyticsAndHeatmap_GenerateAccurateMetrics()
    {
        var proj = _db.GetOrCreateProject(Path.Combine(Path.GetTempPath(), "AnalyticsProj"), "AnalyticsProj", "2022.3", "guid-analytics");
        var s = _db.CreateSession(proj.Id, DateTime.UtcNow.ToString("o"));
        s.TotalActiveSeconds = 7200;
        s.UnityEditorSeconds = 5400;
        s.Art3DSeconds = 1800;
        _db.UpdateSession(s);

        _db.RecordActivity(s.Id, proj.Id, DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:00Z"), "UnityEditor", 5400, "Unity.exe");
        _db.RecordActivity(s.Id, proj.Id, DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:00Z"), "Art3D", 1800, "blender.exe");

        var analytics = _db.GetProjectAnalytics(proj.Id);
        Assert.NotNull(analytics);
        Assert.Equal(2.0, analytics.Kpi.TotalHours);
        Assert.Equal("blender.exe", analytics.Kpi.TopTool);
        Assert.Equal(24, analytics.HourlyDistribution.Count);

        var globalAnalytics = _db.GetGlobalAnalytics();
        Assert.Equal(365, globalAnalytics.Heatmap.Count);

        var unityCat = analytics.CategoryBreakdown.First(c => c.Category == "GameEditor");
        Assert.Equal(75.0, unityCat.Percentage);
    }

    [Fact]
    public void CommandLineRegex_AccuratelyExtractsProjectPaths()
    {
        var regex = new Regex(@"-projectPath\s+(?:""([^""]+)""|'([^']*)'|([^\s]+))", RegexOptions.IgnoreCase);

        var m1 = regex.Match(@"C:\Program Files\Unity\Editor\Unity.exe -projectPath ""D:\Game Projects\Platformer 2D"" -hubSessionId 123");
        Assert.True(m1.Success);
        Assert.Equal(@"D:\Game Projects\Platformer 2D", m1.Groups[1].Value);

        var m2 = regex.Match(@"Unity.exe -projectPath 'C:\MyGame' -batchmode");
        Assert.True(m2.Success);
        Assert.Equal(@"C:\MyGame", m2.Groups[2].Value);

        var m3 = regex.Match(@"Unity.exe -projectPath D:\SimpleGame -logfile log.txt");
        Assert.True(m3.Success);
        Assert.Equal(@"D:\SimpleGame", m3.Groups[3].Value);
    }

    [Fact]
    public void ActivityCategoryExtensions_MapCorrectDisplayAndColors()
    {
        Assert.Equal("Game Editor", ActivityCategory.GameEditor.GetDisplayName());
        Assert.Equal(ActivityCategory.GameEditor, ActivityCategoryExtensions.ParseCategory("UnityEditor"));
        Assert.Equal(ActivityCategory.GameEditor, ActivityCategoryExtensions.ParseCategory("GameEditor"));
        Assert.Equal("#3b82f6", ActivityCategory.GameEditor.GetColorHex());
        Assert.True(ActivityCategory.GameEditor.IsCountable());

        Assert.Equal("Code / IDE", ActivityCategory.CodeIDE.GetDisplayName());
        Assert.Equal("#10b981", ActivityCategory.CodeIDE.GetColorHex());

        Assert.Equal("Ignored", ActivityCategory.Ignored.GetDisplayName());
        Assert.False(ActivityCategory.Ignored.IsCountable());
    }

    [Fact]
    public void AchievementTags_AndGlobalPeriods_EvaluateCorrectly()
    {
        var proj = _db.GetOrCreateProject(Path.Combine(Path.GetTempPath(), "TagProj"), "TagProj", "6000.0", "guid-tags");
        string now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        var s = _db.CreateSession(proj.Id, now);
        s.UnityEditorSeconds = 3_600_000;
        s.CodeIdeSeconds = 36_000_000;
        s.Art3DSeconds = 100;
        s.AudioSeconds = 3_600_000;
        s.TotalActiveSeconds = s.UnityEditorSeconds + s.CodeIdeSeconds + s.Art3DSeconds + s.AudioSeconds;
        _db.UpdateSession(s);

        var tags = _db.EvaluateAndGetTags("TR-TEST-11", null);
        Assert.Equal(5, tags.Count);
        Assert.DoesNotContain(tags, t => t.Id == "CREATOR");
        Assert.True(tags.First(t => t.Id == "0x3E8").IsUnlocked);
        Assert.True(tags.First(t => t.Id == "World Origin").IsUnlocked);
        Assert.True(tags.First(t => t.Id == "0dBFS").IsUnlocked);
        Assert.True(tags.First(t => t.Id == "SINGULARITY").IsUnlocked);
        Assert.False(tags.First(t => t.Id == "#FF00FF").IsUnlocked);

        Assert.True(DatabaseService.IsCreatorFriendCode("TR-ZQ6Q-NA"));
        Assert.False(DatabaseService.IsCreatorFriendCode("TR-TEST-11"));
        Assert.False(_db.EquipTag("CREATOR"));
        Assert.True(_db.EquipTag("SINGULARITY"));
        Assert.Equal("SINGULARITY", _db.GetAllSettings().EquippedTag);

        var global = _db.GetGlobalAnalytics();
        Assert.Equal(12, global.MonthlyBreakdown.Count);
        Assert.Equal(12, global.WeeklyBreakdown.Count);
        Assert.Equal(30, global.DailyBreakdown.Count);
    }

    [Fact]
    public void MultiEngineInspector_DetectsUnityUnrealGodotAndGameMaker()
    {
        Assert.Equal("Unity", UnityProjectInspector.IdentifyEngineProcess("Unity"));
        Assert.Equal("Unreal", UnityProjectInspector.IdentifyEngineProcess("UnrealEditor"));
        Assert.Equal("Unreal", UnityProjectInspector.IdentifyEngineProcess("UE4Editor"));
        Assert.Equal("Godot", UnityProjectInspector.IdentifyEngineProcess("Godot_v4.3-stable_win64"));
        Assert.Equal("GameMaker", UnityProjectInspector.IdentifyEngineProcess("GameMaker"));

        Assert.Equal(@"D:\Unreal\CyberGame\CyberGame.uproject",
            UnityProjectInspector.ExtractUnrealProjectFile(@"UnrealEditor.exe ""D:\Unreal\CyberGame\CyberGame.uproject"""));
        Assert.Equal(@"D:\Godot\MyPlatformer",
            UnityProjectInspector.ExtractGodotProjectPath(@"Godot_v4.3-stable_win64.exe --path ""D:\Godot\MyPlatformer"" --editor"));
        Assert.Equal(@"D:\GM\Dungeon\Dungeon.yyp",
            UnityProjectInspector.ExtractGameMakerProjectFile(@"GameMaker.exe ""D:\GM\Dungeon\Dungeon.yyp"""));

        Assert.Equal("CyberGame", UnityProjectInspector.ParseUnrealWindowTitle("CyberGame - Unreal Editor"));
        Assert.Null(UnityProjectInspector.ParseUnrealWindowTitle("Unreal Project Browser"));

        Assert.Equal("MyPlatformer", UnityProjectInspector.ParseGodotWindowTitle("player.tscn - MyPlatformer - Godot Engine"));
        Assert.Null(UnityProjectInspector.ParseGodotWindowTitle("Godot Engine - Project Manager"));

        Assert.Equal("Dungeon", UnityProjectInspector.ParseGameMakerWindowTitle("Dungeon* - GameMaker"));
        Assert.Null(UnityProjectInspector.ParseGameMakerWindowTitle("Start Page - GameMaker"));

        var godotProj = _db.GetOrCreateProject("godot://MyPlatformer", "MyPlatformer", "4.3", null, "Godot");
        Assert.Equal("Godot", godotProj.EngineName);
        var gmProj = _db.GetOrCreateProject("gamemaker://Dungeon", "Dungeon", "2024.8", null, "GameMaker");
        Assert.Equal("GameMaker", gmProj.EngineName);

        var all = _db.GetAllProjectsSummary();
        Assert.Contains(all, p => p.DisplayName == "MyPlatformer" && p.EngineName == "Godot");
        Assert.Contains(all, p => p.DisplayName == "Dungeon" && p.EngineName == "GameMaker");
    }

    [Fact]
    public void Export_GeneratesValidJsonAndCsv()
    {
        var proj = _db.GetOrCreateProject(Path.Combine(Path.GetTempPath(), "ExportProj"), "ExportProj", "2022.3", "guid-exp");
        var s = _db.CreateSession(proj.Id, DateTime.UtcNow.ToString("o"));
        s.TotalActiveSeconds = 1200;
        _db.UpdateSession(s);

        string json = _db.ExportDatabaseToJson();
        Assert.Contains("ExportedAtUtc", json);
        Assert.Contains("ExportProj", json);

        string csv = _db.ExportSessionsToCsv();
        Assert.Contains("SessionId,ProjectId,ProjectName,StandaloneAppName,DetailLabel,StartTime,EndTime", csv);
        Assert.Contains("ExportProj", csv);
    }

    [Fact]
    public void CreativeTitleParser_ExtractsFilenamesAndDisciplines()
    {
        Assert.Equal("hero_rig.blend", CreativeTitleParser.ParseDetailLabel("blender.exe", "hero_rig.blend - Blender"));
        Assert.Equal("hero_rig.blend", CreativeTitleParser.ParseDetailLabel("blender.exe", "hero_rig.blend* - Blender 4.2"));
        Assert.Equal("Untitled", CreativeTitleParser.ParseDetailLabel("blender.exe", "Blender"));

        Assert.Equal("player_idle.aseprite", CreativeTitleParser.ParseDetailLabel("Aseprite.exe", "player_idle.aseprite* - Aseprite v1.3.7"));
        Assert.Equal("Untitled", CreativeTitleParser.ParseDetailLabel("Aseprite.exe", "Aseprite v1.3.18.6"));
        Assert.Equal("character_sheet.psd", CreativeTitleParser.ParseDetailLabel("Photoshop.exe", "character_sheet.psd @ 100% (RGB/8) * - Adobe Photoshop"));
        Assert.Equal("concept.kra", CreativeTitleParser.ParseDetailLabel("krita.exe", "concept.kra [*] — Krita"));
        Assert.Equal("boss_model.mb", CreativeTitleParser.ParseDetailLabel("maya.exe", @"Autodesk Maya 2024: D:\Scenes\boss_model.mb"));
        Assert.Equal("boss_theme.rpp", CreativeTitleParser.ParseDetailLabel("reaper.exe", "boss_theme.rpp [modified] - REAPER v7.12"));
        Assert.Equal("synth_loop.flp", CreativeTitleParser.ParseDetailLabel("FL64.exe", "synth_loop.flp - FL Studio 21"));
        Assert.Equal("main_track.als", CreativeTitleParser.ParseDetailLabel("Ableton Live.exe", "main_track.als* - Ableton Live 12 Suite"));

        Assert.Equal(("3D Art", "#8b5cf6"), CreativeTitleParser.GetDisciplineInfo("blender.exe"));
        Assert.Equal(("2D / Pixel Art", "#06b6d4"), CreativeTitleParser.GetDisciplineInfo("Aseprite.exe"));
        Assert.Equal(("Audio", "#ec4899"), CreativeTitleParser.GetDisciplineInfo("FL64.exe"));
        Assert.Equal(("Code / IDE", "#10b981"), CreativeTitleParser.GetDisciplineInfo("Code.exe"));
        Assert.True(CreativeTitleParser.IsCreativeCategory(ActivityCategory.CodeIDE));
        Assert.True(CreativeTitleParser.IsStandaloneEligible(ActivityCategory.CodeIDE, "Code.exe"));
        Assert.False(CreativeTitleParser.IsStandaloneEligible(ActivityCategory.CodeIDE, "WindowsTerminal.exe"));
        Assert.False(CreativeTitleParser.IsStandaloneEligible(ActivityCategory.CodeIDE, "powershell.exe"));
        Assert.False(CreativeTitleParser.IsStandaloneEligible(ActivityCategory.CodeIDE, "pwsh.exe"));
        Assert.False(CreativeTitleParser.IsStandaloneEligible(ActivityCategory.CodeIDE, "cmd.exe"));
        Assert.Equal("Program.cs - MyProj", CreativeTitleParser.ParseDetailLabel("Code.exe", "● Program.cs - MyProj - Visual Studio Code"));
        Assert.Equal("MySolution", CreativeTitleParser.ParseDetailLabel("devenv.exe", "MySolution - Microsoft Visual Studio (Administrator)"));
    }

    [Fact]
    public void Tier2StandaloneCreative_TracksFilesAndBundlesIntoCustomProject()
    {
        string now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        string bucket = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:00Z", CultureInfo.InvariantCulture);

        var s1 = _db.CreateSession(null, now, "Blender", "hero_rig.blend");
        s1.TotalActiveSeconds = 3600;
        s1.Art3DSeconds = 3600;
        _db.UpdateSession(s1);
        _db.RecordActivity(s1.Id, null, bucket, "Art3D", 3600, "blender.exe", "Blender", "hero_rig.blend");

        var s2 = _db.CreateSession(null, now, "Blender", "prop_crate.blend");
        s2.TotalActiveSeconds = 1800;
        s2.Art3DSeconds = 1800;
        _db.UpdateSession(s2);
        _db.RecordActivity(s2.Id, null, bucket, "Art3D", 1800, "blender.exe", "Blender", "prop_crate.blend");

        var creative = _db.GetCreativeStudioSummary();
        Assert.Single(creative);
        Assert.Equal("Blender", creative[0].AppName);
        Assert.Equal("3D Art", creative[0].Discipline);
        Assert.Equal(5400, creative[0].TotalSeconds);
        Assert.Equal(2, creative[0].RecentFiles.Count);

        var global = _db.GetGlobalAnalytics();
        Assert.Equal(5400, global.LifetimeSeconds);
        Assert.Equal(0, global.TotalProjects);

        long customId = _db.BundleCreativeFiles(new BundleCreativeFilesRequest
        {
            StandaloneAppName = "Blender",
            DetailLabels = new List<string> { "hero_rig.blend" },
            NewProjectName = "Hero Asset Pack"
        });

        Assert.True(customId > 0);

        var projects = _db.GetAllProjectsSummary();
        Assert.Single(projects);
        Assert.Equal("Hero Asset Pack", projects[0].DisplayName);
        Assert.Equal("Custom Bundle", projects[0].UnityVersion);
        Assert.Equal(3600, projects[0].TotalActiveSeconds);
        Assert.Equal(3600, projects[0].Art3DSeconds);

        creative = _db.GetCreativeStudioSummary();
        Assert.Single(creative);
        Assert.Equal(1800, creative[0].TotalSeconds);
        Assert.Single(creative[0].RecentFiles);
        Assert.Equal("prop_crate.blend", creative[0].RecentFiles[0].DetailLabel);

        Assert.True(_db.DeleteCreativeApp("Blender"));
        Assert.Empty(_db.GetCreativeStudioSummary());

        Assert.True(_db.DeleteProject(customId));
        Assert.Empty(_db.GetAllProjectsSummary());
    }

    [Fact]
    public void ForgivingStreak_GrantsAndConsumesRestShieldsWithMilestones()
    {
        var today = new DateTime(2026, 11, 27);
        var map = new Dictionary<DateTime, long>();

        for (int i = -6; i <= -2; i++)
        {
            map[today.AddDays(i)] = 2000;
        }
        map[today.AddDays(-1)] = 300;
        map[today] = 3600;

        var streak = GamificationService.CalculateForgivingStreak(map, today);
        Assert.Equal(6, streak.CurrentStreakDays);
        Assert.Equal(0, streak.RestShields);
        Assert.Equal("3d", streak.MilestoneBadge);
        Assert.True(streak.TodayQualified);

        var longMap = new Dictionary<DateTime, long>();
        for (int i = -14; i <= 0; i++)
        {
            longMap[today.AddDays(i)] = 1800;
        }
        var longStreak = GamificationService.CalculateForgivingStreak(longMap, today);
        Assert.Equal(15, longStreak.CurrentStreakDays);
        Assert.Equal(2, longStreak.RestShields);
        Assert.Equal("14d", longStreak.MilestoneBadge);
    }

    [Fact]
    public void DevLevel_CalculatesLevelCorrectly()
    {
        var lv1 = GamificationService.CalculateDevLevel(0);
        Assert.Equal(1, lv1.Level);

        var lv5 = GamificationService.CalculateDevLevel(4 * 18000L);
        Assert.Equal(5, lv5.Level);

        var lv15 = GamificationService.CalculateDevLevel(14 * 18000L);
        Assert.Equal(15, lv15.Level);

        var lv30 = GamificationService.CalculateDevLevel(29 * 18000L);
        Assert.Equal(30, lv30.Level);
    }

    [Fact]
    public void GlobalHeatmapAndFriends_IncludeTier1AndTier2Work()
    {
        var settings = _db.GetAllSettings();
        Assert.StartsWith("TR-", settings.FriendCode);

        _db.AddFriend("TR-TEST-99", "Alex");
        Assert.Single(_db.GetFriends());

        var proj = _db.GetOrCreateProject(Path.Combine(Path.GetTempPath(), "GlobalHeatProj"), "GlobalHeatProj", "6000.0.1f1", "guid-gh");
        string now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        string bucket = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:00Z", CultureInfo.InvariantCulture);

        var s1 = _db.CreateSession(proj.Id, now);
        s1.TotalActiveSeconds = 1800;
        s1.UnityEditorSeconds = 1800;
        _db.UpdateSession(s1);
        _db.RecordActivity(s1.Id, proj.Id, bucket, "UnityEditor", 1800, "Unity.exe");

        var s2 = _db.CreateSession(null, now, "Blender", "hero.blend");
        s2.TotalActiveSeconds = 2400;
        s2.Art3DSeconds = 2400;
        _db.UpdateSession(s2);
        _db.RecordActivity(s2.Id, null, bucket, "Art3D", 2400, "blender.exe", "Blender", "hero.blend");

        var global = _db.GetGlobalAnalytics();
        Assert.Equal(365, global.Heatmap.Count);
        Assert.Equal(4200, global.Heatmap.Last().Seconds);
    }

    [Fact]
    public void UpdateService_ParsesVersionsAndGitHubReleasesCorrectly()
    {
        Assert.True(UpdateService.IsVersionNewer("v1.0.1", "1.0.0"));
        Assert.True(UpdateService.IsVersionNewer("1.10.0", "1.2.0"));
        Assert.False(UpdateService.IsVersionNewer("1.0.0", "1.0.0"));
        Assert.False(UpdateService.IsVersionNewer("v1.0.0+abc123", "1.0.0"));
        Assert.False(UpdateService.IsVersionNewer("0.9.9", "1.0.0"));

        Assert.Equal("Alpha/tickrate", UpdateService.NormalizeRepo("https://github.com/Alpha/tickrate.git"));
        Assert.True(UpdateService.IsValidRepo("Alpha/tickrate"));
        Assert.False(UpdateService.IsValidRepo("not-a-repo"));

        var unconfigured = new UpdateService(repoOverride: "");
        Assert.False(unconfigured.GetStatus().Configured);

        string fakeSha = new string('a', 64);
        string releaseJson = $@"{{
            ""tag_name"": ""v1.2.0"",
            ""html_url"": ""https://github.com/Alpha/tickrate/releases/tag/v1.2.0"",
            ""body"": ""Meridian UI update"",
            ""draft"": false,
            ""prerelease"": false,
            ""assets"": [
                {{
                    ""name"": ""TickRate.exe"",
                    ""size"": 78000000,
                    ""digest"": ""sha256:{fakeSha}"",
                    ""browser_download_url"": ""https://github.com/Alpha/tickrate/releases/download/v1.2.0/TickRate.exe""
                }},
                {{
                    ""name"": ""TickRate.exe.sha256"",
                    ""size"": 80,
                    ""browser_download_url"": ""https://github.com/Alpha/tickrate/releases/download/v1.2.0/TickRate.exe.sha256""
                }}
            ]
        }}";

        var parsed = UpdateService.ParseGitHubRelease(releaseJson, "1.0.0");
        Assert.NotNull(parsed);
        Assert.Equal("1.2.0", parsed!.Version);
        Assert.True(parsed.IsNewer);
        Assert.Equal(fakeSha, parsed.ExpectedSha256);
        Assert.Equal(78000000, parsed.AssetSizeBytes);
        Assert.NotNull(parsed.Sha256AssetUrl);

        string draftJson = releaseJson.Replace("\"draft\": false", "\"draft\": true");
        Assert.Null(UpdateService.ParseGitHubRelease(draftJson, "1.0.0"));
    }

    [Fact]
    public void UpdateService_VerifiesPeHeaderSizeAndSha256()
    {
        string tempFile = Path.Combine(Path.GetDirectoryName(_tempDbPath)!, "fake_tickrate.exe");
        byte[] content = new byte[1024];
        content[0] = (byte)'M';
        content[1] = (byte)'Z';
        File.WriteAllBytes(tempFile, content);

        string expectedSha = UpdateService.ComputeSha256Hex(tempFile);

        var ok = UpdateService.VerifyDownloadedExecutable(tempFile, content.Length, expectedSha, minSizeBytes: 512);
        Assert.True(ok.Valid);

        var badSha = UpdateService.VerifyDownloadedExecutable(tempFile, content.Length, new string('0', 64), minSizeBytes: 512);
        Assert.False(badSha.Valid);

        content[0] = (byte)'<';
        content[1] = (byte)'!';
        File.WriteAllBytes(tempFile, content);
        var badPe = UpdateService.VerifyDownloadedExecutable(tempFile, content.Length, null, minSizeBytes: 512);
        Assert.False(badPe.Valid);
    }
}

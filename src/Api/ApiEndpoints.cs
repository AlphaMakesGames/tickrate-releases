using System.Text;
using Microsoft.AspNetCore.Mvc;
using UnityTimeTracker.Models;
using UnityTimeTracker.Services;

namespace UnityTimeTracker.Api;

public static class ApiEndpoints
{
    public static void Map(
        WebApplication app,
        DatabaseService db,
        TrackingService tracking,
        GamificationService gamification,
        SupabaseSyncService sync,
        UpdateService updates)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/status", () => Results.Ok(tracking.GetStatus()));

        api.MapPost("/tracking/pause", ([FromBody] PauseTrackingRequest req) =>
        {
            TimeSpan? duration = req.DurationMinutes.HasValue && req.DurationMinutes.Value > 0
                ? TimeSpan.FromMinutes(req.DurationMinutes.Value)
                : null;
            tracking.Pause(duration);
            _ = Task.Run(() => sync.SyncNowAsync());
            return Results.Ok(tracking.GetStatus());
        });

        api.MapPost("/tracking/resume", () =>
        {
            tracking.Resume();
            _ = Task.Run(() => sync.SyncNowAsync());
            return Results.Ok(tracking.GetStatus());
        });

        api.MapGet("/gamification", () => Results.Ok(gamification.GetSummary()));

        api.MapGet("/leaderboard", async (string? scope, string? period) =>
            Results.Ok(await sync.GetLeaderboardAsync(scope ?? "friends", period ?? "weekly")));

        api.MapGet("/public-profile/{friendCode}", async (string friendCode) =>
        {
            var profile = await sync.GetPublicProfileAsync(Uri.UnescapeDataString(friendCode));
            return profile != null ? Results.Ok(profile) : Results.NotFound(new { error = "Profile not found" });
        });

        api.MapPost("/profile/equip-tag", async ([FromBody] EquipTagRequest req) =>
        {
            bool ok = db.EquipTag(req.TagId);
            if (!ok) return Results.BadRequest(new { error = "Tag is not unlocked." });
            _ = Task.Run(() => sync.SyncNowAsync());
            return Results.Ok(new { success = true, profile = await sync.GetPublicProfileAsync("self") });
        });

        api.MapPost("/friends", async ([FromBody] AddFriendRequest req) =>
        {
            if (string.IsNullOrWhiteSpace(req.FriendCode))
            {
                return Results.BadRequest(new { error = "FriendCode is required." });
            }
            var added = db.AddFriend(req.FriendCode, req.Alias);
            return Results.Ok(new { added, leaderboard = await sync.GetLeaderboardAsync() });
        });

        api.MapDelete("/friends/{friendCode}", async (string friendCode) =>
        {
            bool removed = db.RemoveFriend(Uri.UnescapeDataString(friendCode));
            if (!removed) return Results.NotFound(new { error = "Friend not found" });
            return Results.Ok(new { success = true, leaderboard = await sync.GetLeaderboardAsync() });
        });

        api.MapPost("/profile", async ([FromBody] UpdateProfileRequest req) =>
        {
            if (req.DisplayName != null)
            {
                db.SetSetting("DisplayName", req.DisplayName.Trim());
            }
            if (req.SupabaseUrl != null)
            {
                db.SetSetting("SupabaseUrl", req.SupabaseUrl.Trim());
            }
            if (req.SupabaseAnonKey != null)
            {
                db.SetSetting("SupabaseAnonKey", req.SupabaseAnonKey.Trim());
            }

            tracking.ReloadSettingsAndRules();
            bool synced = await sync.SyncNowAsync();
            return Results.Ok(new
            {
                settings = db.GetAllSettings(),
                synced
            });
        });

        api.MapGet("/projects", () =>
        {
            var list = db.GetAllProjectsSummary();
            return Results.Ok(list);
        });

        api.MapGet("/projects/{id:long}", (long id) =>
        {
            var project = db.GetProjectById(id);
            return project != null ? Results.Ok(project) : Results.NotFound(new { error = "Project not found" });
        });

        api.MapGet("/projects/{id:long}/analytics", (long id) =>
        {
            var analytics = db.GetProjectAnalytics(id);
            return analytics != null ? Results.Ok(analytics) : Results.NotFound(new { error = "Project not found" });
        });

        api.MapPatch("/projects/{id:long}", (long id, [FromBody] UpdateProjectRequest req) =>
        {
            bool success = db.UpdateProject(id, req.DisplayName, req.IsPinned, req.IsArchived);
            return success ? Results.Ok(new { success = true }) : Results.NotFound(new { error = "Project not found" });
        });

        api.MapDelete("/projects/{id:long}", (long id) =>
        {
            bool success = db.DeleteProject(id);
            return success ? Results.Ok(new { success = true }) : Results.NotFound(new { error = "Project not found" });
        });

        api.MapPost("/projects/{id:long}/merge", (long id, [FromBody] MergeProjectsRequest req) =>
        {
            try
            {
                bool success = db.MergeProjects(id, req.SourceProjectId);
                return success
                    ? Results.Ok(new { success = true })
                    : Results.BadRequest(new { error = "Unable to merge projects. Verify IDs." });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapGet("/creative-studio", () =>
        {
            var list = db.GetCreativeStudioSummary();
            return Results.Ok(list);
        });

        api.MapPost("/creative-studio/bundle", ([FromBody] BundleCreativeFilesRequest req) =>
        {
            try
            {
                long projectId = db.BundleCreativeFiles(req);
                return Results.Ok(new { success = true, projectId });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapDelete("/creative-studio/{appName}", (string appName) =>
        {
            bool success = db.DeleteCreativeApp(Uri.UnescapeDataString(appName));
            return success ? Results.Ok(new { success = true }) : Results.NotFound(new { error = "App not found" });
        });

        api.MapGet("/global-analytics", () => Results.Ok(db.GetGlobalAnalytics()));

        api.MapGet("/sessions/{id:long}", (long id) =>
        {
            var session = db.GetSessionById(id);
            return session != null ? Results.Ok(session) : Results.NotFound(new { error = "Session not found" });
        });

        api.MapPost("/sessions/{id:long}/trim", (long id, [FromBody] TrimSessionRequest req) =>
        {
            bool success = db.TrimSession(id, req.TrimLastMinutes, req.NewStartTime, req.NewEndTime);
            if (!success)
            {
                return Results.NotFound(new { error = "Session not found or invalid trim bounds." });
            }
            var updated = db.GetSessionById(id);
            return Results.Ok(new { success = true, session = updated });
        });

        api.MapDelete("/sessions/{id:long}", (long id) =>
        {
            bool success = db.DeleteSession(id);
            return success ? Results.Ok(new { success = true }) : Results.NotFound(new { error = "Session not found" });
        });

        api.MapGet("/rules", () => Results.Ok(db.GetAllRules()));

        api.MapPost("/rules", ([FromBody] CreateRuleRequest req) =>
        {
            if (string.IsNullOrWhiteSpace(req.ProcessName) || string.IsNullOrWhiteSpace(req.Category))
            {
                return Results.BadRequest(new { error = "ProcessName and Category are required." });
            }
            var created = db.AddRule(req.ProcessName, req.Category, req.TitleKeyword);
            tracking.ReloadSettingsAndRules();
            return Results.Ok(created);
        });

        api.MapDelete("/rules/{id:long}", (long id) =>
        {
            bool success = db.DeleteRule(id);
            if (success)
            {
                tracking.ReloadSettingsAndRules();
                return Results.Ok(new { success = true });
            }
            return Results.NotFound(new { error = "Rule not found" });
        });

        api.MapGet("/settings", () => Results.Ok(db.GetAllSettings()));

        api.MapPost("/settings", ([FromBody] UpdateSettingsRequest req) =>
        {
            if (req.IdleThresholdSeconds.HasValue)
            {
                db.SetSetting("IdleThresholdSeconds", req.IdleThresholdSeconds.Value.ToString());
            }
            if (req.Port.HasValue)
            {
                db.SetSetting("Port", req.Port.Value.ToString());
            }
            if (req.BrowserKeywordFilterEnabled.HasValue)
            {
                db.SetSetting("BrowserKeywordFilterEnabled", req.BrowserKeywordFilterEnabled.Value ? "true" : "false");
            }
            if (req.StartWithWindows.HasValue)
            {
                db.SetSetting("StartWithWindows", req.StartWithWindows.Value ? "true" : "false");
                StartupManager.SetStartWithWindows(req.StartWithWindows.Value);
            }
            if (req.DisplayName != null)
            {
                db.SetSetting("DisplayName", req.DisplayName.Trim());
            }
            if (req.SupabaseUrl != null)
            {
                db.SetSetting("SupabaseUrl", req.SupabaseUrl.Trim());
            }
            if (req.SupabaseAnonKey != null)
            {
                db.SetSetting("SupabaseAnonKey", req.SupabaseAnonKey.Trim());
            }

            tracking.ReloadSettingsAndRules();
            _ = Task.Run(() => sync.SyncNowAsync());
            return Results.Ok(db.GetAllSettings());
        });

        api.MapGet("/export/json", () =>
        {
            string json = db.ExportDatabaseToJson();
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            string filename = $"tickrate-backup-{DateTime.UtcNow:yyyy-MM-dd}.json";
            return Results.File(bytes, "application/json", filename);
        });

        api.MapGet("/export/csv", () =>
        {
            string csv = db.ExportSessionsToCsv();
            byte[] bytes = Encoding.UTF8.GetBytes(csv);
            string filename = $"tickrate-sessions-{DateTime.UtcNow:yyyy-MM-dd}.csv";
            return Results.File(bytes, "text/csv", filename);
        });

        app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));

        api.MapGet("/updates/status", () => Results.Ok(updates.GetStatus()));

        api.MapPost("/updates/check", async () => Results.Ok(await updates.CheckForUpdatesAsync()));

        api.MapPost("/updates/install", async () =>
        {
            var (started, message) = await updates.StartInstallAsync();
            return started
                ? Results.Ok(new { started = true, message, status = updates.GetStatus() })
                : Results.BadRequest(new { started = false, error = message, status = updates.GetStatus() });
        });
    }
}

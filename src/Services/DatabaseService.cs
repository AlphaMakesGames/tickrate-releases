using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using UnityTimeTracker.Common;
using UnityTimeTracker.Models;

namespace UnityTimeTracker.Services;

public class DatabaseService
{
    private readonly string _connectionString;
    private readonly string _dbPath;
    private readonly object _lock = new();

    public DatabaseService(string? customDbPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customDbPath))
        {
            _dbPath = customDbPath;
            string? dir = Path.GetDirectoryName(_dbPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }
        else
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string folder = Path.Combine(localAppData, "TickRate");
            Directory.CreateDirectory(folder);
            _dbPath = Path.Combine(folder, "tracker.db");

            string legacyDb = Path.Combine(localAppData, "UnityTimeTracker", "tracker.db");
            if (!File.Exists(_dbPath) && File.Exists(legacyDb))
            {
                try
                {
                    File.Copy(legacyDb, _dbPath, overwrite: false);
                    string legacyWal = legacyDb + "-wal";
                    string legacyShm = legacyDb + "-shm";
                    if (File.Exists(legacyWal)) File.Copy(legacyWal, _dbPath + "-wal", overwrite: false);
                    if (File.Exists(legacyShm)) File.Copy(legacyShm, _dbPath + "-shm", overwrite: false);
                }
                catch { }
            }
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    public string DatabasePath => _dbPath;

    public void Initialize()
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();

            using (var pragmaCmd = conn.CreateCommand())
            {
                pragmaCmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000; PRAGMA cache_size = -1024;";
                pragmaCmd.ExecuteNonQuery();
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS Projects (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ProjectGuid TEXT,
                    FolderPath TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    DisplayName TEXT NOT NULL,
                    EngineName TEXT NOT NULL DEFAULT 'Unity',
                    UnityVersion TEXT,
                    IsPinned INTEGER NOT NULL DEFAULT 0,
                    IsArchived INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL,
                    LastWorkedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Sessions (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ProjectId INTEGER NULL,
                    StandaloneAppName TEXT,
                    DetailLabel TEXT,
                    StartTime TEXT NOT NULL,
                    EndTime TEXT NOT NULL,
                    TotalActiveSeconds INTEGER NOT NULL DEFAULT 0,
                    UnityEditorSeconds INTEGER NOT NULL DEFAULT 0,
                    CodeIdeSeconds INTEGER NOT NULL DEFAULT 0,
                    Art3DSeconds INTEGER NOT NULL DEFAULT 0,
                    AudioSeconds INTEGER NOT NULL DEFAULT 0,
                    ResearchDocsSeconds INTEGER NOT NULL DEFAULT 0,
                    Note TEXT,
                    FOREIGN KEY(ProjectId) REFERENCES Projects(Id) ON DELETE CASCADE
                );

                CREATE TABLE IF NOT EXISTS ActivityLogs (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    ProjectId INTEGER NULL,
                    BucketStart TEXT NOT NULL,
                    Category TEXT NOT NULL,
                    Seconds INTEGER NOT NULL,
                    AppName TEXT NOT NULL,
                    StandaloneAppName TEXT,
                    DetailLabel TEXT,
                    FOREIGN KEY(SessionId) REFERENCES Sessions(Id) ON DELETE CASCADE,
                    FOREIGN KEY(ProjectId) REFERENCES Projects(Id) ON DELETE CASCADE
                );

                CREATE TABLE IF NOT EXISTS AppRules (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ProcessName TEXT NOT NULL COLLATE NOCASE,
                    Category TEXT NOT NULL,
                    TitleKeyword TEXT
                );

                CREATE TABLE IF NOT EXISTS Settings (
                    Key TEXT PRIMARY KEY,
                    Value TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Friends (
                    FriendCode TEXT PRIMARY KEY COLLATE NOCASE,
                    Alias TEXT,
                    AddedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS UnlockedTags (
                    TagId TEXT PRIMARY KEY COLLATE NOCASE,
                    UnlockedAt TEXT NOT NULL,
                    IsTestUnlock INTEGER NOT NULL DEFAULT 0
                );

                CREATE INDEX IF NOT EXISTS idx_projects_guid ON Projects(ProjectGuid);
                CREATE INDEX IF NOT EXISTS idx_sessions_project ON Sessions(ProjectId);
                CREATE INDEX IF NOT EXISTS idx_sessions_start ON Sessions(StartTime);
                CREATE INDEX IF NOT EXISTS idx_sessions_standalone ON Sessions(StandaloneAppName);
                CREATE INDEX IF NOT EXISTS idx_activity_session ON ActivityLogs(SessionId);
                CREATE INDEX IF NOT EXISTS idx_activity_project ON ActivityLogs(ProjectId);
                CREATE INDEX IF NOT EXISTS idx_activity_bucket ON ActivityLogs(BucketStart);
                CREATE INDEX IF NOT EXISTS idx_activity_lookup ON ActivityLogs(SessionId, BucketStart, Category, AppName);
                CREATE INDEX IF NOT EXISTS idx_activity_standalone ON ActivityLogs(StandaloneAppName, DetailLabel);
                CREATE INDEX IF NOT EXISTS idx_rules_process ON AppRules(ProcessName);
            ";
            cmd.ExecuteNonQuery();

            EnsureProjectEngineColumn(conn);
            MigrateSchemaIfNeeded(conn);
            MigrateAppRuleCategories(conn);
            CleanupLegacyTestTags(conn);
            SeedDefaultRulesIfEmpty(conn);
            SeedDefaultSettingsIfEmpty(conn);
        }
    }

    private static void EnsureProjectEngineColumn(SqliteConnection conn)
    {
        bool hasEngineName = false;
        using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = "PRAGMA table_info(Projects);";
            using var reader = checkCmd.ExecuteReader();
            while (reader.Read())
            {
                if (reader.GetString(1).Equals("EngineName", StringComparison.OrdinalIgnoreCase))
                {
                    hasEngineName = true;
                    break;
                }
            }
        }

        if (!hasEngineName)
        {
            using var alterCmd = conn.CreateCommand();
            alterCmd.CommandText = @"
                ALTER TABLE Projects ADD COLUMN EngineName TEXT NOT NULL DEFAULT 'Unity';
                UPDATE Projects SET EngineName = 'Custom Bundle' WHERE UnityVersion = 'Custom Bundle';
            ";
            alterCmd.ExecuteNonQuery();
        }
    }

    private void MigrateSchemaIfNeeded(SqliteConnection conn)
    {
        bool needsSessionMigration = false;
        using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = "PRAGMA table_info(Sessions);";
            using var reader = checkCmd.ExecuteReader();
            bool hasStandalone = false;
            bool projectIdNotNull = false;
            while (reader.Read())
            {
                string colName = reader.GetString(1);
                int notNull = reader.GetInt32(3);
                if (colName.Equals("StandaloneAppName", StringComparison.OrdinalIgnoreCase)) hasStandalone = true;
                if (colName.Equals("ProjectId", StringComparison.OrdinalIgnoreCase) && notNull == 1) projectIdNotNull = true;
            }
            needsSessionMigration = !hasStandalone || projectIdNotNull;
        }

        if (needsSessionMigration)
        {
            using (var fkOff = conn.CreateCommand())
            {
                fkOff.CommandText = "PRAGMA foreign_keys = OFF;";
                fkOff.ExecuteNonQuery();
            }

            using var tx = conn.BeginTransaction();
            try
            {
                using (var mCmd = conn.CreateCommand())
                {
                    mCmd.Transaction = tx;
                    mCmd.CommandText = @"
                        CREATE TABLE Sessions_new (
                            Id INTEGER PRIMARY KEY AUTOINCREMENT,
                            ProjectId INTEGER NULL,
                            StandaloneAppName TEXT,
                            DetailLabel TEXT,
                            StartTime TEXT NOT NULL,
                            EndTime TEXT NOT NULL,
                            TotalActiveSeconds INTEGER NOT NULL DEFAULT 0,
                            UnityEditorSeconds INTEGER NOT NULL DEFAULT 0,
                            CodeIdeSeconds INTEGER NOT NULL DEFAULT 0,
                            Art3DSeconds INTEGER NOT NULL DEFAULT 0,
                            AudioSeconds INTEGER NOT NULL DEFAULT 0,
                            ResearchDocsSeconds INTEGER NOT NULL DEFAULT 0,
                            Note TEXT,
                            FOREIGN KEY(ProjectId) REFERENCES Projects(Id) ON DELETE CASCADE
                        );
                        INSERT INTO Sessions_new (Id, ProjectId, StartTime, EndTime, TotalActiveSeconds, UnityEditorSeconds, CodeIdeSeconds, Art3DSeconds, AudioSeconds, ResearchDocsSeconds, Note)
                        SELECT Id, ProjectId, StartTime, EndTime, TotalActiveSeconds, UnityEditorSeconds, CodeIdeSeconds, Art3DSeconds, AudioSeconds, ResearchDocsSeconds, Note FROM Sessions;
                        DROP TABLE Sessions;
                        ALTER TABLE Sessions_new RENAME TO Sessions;

                        CREATE TABLE ActivityLogs_new (
                            Id INTEGER PRIMARY KEY AUTOINCREMENT,
                            SessionId INTEGER NOT NULL,
                            ProjectId INTEGER NULL,
                            BucketStart TEXT NOT NULL,
                            Category TEXT NOT NULL,
                            Seconds INTEGER NOT NULL,
                            AppName TEXT NOT NULL,
                            StandaloneAppName TEXT,
                            DetailLabel TEXT,
                            FOREIGN KEY(SessionId) REFERENCES Sessions(Id) ON DELETE CASCADE,
                            FOREIGN KEY(ProjectId) REFERENCES Projects(Id) ON DELETE CASCADE
                        );
                        INSERT INTO ActivityLogs_new (Id, SessionId, ProjectId, BucketStart, Category, Seconds, AppName)
                        SELECT Id, SessionId, ProjectId, BucketStart, Category, Seconds, AppName FROM ActivityLogs;
                        DROP TABLE ActivityLogs;
                        ALTER TABLE ActivityLogs_new RENAME TO ActivityLogs;

                        CREATE INDEX IF NOT EXISTS idx_sessions_project ON Sessions(ProjectId);
                        CREATE INDEX IF NOT EXISTS idx_sessions_start ON Sessions(StartTime);
                        CREATE INDEX IF NOT EXISTS idx_sessions_standalone ON Sessions(StandaloneAppName);
                        CREATE INDEX IF NOT EXISTS idx_activity_session ON ActivityLogs(SessionId);
                        CREATE INDEX IF NOT EXISTS idx_activity_project ON ActivityLogs(ProjectId);
                        CREATE INDEX IF NOT EXISTS idx_activity_bucket ON ActivityLogs(BucketStart);
                        CREATE INDEX IF NOT EXISTS idx_activity_lookup ON ActivityLogs(SessionId, BucketStart, Category, AppName);
                        CREATE INDEX IF NOT EXISTS idx_activity_standalone ON ActivityLogs(StandaloneAppName, DetailLabel);
                    ";
                    mCmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }
            finally
            {
                using var fkOn = conn.CreateCommand();
                fkOn.CommandText = "PRAGMA foreign_keys = ON;";
                fkOn.ExecuteNonQuery();
            }
        }
    }

    private SqliteConnection CreateConnection() => new(_connectionString);

    private static void MigrateAppRuleCategories(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE AppRules SET Category = 'GameEditor' WHERE Category = 'UnityEditor';";
        cmd.ExecuteNonQuery();
    }

    private static void CleanupLegacyTestTags(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM UnlockedTags WHERE IsTestUnlock = 1 OR TagId = 'CREATOR';";
        cmd.ExecuteNonQuery();
    }

    private void SeedDefaultRulesIfEmpty(SqliteConnection conn)
    {
        var defaultRules = new (string ProcessName, string Category, string? Keyword)[]
        {
            ("Unity.exe", "GameEditor", null),
            ("UnrealEditor.exe", "GameEditor", null),
            ("UE4Editor.exe", "GameEditor", null),
            ("Godot.exe", "GameEditor", null),
            ("GameMaker.exe", "GameEditor", null),
            ("Code.exe", "CodeIDE", null),
            ("devenv.exe", "CodeIDE", null),
            ("rider64.exe", "CodeIDE", null),
            ("sublime_text.exe", "CodeIDE", null),
            ("notepad++.exe", "CodeIDE", null),
            ("WindowsTerminal.exe", "CodeIDE", null),
            ("powershell.exe", "CodeIDE", null),
            ("pwsh.exe", "CodeIDE", null),
            ("cmd.exe", "CodeIDE", null),
            ("blender.exe", "Art3D", null),
            ("Aseprite.exe", "Art3D", null),
            ("Photoshop.exe", "Art3D", null),
            ("maya.exe", "Art3D", null),
            ("Substance Painter.exe", "Art3D", null),
            ("Adobe Substance 3D Painter.exe", "Art3D", null),
            ("ZBrush.exe", "Art3D", null),
            ("krita.exe", "Art3D", null),
            ("GIMP.exe", "Art3D", null),
            ("FMOD Studio.exe", "Audio", null),
            ("Audacity.exe", "Audio", null),
            ("reaper.exe", "Audio", null),
            ("FL64.exe", "Audio", null),
            ("Ableton Live.exe", "Audio", null),
            ("brave.exe", "ResearchDocs", null),
            ("chrome.exe", "ResearchDocs", null),
            ("msedge.exe", "ResearchDocs", null),
            ("firefox.exe", "ResearchDocs", null),
            ("opera.exe", "ResearchDocs", null),
            ("Notion.exe", "ResearchDocs", null),
            ("Obsidian.exe", "ResearchDocs", null),
            ("Trello.exe", "ResearchDocs", null),
            ("Discord.exe", "Ignored", null),
            ("Spotify.exe", "Ignored", null),
            ("Steam.exe", "Ignored", null),
            ("vlc.exe", "Ignored", null)
        };

        using var countCmd = conn.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM AppRules;";
        long count = (long)(countCmd.ExecuteScalar() ?? 0L);

        if (count == 0)
        {
            using var tx = conn.BeginTransaction();
            foreach (var rule in defaultRules)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO AppRules (ProcessName, Category, TitleKeyword) VALUES (@p, @c, @k);";
                cmd.Parameters.AddWithValue("@p", rule.ProcessName);
                cmd.Parameters.AddWithValue("@c", rule.Category);
                cmd.Parameters.AddWithValue("@k", (object?)rule.Keyword ?? DBNull.Value);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        else
        {
            var newDefaults = new[]
            {
                ("UnrealEditor.exe", "GameEditor"),
                ("UE4Editor.exe", "GameEditor"),
                ("Godot.exe", "GameEditor"),
                ("GameMaker.exe", "GameEditor"),
                ("WindowsTerminal.exe", "CodeIDE"),
                ("powershell.exe", "CodeIDE"),
                ("pwsh.exe", "CodeIDE"),
                ("cmd.exe", "CodeIDE"),
                ("ZBrush.exe", "Art3D"),
                ("Ableton Live.exe", "Audio"),
                ("Adobe Substance 3D Painter.exe", "Art3D")
            };
            foreach (var (proc, cat) in newDefaults)
            {
                using var existsCmd = conn.CreateCommand();
                existsCmd.CommandText = "SELECT COUNT(*) FROM AppRules WHERE ProcessName = @p;";
                existsCmd.Parameters.AddWithValue("@p", proc);
                long exists = (long)(existsCmd.ExecuteScalar() ?? 0L);
                if (exists == 0)
                {
                    using var insCmd = conn.CreateCommand();
                    insCmd.CommandText = "INSERT INTO AppRules (ProcessName, Category, TitleKeyword) VALUES (@p, @c, NULL);";
                    insCmd.Parameters.AddWithValue("@p", proc);
                    insCmd.Parameters.AddWithValue("@c", cat);
                    insCmd.ExecuteNonQuery();
                }
            }
        }
    }

    private void SeedDefaultSettingsIfEmpty(SqliteConnection conn)
    {
        string generatedCode = GenerateFriendCode();
        string defaultName = string.IsNullOrWhiteSpace(Environment.UserName) ? $"Dev-{generatedCode[^4..]}" : Environment.UserName.Trim();

        string joinedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        try
        {
            using var minCmd = conn.CreateCommand();
            minCmd.CommandText = @"
                SELECT MIN(dt) FROM (
                    SELECT MIN(CreatedAt) AS dt FROM Projects
                    UNION ALL
                    SELECT MIN(StartTime) AS dt FROM Sessions
                ) WHERE dt IS NOT NULL AND dt != '';
            ";
            var minObj = minCmd.ExecuteScalar()?.ToString();
            if (!string.IsNullOrWhiteSpace(minObj))
            {
                joinedAtUtc = minObj;
            }
        }
        catch { }

        var defaultSettings = new Dictionary<string, string>
        {
            { "IdleThresholdSeconds", "300" },
            { "Port", "5142" },
            { "BrowserKeywordFilterEnabled", "false" },
            { "StartWithWindows", "true" },
            { "FriendCode", generatedCode },
            { "DisplayName", defaultName },
            { "JoinedAt", joinedAtUtc },
            { "SupabaseUrl", "https://kcbcfffqkipxhhkakois.supabase.co" },
            { "SupabaseAnonKey", "sb_publishable_N5BRmreLHy9C22kh5spRXw_siTubQ6y" }
        };

        using var tx = conn.BeginTransaction();
        foreach (var (key, value) in defaultSettings)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR IGNORE INTO Settings (Key, Value) VALUES (@k, @v);";
            cmd.Parameters.AddWithValue("@k", key);
            cmd.Parameters.AddWithValue("@v", value);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private static string GenerateFriendCode()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        Span<char> part1 = stackalloc char[4];
        Span<char> part2 = stackalloc char[2];
        for (int i = 0; i < 4; i++) part1[i] = chars[System.Security.Cryptography.RandomNumberGenerator.GetInt32(chars.Length)];
        for (int i = 0; i < 2; i++) part2[i] = chars[System.Security.Cryptography.RandomNumberGenerator.GetInt32(chars.Length)];
        return $"TR-{new string(part1)}-{new string(part2)}";
    }

    public Project GetOrCreateProject(string folderPath, string displayName, string? unityVersion, string? projectGuid, string engineName = "Unity")
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();

            string normalizedPath = folderPath.Contains("://", StringComparison.Ordinal)
                ? folderPath.Trim()
                : Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string normalizedEngine = string.IsNullOrWhiteSpace(engineName) ? "Unity" : engineName.Trim();
            string nowUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT Id, ProjectGuid, FolderPath, DisplayName, EngineName, UnityVersion, IsPinned, IsArchived, CreatedAt, LastWorkedAt FROM Projects WHERE FolderPath = @path;";
                cmd.Parameters.AddWithValue("@path", normalizedPath);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    var proj = ReadProject(reader);
                    reader.Close();

                    bool needsUpdate = false;
                    string updateGuid = proj.ProjectGuid ?? string.Empty;
                    if (string.IsNullOrEmpty(proj.ProjectGuid) && !string.IsNullOrEmpty(projectGuid))
                    {
                        updateGuid = projectGuid;
                        needsUpdate = true;
                    }
                    if (!string.Equals(proj.EngineName, normalizedEngine, StringComparison.Ordinal))
                    {
                        needsUpdate = true;
                    }
                    if (unityVersion != null && proj.UnityVersion != unityVersion)
                    {
                        needsUpdate = true;
                    }

                    if (needsUpdate)
                    {
                        using var updateCmd = conn.CreateCommand();
                        updateCmd.CommandText = "UPDATE Projects SET ProjectGuid = @guid, EngineName = @eng, UnityVersion = @v, LastWorkedAt = @now WHERE Id = @id;";
                        updateCmd.Parameters.AddWithValue("@guid", string.IsNullOrEmpty(updateGuid) ? (object)DBNull.Value : updateGuid);
                        updateCmd.Parameters.AddWithValue("@eng", normalizedEngine);
                        updateCmd.Parameters.AddWithValue("@v", (object?)unityVersion ?? (object?)proj.UnityVersion ?? DBNull.Value);
                        updateCmd.Parameters.AddWithValue("@now", nowUtc);
                        updateCmd.Parameters.AddWithValue("@id", proj.Id);
                        updateCmd.ExecuteNonQuery();

                        proj.ProjectGuid = updateGuid;
                        proj.EngineName = normalizedEngine;
                        if (unityVersion != null) proj.UnityVersion = unityVersion;
                        proj.LastWorkedAt = nowUtc;
                    }

                    return proj;
                }
            }

            if (!string.IsNullOrEmpty(projectGuid))
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Id, ProjectGuid, FolderPath, DisplayName, EngineName, UnityVersion, IsPinned, IsArchived, CreatedAt, LastWorkedAt FROM Projects WHERE ProjectGuid = @guid;";
                cmd.Parameters.AddWithValue("@guid", projectGuid);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    var proj = ReadProject(reader);
                    reader.Close();

                    using var updateCmd = conn.CreateCommand();
                    updateCmd.CommandText = "UPDATE Projects SET FolderPath = @path, EngineName = @eng, UnityVersion = @v, LastWorkedAt = @now WHERE Id = @id;";
                    updateCmd.Parameters.AddWithValue("@path", normalizedPath);
                    updateCmd.Parameters.AddWithValue("@eng", normalizedEngine);
                    updateCmd.Parameters.AddWithValue("@v", (object?)unityVersion ?? (object?)proj.UnityVersion ?? DBNull.Value);
                    updateCmd.Parameters.AddWithValue("@now", nowUtc);
                    updateCmd.Parameters.AddWithValue("@id", proj.Id);
                    updateCmd.ExecuteNonQuery();

                    proj.FolderPath = normalizedPath;
                    proj.EngineName = normalizedEngine;
                    if (unityVersion != null) proj.UnityVersion = unityVersion;
                    proj.LastWorkedAt = nowUtc;
                    return proj;
                }
            }

            using (var insertCmd = conn.CreateCommand())
            {
                insertCmd.CommandText = @"
                    INSERT INTO Projects (ProjectGuid, FolderPath, DisplayName, EngineName, UnityVersion, IsPinned, IsArchived, CreatedAt, LastWorkedAt)
                    VALUES (@guid, @path, @name, @eng, @v, 0, 0, @now, @now);
                    SELECT last_insert_rowid();
                ";
                insertCmd.Parameters.AddWithValue("@guid", string.IsNullOrEmpty(projectGuid) ? (object)DBNull.Value : projectGuid);
                insertCmd.Parameters.AddWithValue("@path", normalizedPath);
                insertCmd.Parameters.AddWithValue("@name", displayName);
                insertCmd.Parameters.AddWithValue("@eng", normalizedEngine);
                insertCmd.Parameters.AddWithValue("@v", (object?)unityVersion ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@now", nowUtc);

                long newId = (long)(insertCmd.ExecuteScalar() ?? 0L);

                return new Project
                {
                    Id = newId,
                    ProjectGuid = projectGuid,
                    FolderPath = normalizedPath,
                    DisplayName = displayName,
                    EngineName = normalizedEngine,
                    UnityVersion = unityVersion,
                    IsPinned = false,
                    IsArchived = false,
                    CreatedAt = nowUtc,
                    LastWorkedAt = nowUtc
                };
            }
        }
    }

    public List<ProjectSummaryDto> GetAllProjectsSummary()
    {
        lock (_lock)
        {
            var list = new List<ProjectSummaryDto>();
            using var conn = CreateConnection();
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT 
                    p.Id, p.ProjectGuid, p.FolderPath, p.DisplayName, p.EngineName, p.UnityVersion, p.IsPinned, p.IsArchived, p.CreatedAt, p.LastWorkedAt,
                    COALESCE(SUM(s.TotalActiveSeconds), 0) AS TotalActiveSeconds,
                    COALESCE(SUM(s.UnityEditorSeconds), 0) AS UnityEditorSeconds,
                    COALESCE(SUM(s.CodeIdeSeconds), 0) AS CodeIdeSeconds,
                    COALESCE(SUM(s.Art3DSeconds), 0) AS Art3DSeconds,
                    COALESCE(SUM(s.AudioSeconds), 0) AS AudioSeconds,
                    COALESCE(SUM(s.ResearchDocsSeconds), 0) AS ResearchDocsSeconds,
                    COUNT(s.Id) AS SessionCount
                FROM Projects p
                LEFT JOIN Sessions s ON s.ProjectId = p.Id
                GROUP BY p.Id
                ORDER BY p.IsPinned DESC, p.LastWorkedAt DESC;
            ";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new ProjectSummaryDto
                {
                    Id = reader.GetInt64(0),
                    ProjectGuid = reader.IsDBNull(1) ? null : reader.GetString(1),
                    FolderPath = reader.GetString(2),
                    DisplayName = reader.GetString(3),
                    EngineName = reader.IsDBNull(4) ? "Unity" : reader.GetString(4),
                    UnityVersion = reader.IsDBNull(5) ? null : reader.GetString(5),
                    IsPinned = reader.GetInt32(6) == 1,
                    IsArchived = reader.GetInt32(7) == 1,
                    CreatedAt = reader.GetString(8),
                    LastWorkedAt = reader.GetString(9),
                    TotalActiveSeconds = reader.GetInt64(10),
                    UnityEditorSeconds = reader.GetInt64(11),
                    CodeIdeSeconds = reader.GetInt64(12),
                    Art3DSeconds = reader.GetInt64(13),
                    AudioSeconds = reader.GetInt64(14),
                    ResearchDocsSeconds = reader.GetInt64(15),
                    SessionCount = reader.GetInt32(16)
                });
            }

            return list;
        }
    }

    public Project? GetProjectById(long id)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, ProjectGuid, FolderPath, DisplayName, EngineName, UnityVersion, IsPinned, IsArchived, CreatedAt, LastWorkedAt FROM Projects WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", id);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return ReadProject(reader);
            }
            return null;
        }
    }

    public bool UpdateProject(long id, string? displayName, bool? isPinned, bool? isArchived)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();

            var updates = new List<string>();
            var cmd = conn.CreateCommand();
            cmd.Parameters.AddWithValue("@id", id);

            if (!string.IsNullOrWhiteSpace(displayName))
            {
                updates.Add("DisplayName = @name");
                cmd.Parameters.AddWithValue("@name", displayName.Trim());
            }
            if (isPinned.HasValue)
            {
                updates.Add("IsPinned = @pinned");
                cmd.Parameters.AddWithValue("@pinned", isPinned.Value ? 1 : 0);
            }
            if (isArchived.HasValue)
            {
                updates.Add("IsArchived = @archived");
                cmd.Parameters.AddWithValue("@archived", isArchived.Value ? 1 : 0);
            }

            if (updates.Count == 0) return true;

            cmd.CommandText = $"UPDATE Projects SET {string.Join(", ", updates)} WHERE Id = @id;";
            int affected = cmd.ExecuteNonQuery();
            return affected > 0;
        }
    }

    public bool DeleteProject(long id)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Projects WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public bool DeleteCreativeApp(string standaloneAppName)
    {
        if (string.IsNullOrWhiteSpace(standaloneAppName)) return false;

        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var tx = conn.BeginTransaction();
            try
            {
                using (var delLogs = conn.CreateCommand())
                {
                    delLogs.Transaction = tx;
                    delLogs.CommandText = "DELETE FROM ActivityLogs WHERE ProjectId IS NULL AND StandaloneAppName = @app;";
                    delLogs.Parameters.AddWithValue("@app", standaloneAppName.Trim());
                    delLogs.ExecuteNonQuery();
                }

                int affected;
                using (var delSess = conn.CreateCommand())
                {
                    delSess.Transaction = tx;
                    delSess.CommandText = "DELETE FROM Sessions WHERE ProjectId IS NULL AND StandaloneAppName = @app;";
                    delSess.Parameters.AddWithValue("@app", standaloneAppName.Trim());
                    affected = delSess.ExecuteNonQuery();
                }

                tx.Commit();
                return affected > 0;
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }
    }

    public bool MergeProjects(long targetId, long sourceId)
    {
        if (targetId == sourceId) return false;

        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var tx = conn.BeginTransaction();
            try
            {
                using (var checkCmd = conn.CreateCommand())
                {
                    checkCmd.Transaction = tx;
                    checkCmd.CommandText = "SELECT COUNT(*) FROM Projects WHERE Id IN (@t, @s);";
                    checkCmd.Parameters.AddWithValue("@t", targetId);
                    checkCmd.Parameters.AddWithValue("@s", sourceId);
                    long count = (long)(checkCmd.ExecuteScalar() ?? 0L);
                    if (count < 2)
                    {
                        tx.Rollback();
                        return false;
                    }
                }

                using (var moveSessionsCmd = conn.CreateCommand())
                {
                    moveSessionsCmd.Transaction = tx;
                    moveSessionsCmd.CommandText = "UPDATE Sessions SET ProjectId = @target WHERE ProjectId = @source;";
                    moveSessionsCmd.Parameters.AddWithValue("@target", targetId);
                    moveSessionsCmd.Parameters.AddWithValue("@source", sourceId);
                    moveSessionsCmd.ExecuteNonQuery();
                }

                using (var moveLogsCmd = conn.CreateCommand())
                {
                    moveLogsCmd.Transaction = tx;
                    moveLogsCmd.CommandText = "UPDATE ActivityLogs SET ProjectId = @target WHERE ProjectId = @source;";
                    moveLogsCmd.Parameters.AddWithValue("@target", targetId);
                    moveLogsCmd.Parameters.AddWithValue("@source", sourceId);
                    moveLogsCmd.ExecuteNonQuery();
                }

                using (var deleteCmd = conn.CreateCommand())
                {
                    deleteCmd.Transaction = tx;
                    deleteCmd.CommandText = "DELETE FROM Projects WHERE Id = @source;";
                    deleteCmd.Parameters.AddWithValue("@source", sourceId);
                    deleteCmd.ExecuteNonQuery();
                }

                tx.Commit();
                return true;
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }
    }

    private const string SessionSelectColumns =
        "Id, ProjectId, StandaloneAppName, DetailLabel, StartTime, EndTime, TotalActiveSeconds, UnityEditorSeconds, CodeIdeSeconds, Art3DSeconds, AudioSeconds, ResearchDocsSeconds, Note";

    public Session? GetSessionById(long id)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {SessionSelectColumns} FROM Sessions WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", id);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return ReadSession(reader);
            }
            return null;
        }
    }

    public Session? GetLatestSessionForProject(long projectId)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {SessionSelectColumns} FROM Sessions WHERE ProjectId = @p ORDER BY StartTime DESC LIMIT 1;";
            cmd.Parameters.AddWithValue("@p", projectId);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return ReadSession(reader);
            }
            return null;
        }
    }

    public Session? GetLatestSessionForStandalone(string standaloneAppName, string detailLabel)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {SessionSelectColumns} FROM Sessions WHERE ProjectId IS NULL AND StandaloneAppName = @app AND COALESCE(DetailLabel, '') = @detail ORDER BY StartTime DESC LIMIT 1;";
            cmd.Parameters.AddWithValue("@app", standaloneAppName);
            cmd.Parameters.AddWithValue("@detail", detailLabel);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return ReadSession(reader);
            }
            return null;
        }
    }

    public Session CreateSession(long? projectId, string startTimeUtc, string? standaloneAppName = null, string? detailLabel = null)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO Sessions (ProjectId, StandaloneAppName, DetailLabel, StartTime, EndTime, TotalActiveSeconds, UnityEditorSeconds, CodeIdeSeconds, Art3DSeconds, AudioSeconds, ResearchDocsSeconds, Note)
                VALUES (@p, @sapp, @detail, @st, @st, 0, 0, 0, 0, 0, 0, NULL);
                SELECT last_insert_rowid();
            ";
            cmd.Parameters.AddWithValue("@p", (object?)projectId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@sapp", (object?)standaloneAppName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@detail", (object?)detailLabel ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@st", startTimeUtc);

            long id = (long)(cmd.ExecuteScalar() ?? 0L);

            return new Session
            {
                Id = id,
                ProjectId = projectId,
                StandaloneAppName = standaloneAppName,
                DetailLabel = detailLabel,
                StartTime = startTimeUtc,
                EndTime = startTimeUtc,
                TotalActiveSeconds = 0,
                UnityEditorSeconds = 0,
                CodeIdeSeconds = 0,
                Art3DSeconds = 0,
                AudioSeconds = 0,
                ResearchDocsSeconds = 0
            };
        }
    }

    public void UpdateSession(Session session)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = session.ProjectId.HasValue
                ? @"
                    UPDATE Sessions SET
                        EndTime = @et,
                        TotalActiveSeconds = @tot,
                        UnityEditorSeconds = @ued,
                        CodeIdeSeconds = @cde,
                        Art3DSeconds = @art,
                        AudioSeconds = @aud,
                        ResearchDocsSeconds = @rdc,
                        Note = @note
                    WHERE Id = @id;
                    UPDATE Projects SET LastWorkedAt = @et WHERE Id = @pid;
                "
                : @"
                    UPDATE Sessions SET
                        EndTime = @et,
                        TotalActiveSeconds = @tot,
                        UnityEditorSeconds = @ued,
                        CodeIdeSeconds = @cde,
                        Art3DSeconds = @art,
                        AudioSeconds = @aud,
                        ResearchDocsSeconds = @rdc,
                        Note = @note
                    WHERE Id = @id;
                ";
            cmd.Parameters.AddWithValue("@et", session.EndTime);
            cmd.Parameters.AddWithValue("@tot", session.TotalActiveSeconds);
            cmd.Parameters.AddWithValue("@ued", session.UnityEditorSeconds);
            cmd.Parameters.AddWithValue("@cde", session.CodeIdeSeconds);
            cmd.Parameters.AddWithValue("@art", session.Art3DSeconds);
            cmd.Parameters.AddWithValue("@aud", session.AudioSeconds);
            cmd.Parameters.AddWithValue("@rdc", session.ResearchDocsSeconds);
            cmd.Parameters.AddWithValue("@note", (object?)session.Note ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@id", session.Id);
            if (session.ProjectId.HasValue)
            {
                cmd.Parameters.AddWithValue("@pid", session.ProjectId.Value);
            }
            cmd.ExecuteNonQuery();
        }
    }

    public bool TrimSession(long sessionId, int? trimLastMinutes, string? newStartTime, string? newEndTime)
    {
        lock (_lock)
        {
            var session = GetSessionById(sessionId);
            if (session == null) return false;

            DateTime originalStart = DateTime.Parse(session.StartTime, null, DateTimeStyles.RoundtripKind).ToUniversalTime();
            DateTime originalEnd = DateTime.Parse(session.EndTime, null, DateTimeStyles.RoundtripKind).ToUniversalTime();
            DateTime start = originalStart;
            DateTime end = originalEnd;

            if (trimLastMinutes.HasValue && trimLastMinutes.Value > 0)
            {
                end = end.AddMinutes(-trimLastMinutes.Value);
            }
            if (!string.IsNullOrEmpty(newStartTime) && DateTime.TryParse(newStartTime, null, DateTimeStyles.RoundtripKind, out var parsedStart))
            {
                var utcStart = parsedStart.ToUniversalTime();
                if (utcStart > start) start = utcStart;
            }
            if (!string.IsNullOrEmpty(newEndTime) && DateTime.TryParse(newEndTime, null, DateTimeStyles.RoundtripKind, out var parsedEnd))
            {
                var utcEnd = parsedEnd.ToUniversalTime();
                if (utcEnd < end) end = utcEnd;
            }

            if (end <= start)
            {
                DeleteSession(sessionId);
                return true;
            }

            string startIso = start.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            string endIso = end.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

            DateTime startBucket = new DateTime(start.Year, start.Month, start.Day, start.Hour, start.Minute, 0, DateTimeKind.Utc);
            DateTime endBucket = new DateTime(end.Year, end.Month, end.Day, end.Hour, end.Minute, 0, DateTimeKind.Utc);

            string startBucketIso = startBucket.ToString("yyyy-MM-ddTHH:mm:00Z", CultureInfo.InvariantCulture);
            string endBucketIso = endBucket.ToString("yyyy-MM-ddTHH:mm:00Z", CultureInfo.InvariantCulture);

            using var conn = CreateConnection();
            conn.Open();
            using var tx = conn.BeginTransaction();
            try
            {
                using (var delLogsCmd = conn.CreateCommand())
                {
                    delLogsCmd.Transaction = tx;
                    delLogsCmd.CommandText = "DELETE FROM ActivityLogs WHERE SessionId = @sid AND (BucketStart >= @end OR BucketStart < @start);";
                    delLogsCmd.Parameters.AddWithValue("@sid", sessionId);
                    delLogsCmd.Parameters.AddWithValue("@end", endBucketIso);
                    delLogsCmd.Parameters.AddWithValue("@start", startBucketIso);
                    delLogsCmd.ExecuteNonQuery();
                }

                long total = 0, unityEditor = 0, codeIde = 0, art3D = 0, audio = 0, researchDocs = 0;
                using (var sumCmd = conn.CreateCommand())
                {
                    sumCmd.Transaction = tx;
                    sumCmd.CommandText = "SELECT Category, SUM(Seconds) FROM ActivityLogs WHERE SessionId = @sid GROUP BY Category;";
                    sumCmd.Parameters.AddWithValue("@sid", sessionId);
                    using var reader = sumCmd.ExecuteReader();
                    while (reader.Read())
                    {
                        string cat = reader.GetString(0);
                        long sec = reader.GetInt64(1);
                        total += sec;
                        switch (cat)
                        {
                            case "UnityEditor":
                            case "GameEditor":
                                unityEditor += sec;
                                break;
                            case "CodeIDE": codeIde += sec; break;
                            case "Art3D": art3D += sec; break;
                            case "Audio": audio += sec; break;
                            case "ResearchDocs": researchDocs += sec; break;
                        }
                    }
                }

                using (var updateCmd = conn.CreateCommand())
                {
                    updateCmd.Transaction = tx;
                    updateCmd.CommandText = @"
                        UPDATE Sessions SET
                            StartTime = @st,
                            EndTime = @et,
                            TotalActiveSeconds = @tot,
                            UnityEditorSeconds = @ued,
                            CodeIdeSeconds = @cde,
                            Art3DSeconds = @art,
                            AudioSeconds = @aud,
                            ResearchDocsSeconds = @rdc
                        WHERE Id = @sid;
                    ";
                    updateCmd.Parameters.AddWithValue("@st", startIso);
                    updateCmd.Parameters.AddWithValue("@et", endIso);
                    updateCmd.Parameters.AddWithValue("@tot", total);
                    updateCmd.Parameters.AddWithValue("@ued", unityEditor);
                    updateCmd.Parameters.AddWithValue("@cde", codeIde);
                    updateCmd.Parameters.AddWithValue("@art", art3D);
                    updateCmd.Parameters.AddWithValue("@aud", audio);
                    updateCmd.Parameters.AddWithValue("@rdc", researchDocs);
                    updateCmd.Parameters.AddWithValue("@sid", sessionId);
                    updateCmd.ExecuteNonQuery();
                }

                tx.Commit();
                return true;
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }
    }

    public bool DeleteSession(long sessionId)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Sessions WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", sessionId);
            int affected = cmd.ExecuteNonQuery();
            return affected > 0;
        }
    }

    public List<Session> GetRecentSessions(long projectId, int limit = 50)
    {
        lock (_lock)
        {
            var list = new List<Session>();
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {SessionSelectColumns} FROM Sessions WHERE ProjectId = @p ORDER BY StartTime DESC LIMIT @lim;";
            cmd.Parameters.AddWithValue("@p", projectId);
            cmd.Parameters.AddWithValue("@lim", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadSession(reader));
            }
            return list;
        }
    }

    public void RecordActivity(
        long sessionId,
        long? projectId,
        string bucketMinuteUtc,
        string category,
        int seconds,
        string appName,
        string? standaloneAppName = null,
        string? detailLabel = null)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();

            using var updateCmd = conn.CreateCommand();
            updateCmd.CommandText = @"
                UPDATE ActivityLogs 
                SET Seconds = Seconds + @sec 
                WHERE SessionId = @sid AND BucketStart = @bstart AND Category = @cat AND AppName = @app AND COALESCE(DetailLabel, '') = @detail;
            ";
            updateCmd.Parameters.AddWithValue("@sec", seconds);
            updateCmd.Parameters.AddWithValue("@sid", sessionId);
            updateCmd.Parameters.AddWithValue("@bstart", bucketMinuteUtc);
            updateCmd.Parameters.AddWithValue("@cat", category);
            updateCmd.Parameters.AddWithValue("@app", appName);
            updateCmd.Parameters.AddWithValue("@detail", detailLabel ?? string.Empty);

            int affected = updateCmd.ExecuteNonQuery();
            if (affected == 0)
            {
                using var insertCmd = conn.CreateCommand();
                insertCmd.CommandText = @"
                    INSERT INTO ActivityLogs (SessionId, ProjectId, BucketStart, Category, Seconds, AppName, StandaloneAppName, DetailLabel)
                    VALUES (@sid, @pid, @bstart, @cat, @sec, @app, @sapp, @detail);
                ";
                insertCmd.Parameters.AddWithValue("@sid", sessionId);
                insertCmd.Parameters.AddWithValue("@pid", (object?)projectId ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@bstart", bucketMinuteUtc);
                insertCmd.Parameters.AddWithValue("@cat", category);
                insertCmd.Parameters.AddWithValue("@sec", seconds);
                insertCmd.Parameters.AddWithValue("@app", appName);
                insertCmd.Parameters.AddWithValue("@sapp", (object?)standaloneAppName ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@detail", (object?)detailLabel ?? DBNull.Value);
                insertCmd.ExecuteNonQuery();
            }
        }
    }

    public List<CreativeAppSummaryDto> GetCreativeStudioSummary()
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();

            var appDict = new Dictionary<string, CreativeAppSummaryDto>(StringComparer.OrdinalIgnoreCase);
            var appCategories = new Dictionary<string, ActivityCategory>(StringComparer.OrdinalIgnoreCase);

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
                    SELECT 
                        StandaloneAppName,
                        SUM(TotalActiveSeconds) AS TotalSec,
                        MAX(EndTime) AS LastWorked,
                        COUNT(*) AS SessCount,
                        SUM(Art3DSeconds) AS ArtSec,
                        SUM(AudioSeconds) AS AudioSec,
                        SUM(CodeIdeSeconds) AS CodeSec
                    FROM Sessions
                    WHERE ProjectId IS NULL AND StandaloneAppName IS NOT NULL AND TotalActiveSeconds > 0
                    GROUP BY StandaloneAppName
                    ORDER BY TotalSec DESC;
                ";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    string appName = reader.GetString(0);
                    long totalSec = reader.GetInt64(1);
                    string lastWorked = reader.GetString(2);
                    int sessCount = reader.GetInt32(3);
                    long artSec = reader.GetInt64(4);
                    long audioSec = reader.GetInt64(5);
                    long codeSec = reader.GetInt64(6);

                    var fallbackCat = codeSec >= audioSec && codeSec >= artSec && codeSec > 0
                        ? ActivityCategory.CodeIDE
                        : (audioSec > artSec ? ActivityCategory.Audio : ActivityCategory.Art3D);
                    appCategories[appName] = fallbackCat;
                    var (discipline, colorHex) = CreativeTitleParser.GetDisciplineInfo(appName, fallbackCat);

                    appDict[appName] = new CreativeAppSummaryDto
                    {
                        AppName = appName,
                        Discipline = discipline,
                        DisciplineColorHex = colorHex,
                        TotalSeconds = totalSec,
                        LastWorkedAt = lastWorked,
                        SessionCount = sessCount
                    };
                }
            }

            if (appDict.Count == 0)
            {
                return new List<CreativeAppSummaryDto>();
            }

            using (var filesCmd = conn.CreateCommand())
            {
                filesCmd.CommandText = @"
                    SELECT 
                        StandaloneAppName,
                        COALESCE(NULLIF(DetailLabel, ''), 'Untitled') AS FileLabel,
                        SUM(TotalActiveSeconds) AS FileSec,
                        MAX(EndTime) AS LastWorked
                    FROM Sessions
                    WHERE ProjectId IS NULL AND StandaloneAppName IS NOT NULL AND TotalActiveSeconds > 0
                    GROUP BY StandaloneAppName, FileLabel
                    ORDER BY FileSec DESC, LastWorked DESC;
                ";
                using var reader = filesCmd.ExecuteReader();
                while (reader.Read())
                {
                    string appName = reader.GetString(0);
                    string detailLabel = reader.GetString(1);
                    long fileSec = reader.GetInt64(2);
                    string lastWorked = reader.GetString(3);

                    if (appDict.TryGetValue(appName, out var appSummary))
                    {
                        appSummary.RecentFiles.Add(new CreativeFileStatDto
                        {
                            DetailLabel = detailLabel,
                            TotalSeconds = fileSec,
                            LastWorkedAt = lastWorked
                        });
                    }
                }
            }

            return appDict.Values.OrderByDescending(a => a.TotalSeconds).ToList();
        }
    }

    public long BundleCreativeFiles(BundleCreativeFilesRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.StandaloneAppName) || req.DetailLabels == null || req.DetailLabels.Count == 0)
        {
            throw new ArgumentException("StandaloneAppName and at least one DetailLabel are required.");
        }

        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var tx = conn.BeginTransaction();
            try
            {
                long targetProjectId;
                string nowUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

                if (req.TargetProjectId.HasValue && req.TargetProjectId.Value > 0)
                {
                    using var checkCmd = conn.CreateCommand();
                    checkCmd.Transaction = tx;
                    checkCmd.CommandText = "SELECT COUNT(*) FROM Projects WHERE Id = @id;";
                    checkCmd.Parameters.AddWithValue("@id", req.TargetProjectId.Value);
                    long exists = (long)(checkCmd.ExecuteScalar() ?? 0L);
                    if (exists == 0) throw new InvalidOperationException("Target project does not exist.");
                    targetProjectId = req.TargetProjectId.Value;
                }
                else if (!string.IsNullOrWhiteSpace(req.NewProjectName))
                {
                    using var insProjCmd = conn.CreateCommand();
                    insProjCmd.Transaction = tx;
                    insProjCmd.CommandText = @"
                        INSERT INTO Projects (ProjectGuid, FolderPath, DisplayName, EngineName, UnityVersion, IsPinned, IsArchived, CreatedAt, LastWorkedAt)
                        VALUES (NULL, @path, @name, 'Custom Bundle', 'Custom Bundle', 0, 0, @now, @now);
                        SELECT last_insert_rowid();
                    ";
                    insProjCmd.Parameters.AddWithValue("@path", $"custom://{Guid.NewGuid():N}");
                    insProjCmd.Parameters.AddWithValue("@name", req.NewProjectName.Trim());
                    insProjCmd.Parameters.AddWithValue("@now", nowUtc);
                    targetProjectId = (long)(insProjCmd.ExecuteScalar() ?? 0L);
                }
                else
                {
                    throw new ArgumentException("Either TargetProjectId or NewProjectName must be provided.");
                }

                var paramNames = new List<string>();
                for (int i = 0; i < req.DetailLabels.Count; i++)
                {
                    paramNames.Add($"@lbl{i}");
                }
                string inClause = string.Join(", ", paramNames);

                using (var updSessCmd = conn.CreateCommand())
                {
                    updSessCmd.Transaction = tx;
                    updSessCmd.CommandText = $@"
                        UPDATE Sessions
                        SET ProjectId = @pid,
                            Note = COALESCE(Note, StandaloneAppName || ': ' || COALESCE(NULLIF(DetailLabel, ''), 'Untitled'))
                        WHERE ProjectId IS NULL
                          AND StandaloneAppName = @app
                          AND COALESCE(NULLIF(DetailLabel, ''), 'Untitled') IN ({inClause});
                    ";
                    updSessCmd.Parameters.AddWithValue("@pid", targetProjectId);
                    updSessCmd.Parameters.AddWithValue("@app", req.StandaloneAppName);
                    for (int i = 0; i < req.DetailLabels.Count; i++)
                    {
                        updSessCmd.Parameters.AddWithValue($"@lbl{i}", req.DetailLabels[i]);
                    }
                    updSessCmd.ExecuteNonQuery();
                }

                using (var updLogsCmd = conn.CreateCommand())
                {
                    updLogsCmd.Transaction = tx;
                    updLogsCmd.CommandText = $@"
                        UPDATE ActivityLogs
                        SET ProjectId = @pid
                        WHERE ProjectId IS NULL
                          AND StandaloneAppName = @app
                          AND COALESCE(NULLIF(DetailLabel, ''), 'Untitled') IN ({inClause});
                    ";
                    updLogsCmd.Parameters.AddWithValue("@pid", targetProjectId);
                    updLogsCmd.Parameters.AddWithValue("@app", req.StandaloneAppName);
                    for (int i = 0; i < req.DetailLabels.Count; i++)
                    {
                        updLogsCmd.Parameters.AddWithValue($"@lbl{i}", req.DetailLabels[i]);
                    }
                    updLogsCmd.ExecuteNonQuery();
                }

                using (var updProjCmd = conn.CreateCommand())
                {
                    updProjCmd.Transaction = tx;
                    updProjCmd.CommandText = @"
                        UPDATE Projects
                        SET LastWorkedAt = COALESCE((SELECT MAX(EndTime) FROM Sessions WHERE ProjectId = @pid), LastWorkedAt)
                        WHERE Id = @pid;
                    ";
                    updProjCmd.Parameters.AddWithValue("@pid", targetProjectId);
                    updProjCmd.ExecuteNonQuery();
                }

                tx.Commit();
                return targetProjectId;
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }
    }

    public ProjectAnalyticsDto? GetProjectAnalytics(long projectId)
    {
        lock (_lock)
        {
            var summary = GetAllProjectsSummary().FirstOrDefault(p => p.Id == projectId);
            if (summary == null) return null;

            using var conn = CreateConnection();
            conn.Open();

            var result = new ProjectAnalyticsDto
            {
                Project = summary
            };

            long total = summary.TotalActiveSeconds;
            var categories = new[]
            {
                (Category: "GameEditor", Name: "Game Editor", Color: "#3b82f6", Sec: summary.UnityEditorSeconds),
                (Category: "CodeIDE", Name: "Code / IDE", Color: "#10b981", Sec: summary.CodeIdeSeconds),
                (Category: "Art3D", Name: "Art / 3D", Color: "#8b5cf6", Sec: summary.Art3DSeconds),
                (Category: "Audio", Name: "Audio", Color: "#ec4899", Sec: summary.AudioSeconds),
                (Category: "ResearchDocs", Name: "Research / Docs", Color: "#f59e0b", Sec: summary.ResearchDocsSeconds)
            };

            foreach (var cat in categories)
            {
                double pct = total > 0 ? Math.Round((double)cat.Sec / total * 100.0, 1) : 0.0;
                result.CategoryBreakdown.Add(new CategoryBreakdownDto
                {
                    Category = cat.Category,
                    DisplayName = cat.Name,
                    ColorHex = cat.Color,
                    Seconds = cat.Sec,
                    Percentage = pct
                });
            }

            var daySecondsMap = new Dictionary<string, long>();
            DateTime oneYearAgo = DateTime.UtcNow.Date.AddDays(-364);
            string startIso = oneYearAgo.ToString("yyyy-MM-dd");

            using (var heatmapCmd = conn.CreateCommand())
            {
                heatmapCmd.CommandText = @"
                    SELECT SUBSTR(BucketStart, 1, 10) AS Day, SUM(Seconds) AS DaySec
                    FROM ActivityLogs
                    WHERE ProjectId = @pid AND SUBSTR(BucketStart, 1, 10) >= @startDay
                    GROUP BY Day;
                ";
                heatmapCmd.Parameters.AddWithValue("@pid", projectId);
                heatmapCmd.Parameters.AddWithValue("@startDay", startIso);
                using var reader = heatmapCmd.ExecuteReader();
                while (reader.Read())
                {
                    daySecondsMap[reader.GetString(0)] = reader.GetInt64(1);
                }
            }

            using (var sessionMapCmd = conn.CreateCommand())
            {
                sessionMapCmd.CommandText = @"
                    SELECT SUBSTR(StartTime, 1, 10) AS Day, SUM(TotalActiveSeconds) AS DaySec
                    FROM Sessions
                    WHERE ProjectId = @pid AND SUBSTR(StartTime, 1, 10) >= @startDay
                    GROUP BY Day;
                ";
                sessionMapCmd.Parameters.AddWithValue("@pid", projectId);
                sessionMapCmd.Parameters.AddWithValue("@startDay", startIso);
                using var reader = sessionMapCmd.ExecuteReader();
                while (reader.Read())
                {
                    string day = reader.GetString(0);
                    long sec = reader.GetInt64(1);
                    if (!daySecondsMap.ContainsKey(day) || daySecondsMap[day] < sec)
                    {
                        daySecondsMap[day] = sec;
                    }
                }
            }

            var hourlyMap = new long[24];
            using (var hourlyCmd = conn.CreateCommand())
            {
                hourlyCmd.CommandText = @"
                    SELECT CAST(SUBSTR(BucketStart, 12, 2) AS INTEGER) AS Hour, SUM(Seconds) AS Sec
                    FROM ActivityLogs
                    WHERE ProjectId = @pid
                    GROUP BY Hour;
                ";
                hourlyCmd.Parameters.AddWithValue("@pid", projectId);
                using var reader = hourlyCmd.ExecuteReader();
                while (reader.Read())
                {
                    int hour = reader.GetInt32(0);
                    if (hour >= 0 && hour < 24)
                    {
                        hourlyMap[hour] = reader.GetInt64(1);
                    }
                }
            }
            for (int h = 0; h < 24; h++)
            {
                result.HourlyDistribution.Add(new HourlyDistributionDto
                {
                    Hour = h,
                    Seconds = hourlyMap[h]
                });
            }

            result.RecentSessions = GetRecentSessions(projectId, 50);

            double totalHours = Math.Round(total / 3600.0, 1);
            double avgSessionMinutes = summary.SessionCount > 0 ? Math.Round((double)total / summary.SessionCount / 60.0, 1) : 0.0;

            string topTool = "Engine Editor";
            using (var topCmd = conn.CreateCommand())
            {
                topCmd.CommandText = @"
                    SELECT AppName, SUM(Seconds) as Sec
                    FROM ActivityLogs
                    WHERE ProjectId = @pid
                      AND AppName NOT IN ('Unity.exe', 'UnrealEditor.exe', 'UE4Editor.exe', 'Godot.exe', 'GameMaker.exe')
                      AND AppName NOT LIKE 'Godot%'
                      AND AppName != ''
                    GROUP BY AppName
                    ORDER BY Sec DESC
                    LIMIT 1;
                ";
                topCmd.Parameters.AddWithValue("@pid", projectId);
                var val = topCmd.ExecuteScalar();
                if (val != null && val != DBNull.Value)
                {
                    topTool = val.ToString()!;
                }
            }

            var (longestStreak, currentStreak) = CalculateStreaks(daySecondsMap);

            result.Kpi = new ProjectKpiDto
            {
                TotalHours = totalHours,
                AverageSessionMinutes = avgSessionMinutes,
                LongestStreakDays = longestStreak,
                CurrentStreakDays = currentStreak,
                TopTool = topTool,
                TotalSessions = summary.SessionCount
            };

            return result;
        }
    }

    public GlobalAnalyticsDto GetGlobalAnalytics()
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();

            var result = new GlobalAnalyticsDto();

            using (var countCmd = conn.CreateCommand())
            {
                countCmd.CommandText = "SELECT COUNT(*) FROM Projects;";
                result.TotalProjects = Convert.ToInt32(countCmd.ExecuteScalar() ?? 0);
            }

            long lifetimeSec = 0;
            using (var sessCmd = conn.CreateCommand())
            {
                sessCmd.CommandText = "SELECT COUNT(*), COALESCE(SUM(TotalActiveSeconds), 0) FROM Sessions;";
                using var reader = sessCmd.ExecuteReader();
                if (reader.Read())
                {
                    result.TotalSessions = reader.GetInt32(0);
                    lifetimeSec = reader.GetInt64(1);
                }
            }
            result.LifetimeSeconds = lifetimeSec;
            result.LifetimeHours = Math.Round(lifetimeSec / 3600.0, 1);

            var catMap = new Dictionary<string, long>
            {
                { "GameEditor", 0 }, { "CodeIDE", 0 }, { "Art3D", 0 }, { "Audio", 0 }, { "ResearchDocs", 0 }
            };
            using (var catCmd = conn.CreateCommand())
            {
                catCmd.CommandText = @"
                    SELECT 
                        COALESCE(SUM(UnityEditorSeconds), 0),
                        COALESCE(SUM(CodeIdeSeconds), 0),
                        COALESCE(SUM(Art3DSeconds), 0),
                        COALESCE(SUM(AudioSeconds), 0),
                        COALESCE(SUM(ResearchDocsSeconds), 0)
                    FROM Sessions;
                ";
                using var reader = catCmd.ExecuteReader();
                if (reader.Read())
                {
                    catMap["GameEditor"] = reader.GetInt64(0);
                    catMap["CodeIDE"] = reader.GetInt64(1);
                    catMap["Art3D"] = reader.GetInt64(2);
                    catMap["Audio"] = reader.GetInt64(3);
                    catMap["ResearchDocs"] = reader.GetInt64(4);
                }
            }

            var categoryDefs = new[]
            {
                ("GameEditor", "Game Editor", "#3b82f6"),
                ("CodeIDE", "Code / IDE", "#10b981"),
                ("Art3D", "Art / 3D", "#8b5cf6"),
                ("Audio", "Audio", "#ec4899"),
                ("ResearchDocs", "Research / Docs", "#f59e0b")
            };

            foreach (var (key, name, color) in categoryDefs)
            {
                long sec = catMap[key];
                double pct = lifetimeSec > 0 ? Math.Round((double)sec / lifetimeSec * 100.0, 1) : 0.0;
                result.CategoryTotals.Add(new CategoryBreakdownDto
                {
                    Category = key,
                    DisplayName = name,
                    ColorHex = color,
                    Seconds = sec,
                    Percentage = pct
                });
            }

            var activeDaysMap = new Dictionary<string, long>();
            using (var daysCmd = conn.CreateCommand())
            {
                daysCmd.CommandText = "SELECT DISTINCT SUBSTR(StartTime, 1, 10), SUM(TotalActiveSeconds) FROM Sessions GROUP BY SUBSTR(StartTime, 1, 10);";
                using var reader = daysCmd.ExecuteReader();
                while (reader.Read())
                {
                    activeDaysMap[reader.GetString(0)] = reader.GetInt64(1);
                }
            }
            result.TotalActiveDays = activeDaysMap.Count;
            var (longest, current) = CalculateStreaks(activeDaysMap);
            result.LongestStreakDays = longest;
            result.CurrentStreakDays = current;

            var dayOfWeekSecs = new long[7];
            using (var dowCmd = conn.CreateCommand())
            {
                dowCmd.CommandText = @"
                    SELECT CAST(strftime('%w', StartTime) AS INTEGER) AS Dow, SUM(TotalActiveSeconds) 
                    FROM Sessions 
                    GROUP BY Dow;
                ";
                using var reader = dowCmd.ExecuteReader();
                while (reader.Read())
                {
                    int dow = reader.GetInt32(0);
                    if (dow >= 0 && dow < 7)
                    {
                        dayOfWeekSecs[dow] = reader.GetInt64(1);
                    }
                }
            }
            int maxDow = 0;
            long maxDowSec = -1;
            for (int d = 0; d < 7; d++)
            {
                if (dayOfWeekSecs[d] > maxDowSec)
                {
                    maxDowSec = dayOfWeekSecs[d];
                    maxDow = d;
                }
            }
            string[] dayNames = { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };
            result.MostProductiveDayOfWeek = maxDowSec > 0 ? dayNames[maxDow] : "None";

            DateTime startMonth = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(-11);
            string startMonthIso = startMonth.ToString("yyyy-MM");

            var projectNames = GetAllProjectsSummary().ToDictionary(p => p.Id, p => p.DisplayName);

            var monthlyData = new Dictionary<string, Dictionary<long, long>>();
            for (int m = 0; m < 12; m++)
            {
                string mKey = startMonth.AddMonths(m).ToString("yyyy-MM");
                monthlyData[mKey] = new Dictionary<long, long>();
            }

            using (var monthCmd = conn.CreateCommand())
            {
                monthCmd.CommandText = @"
                    SELECT SUBSTR(StartTime, 1, 7) AS MonthStr, COALESCE(ProjectId, -1) AS Pid, SUM(TotalActiveSeconds) 
                    FROM Sessions 
                    WHERE SUBSTR(StartTime, 1, 7) >= @sm
                    GROUP BY MonthStr, Pid;
                ";
                monthCmd.Parameters.AddWithValue("@sm", startMonthIso);
                using var reader = monthCmd.ExecuteReader();
                while (reader.Read())
                {
                    string mStr = reader.GetString(0);
                    long pid = reader.GetInt64(1);
                    long sec = reader.GetInt64(2);

                    if (monthlyData.TryGetValue(mStr, out var pMap))
                    {
                        pMap[pid] = sec;
                    }
                }
            }

            foreach (var (monthStr, pMap) in monthlyData.OrderBy(kv => kv.Key))
            {
                var monthDto = new MonthlyBreakdownDto
                {
                    Month = monthStr,
                    TotalSeconds = pMap.Values.Sum()
                };
                foreach (var (pid, sec) in pMap)
                {
                    string pName = pid == -1
                        ? "Creative Studio (Standalone)"
                        : (projectNames.TryGetValue(pid, out var n) ? n : $"Project #{pid}");
                    monthDto.Projects.Add(new MonthlyProjectTimeDto
                    {
                        ProjectId = pid,
                        ProjectName = pName,
                        Seconds = sec
                    });
                }
                result.MonthlyBreakdown.Add(monthDto);
            }

            DateTime todayLocal = DateTime.Now.Date;
            DateTime oneYearAgoLocal = todayLocal.AddDays(-364);
            DateTime thirtyDaysAgoLocal = todayLocal.AddDays(-29);
            int daysSinceMon = (7 + (todayLocal.DayOfWeek - DayOfWeek.Monday)) % 7;
            DateTime currentWeekStart = todayLocal.AddDays(-daysSinceMon);
            DateTime twelveWeeksAgo = currentWeekStart.AddDays(-7 * 11);

            var globalDailyMap = new Dictionary<DateTime, long>();
            var dailyProjectMap = new Dictionary<DateTime, Dictionary<long, long>>();
            var weeklyProjectMap = new Dictionary<DateTime, Dictionary<long, long>>();

            for (int i = 0; i < 30; i++)
            {
                dailyProjectMap[thirtyDaysAgoLocal.AddDays(i)] = new Dictionary<long, long>();
            }
            for (int w = 0; w < 12; w++)
            {
                weeklyProjectMap[twelveWeeksAgo.AddDays(w * 7)] = new Dictionary<long, long>();
            }

            var allLogs = GetAllActivityLogsRaw();
            var allSessions = GetAllSessionsRaw();
            var logsBySessionId = allLogs.GroupBy(l => l.SessionId).ToDictionary(g => g.Key, g => g.ToList());

            void AddBucketSeconds(DateTime localDate, long pid, long secs)
            {
                if (secs <= 0) return;
                if (localDate >= oneYearAgoLocal)
                {
                    globalDailyMap[localDate] = globalDailyMap.GetValueOrDefault(localDate) + secs;
                }
                if (dailyProjectMap.TryGetValue(localDate, out var dMap))
                {
                    dMap[pid] = dMap.GetValueOrDefault(pid) + secs;
                }
                int diffMon = (7 + (localDate.DayOfWeek - DayOfWeek.Monday)) % 7;
                DateTime wk = localDate.AddDays(-diffMon);
                if (weeklyProjectMap.TryGetValue(wk, out var wMap))
                {
                    wMap[pid] = wMap.GetValueOrDefault(pid) + secs;
                }
            }

            foreach (var sess in allSessions)
            {
                long pid = sess.ProjectId ?? -1;
                if (logsBySessionId.TryGetValue(sess.Id, out var sLogs) && sLogs.Count > 0)
                {
                    foreach (var log in sLogs)
                    {
                        if (DateTime.TryParse(log.BucketStart, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var bUtc))
                        {
                            AddBucketSeconds(bUtc.ToLocalTime().Date, pid, log.Seconds);
                        }
                    }
                }
                else if (sess.TotalActiveSeconds > 0 &&
                         DateTime.TryParse(sess.StartTime, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var sUtc))
                {
                    AddBucketSeconds(sUtc.ToLocalTime().Date, pid, sess.TotalActiveSeconds);
                }
            }

            foreach (var (weekDate, pMap) in weeklyProjectMap.OrderBy(kv => kv.Key))
            {
                var dto = new MonthlyBreakdownDto
                {
                    Month = weekDate.ToString("MMM d", CultureInfo.InvariantCulture),
                    TotalSeconds = pMap.Values.Sum()
                };
                foreach (var (pid, sec) in pMap)
                {
                    string pName = pid == -1
                        ? "Creative Studio (Standalone)"
                        : (projectNames.TryGetValue(pid, out var n) ? n : $"Project #{pid}");
                    dto.Projects.Add(new MonthlyProjectTimeDto { ProjectId = pid, ProjectName = pName, Seconds = sec });
                }
                result.WeeklyBreakdown.Add(dto);
            }

            foreach (var (dayDate, pMap) in dailyProjectMap.OrderBy(kv => kv.Key))
            {
                var dto = new MonthlyBreakdownDto
                {
                    Month = dayDate.ToString("MMM d", CultureInfo.InvariantCulture),
                    TotalSeconds = pMap.Values.Sum()
                };
                foreach (var (pid, sec) in pMap)
                {
                    string pName = pid == -1
                        ? "Creative Studio (Standalone)"
                        : (projectNames.TryGetValue(pid, out var n) ? n : $"Project #{pid}");
                    dto.Projects.Add(new MonthlyProjectTimeDto { ProjectId = pid, ProjectName = pName, Seconds = sec });
                }
                result.DailyBreakdown.Add(dto);
            }

            for (int i = 0; i < 365; i++)
            {
                DateTime d = oneYearAgoLocal.AddDays(i);
                long sec = globalDailyMap.GetValueOrDefault(d);
                int level = 0;
                if (sec > 0 && sec < 1800) level = 1;          // < 30 min
                else if (sec >= 1800 && sec < 7200) level = 2;
                else if (sec >= 7200 && sec < 14400) level = 3;// 2h - 4h
                else if (sec >= 14400) level = 4;

                result.Heatmap.Add(new HeatmapDayDto
                {
                    Date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Seconds = sec,
                    Level = level
                });
            }

            return result;
        }
    }

    public long GetTodayActiveSeconds()
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            DateTime localStart = DateTime.Now.Date;
            DateTime utcStart = localStart.ToUniversalTime();
            DateTime utcEnd = localStart.AddDays(1).ToUniversalTime();

            string startIso = utcStart.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            string endIso = utcEnd.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(SUM(TotalActiveSeconds), 0) FROM Sessions WHERE StartTime >= @start AND StartTime < @end;";
            cmd.Parameters.AddWithValue("@start", startIso);
            cmd.Parameters.AddWithValue("@end", endIso);
            return (long)(cmd.ExecuteScalar() ?? 0L);
        }
    }

    private static (int Longest, int Current) CalculateStreaks(Dictionary<string, long> daySeconds)
    {
        var activeDays = daySeconds.Where(kv => kv.Value > 0)
                                   .Select(kv => DateTime.Parse(kv.Key))
                                   .OrderBy(d => d)
                                   .Distinct()
                                   .ToList();

        if (activeDays.Count == 0) return (0, 0);

        int longest = 0;
        int current = 0;
        int streak = 0;
        DateTime? prev = null;

        foreach (var day in activeDays)
        {
            if (prev == null || (day - prev.Value).TotalDays == 1)
            {
                streak++;
            }
            else
            {
                streak = 1;
            }
            if (streak > longest) longest = streak;
            prev = day;
        }

        DateTime today = DateTime.UtcNow.Date;
        DateTime yesterday = today.AddDays(-1);

        if (activeDays.Contains(today))
        {
            current = 1;
            DateTime check = yesterday;
            while (activeDays.Contains(check))
            {
                current++;
                check = check.AddDays(-1);
            }
        }
        else if (activeDays.Contains(yesterday))
        {
            current = 1;
            DateTime check = yesterday.AddDays(-1);
            while (activeDays.Contains(check))
            {
                current++;
                check = check.AddDays(-1);
            }
        }

        return (longest, current);
    }

    public List<AppRule> GetAllRules()
    {
        lock (_lock)
        {
            var list = new List<AppRule>();
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, ProcessName, Category, TitleKeyword FROM AppRules ORDER BY Category, ProcessName;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new AppRule
                {
                    Id = reader.GetInt64(0),
                    ProcessName = reader.GetString(1),
                    Category = reader.GetString(2),
                    TitleKeyword = reader.IsDBNull(3) ? null : reader.GetString(3)
                });
            }
            return list;
        }
    }

    public AppRule AddRule(string processName, string category, string? titleKeyword)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO AppRules (ProcessName, Category, TitleKeyword)
                VALUES (@p, @c, @k);
                SELECT last_insert_rowid();
            ";
            cmd.Parameters.AddWithValue("@p", processName.Trim());
            cmd.Parameters.AddWithValue("@c", category.Trim());
            cmd.Parameters.AddWithValue("@k", string.IsNullOrWhiteSpace(titleKeyword) ? (object)DBNull.Value : titleKeyword.Trim());

            long id = (long)(cmd.ExecuteScalar() ?? 0L);

            return new AppRule
            {
                Id = id,
                ProcessName = processName.Trim(),
                Category = category.Trim(),
                TitleKeyword = string.IsNullOrWhiteSpace(titleKeyword) ? null : titleKeyword.Trim()
            };
        }
    }

    public bool DeleteRule(long id)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM AppRules WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public string GetSetting(string key, string defaultValue)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Value FROM Settings WHERE Key = @k;";
            cmd.Parameters.AddWithValue("@k", key);
            var result = cmd.ExecuteScalar();
            return result?.ToString() ?? defaultValue;
        }
    }

    public void SetSetting(string key, string value)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO Settings (Key, Value) VALUES (@k, @v) ON CONFLICT(Key) DO UPDATE SET Value = @v;";
            cmd.Parameters.AddWithValue("@k", key);
            cmd.Parameters.AddWithValue("@v", value);
            cmd.ExecuteNonQuery();
        }
    }

    public TrackerSettings GetAllSettings()
    {
        lock (_lock)
        {
            var settings = new TrackerSettings();
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Key, Value FROM Settings;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string key = reader.GetString(0);
                string val = reader.GetString(1);
                switch (key)
                {
                    case "IdleThresholdSeconds":
                        if (int.TryParse(val, out int its)) settings.IdleThresholdSeconds = its;
                        break;
                    case "Port":
                        if (int.TryParse(val, out int p)) settings.Port = p;
                        break;
                    case "BrowserKeywordFilterEnabled":
                        if (bool.TryParse(val, out bool bkf)) settings.BrowserKeywordFilterEnabled = bkf;
                        break;
                    case "StartWithWindows":
                        if (bool.TryParse(val, out bool sww)) settings.StartWithWindows = sww;
                        break;
                    case "DisplayName":
                        settings.DisplayName = val;
                        break;
                    case "JoinedAt":
                        settings.JoinedAt = val;
                        break;
                    case "EquippedTag":
                        settings.EquippedTag = string.IsNullOrWhiteSpace(val) ? null : val;
                        break;
                    case "FriendCode":
                        settings.FriendCode = val;
                        break;
                    case "SupabaseUrl":
                        if (!string.IsNullOrWhiteSpace(val)) settings.SupabaseUrl = val;
                        break;
                    case "SupabaseAnonKey":
                        if (!string.IsNullOrWhiteSpace(val)) settings.SupabaseAnonKey = val;
                        break;
                }
            }
            return settings;
        }
    }

    public List<FriendEntry> GetFriends()
    {
        lock (_lock)
        {
            var list = new List<FriendEntry>();
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT FriendCode, Alias, AddedAt FROM Friends ORDER BY AddedAt DESC;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new FriendEntry
                {
                    FriendCode = reader.GetString(0),
                    Alias = reader.IsDBNull(1) ? null : reader.GetString(1),
                    AddedAt = reader.GetString(2)
                });
            }
            return list;
        }
    }

    public FriendEntry AddFriend(string friendCode, string? alias = null)
    {
        string normalized = friendCode.Trim().ToUpperInvariant();
        string nowUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO Friends (FriendCode, Alias, AddedAt)
                VALUES (@fc, @al, @now)
                ON CONFLICT(FriendCode) DO UPDATE SET Alias = COALESCE(@al, Alias);
            ";
            cmd.Parameters.AddWithValue("@fc", normalized);
            cmd.Parameters.AddWithValue("@al", string.IsNullOrWhiteSpace(alias) ? (object)DBNull.Value : alias.Trim());
            cmd.Parameters.AddWithValue("@now", nowUtc);
            cmd.ExecuteNonQuery();
        }

        return new FriendEntry
        {
            FriendCode = normalized,
            Alias = string.IsNullOrWhiteSpace(alias) ? null : alias.Trim(),
            AddedAt = nowUtc
        };
    }

    public bool RemoveFriend(string friendCode)
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Friends WHERE FriendCode = @fc;";
            cmd.Parameters.AddWithValue("@fc", friendCode.Trim());
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public (long TotalAllTimeSeconds, Dictionary<DateTime, long> DailySeconds) GetGamificationTimeTotals()
    {
        lock (_lock)
        {
            var dailySeconds = new Dictionary<DateTime, long>();
            long totalAllTimeSeconds = 0;

            using var conn = CreateConnection();
            conn.Open();

            var sessionsWithLogs = new HashSet<long>();

            using (var logCmd = conn.CreateCommand())
            {
                logCmd.CommandText = "SELECT SessionId, BucketStart, Seconds FROM ActivityLogs WHERE Seconds > 0;";
                using var reader = logCmd.ExecuteReader();
                while (reader.Read())
                {
                    long sessionId = reader.GetInt64(0);
                    sessionsWithLogs.Add(sessionId);

                    string bucketStart = reader.GetString(1);
                    long sec = reader.GetInt64(2);
                    if (DateTime.TryParse(bucketStart, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var bucketUtc))
                    {
                        DateTime day = bucketUtc.ToLocalTime().Date;
                        dailySeconds[day] = dailySeconds.GetValueOrDefault(day) + sec;
                    }
                }
            }

            using (var sessCmd = conn.CreateCommand())
            {
                sessCmd.CommandText = "SELECT Id, StartTime, TotalActiveSeconds FROM Sessions WHERE TotalActiveSeconds > 0;";
                using var reader = sessCmd.ExecuteReader();
                while (reader.Read())
                {
                    long sessionId = reader.GetInt64(0);
                    string startTime = reader.GetString(1);
                    long totalSec = reader.GetInt64(2);
                    totalAllTimeSeconds += totalSec;

                    if (!sessionsWithLogs.Contains(sessionId) &&
                        DateTime.TryParse(startTime, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var startUtc))
                    {
                        DateTime day = startUtc.ToLocalTime().Date;
                        dailySeconds[day] = dailySeconds.GetValueOrDefault(day) + totalSec;
                    }
                }
            }

            return (totalAllTimeSeconds, dailySeconds);
        }
    }

    public List<Session> GetAllSessionsRaw()
    {
        lock (_lock)
        {
            var list = new List<Session>();
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {SessionSelectColumns} FROM Sessions ORDER BY StartTime ASC;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadSession(reader));
            }
            return list;
        }
    }

    public List<ActivityLog> GetAllActivityLogsRaw()
    {
        lock (_lock)
        {
            var list = new List<ActivityLog>();
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, SessionId, ProjectId, BucketStart, Category, Seconds, AppName, StandaloneAppName, DetailLabel FROM ActivityLogs ORDER BY BucketStart ASC;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new ActivityLog
                {
                    Id = reader.GetInt64(0),
                    SessionId = reader.GetInt64(1),
                    ProjectId = reader.IsDBNull(2) ? null : reader.GetInt64(2),
                    BucketStart = reader.GetString(3),
                    Category = reader.GetString(4),
                    Seconds = reader.GetInt64(5),
                    AppName = reader.GetString(6),
                    StandaloneAppName = reader.IsDBNull(7) ? null : reader.GetString(7),
                    DetailLabel = reader.IsDBNull(8) ? null : reader.GetString(8)
                });
            }
            return list;
        }
    }

    private static readonly string[] CreatorFriendCodes = new[] { "TR-ZQ6Q-NA" };

    public static bool IsCreatorFriendCode(string? friendCode) =>
        !string.IsNullOrWhiteSpace(friendCode) &&
        CreatorFriendCodes.Any(c => c.Equals(friendCode.Trim(), StringComparison.OrdinalIgnoreCase));

    public (long Editor, long Code, long Art, long Audio, long Research) GetCumulativeCategoryTotals()
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT
                    COALESCE(SUM(UnityEditorSeconds), 0),
                    COALESCE(SUM(CodeIdeSeconds), 0),
                    COALESCE(SUM(Art3DSeconds), 0),
                    COALESCE(SUM(AudioSeconds), 0),
                    COALESCE(SUM(ResearchDocsSeconds), 0)
                FROM Sessions;
            ";
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return (
                    reader.GetInt64(0),
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    reader.GetInt64(3),
                    reader.GetInt64(4));
            }
            return (0, 0, 0, 0, 0);
        }
    }

    public List<TopToolStatDto> GetTopSoftwareTools(int limit = 12)
    {
        lock (_lock)
        {
            var list = new List<TopToolStatDto>();
            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT
                    COALESCE(NULLIF(StandaloneAppName, ''), AppName) AS ToolName,
                    MAX(CASE WHEN Category = 'UnityEditor' THEN 'GameEditor' ELSE Category END) AS Cat,
                    SUM(Seconds) AS TotalSec
                FROM ActivityLogs
                WHERE Seconds > 0 AND AppName != ''
                GROUP BY ToolName
                ORDER BY TotalSec DESC
                LIMIT @lim;
            ";
            cmd.Parameters.AddWithValue("@lim", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string rawName = reader.GetString(0);
                string cleanName = rawName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? rawName[..^4]
                    : rawName;
                list.Add(new TopToolStatDto
                {
                    Name = cleanName,
                    Category = reader.GetString(1),
                    Seconds = reader.GetInt64(2)
                });
            }
            return list;
        }
    }

    public Dictionary<string, long> Get365DayHeatmapMap()
    {
        var global = GetGlobalAnalytics();
        return global.Heatmap
            .Where(h => h.Seconds > 0)
            .ToDictionary(h => h.Date, h => h.Seconds);
    }

    public static List<AchievementTagDto> GetTagCatalogDefinitions() => new()
    {
        new AchievementTagDto
        {
            Id = "0x3E8",
            Name = "0x3E8",
            Tooltip = "logged 1,000+ hours writing code",
            Category = "CodeIDE",
            ColorHex = "#a6e3a1",
            IconType = "code",
            RequirementLabel = "1,000h in Code / IDE"
        },
        new AchievementTagDto
        {
            Id = "#FF00FF",
            Name = "#FF00FF",
            Tooltip = "logged 1,000+ hours in Art & 3D tools",
            Category = "Art3D",
            ColorHex = "#cba6f7",
            IconType = "art",
            RequirementLabel = "1,000h in Art & 3D"
        },
        new AchievementTagDto
        {
            Id = "0dBFS",
            Name = "0dBFS",
            Tooltip = "logged 1,000+ hours in Audio tools",
            Category = "Audio",
            ColorHex = "#f5c2e7",
            IconType = "audio",
            RequirementLabel = "1,000h in Audio tools"
        },
        new AchievementTagDto
        {
            Id = "World Origin",
            Name = "World Origin",
            Tooltip = "logged 1,000+ hours in GameEditor",
            Category = "GameEditor",
            ColorHex = "#89b4fa",
            IconType = "editor",
            RequirementLabel = "1,000h in GameEditor"
        },
        new AchievementTagDto
        {
            Id = "SINGULARITY",
            Name = "SINGULARITY",
            Tooltip = "10,000 hours logged in a single discipline. Absolute mastery.",
            Category = "Mastery",
            ColorHex = "#cba6f7",
            IconType = "singularity",
            IsAnimated = true,
            RequirementLabel = "10,000h in any discipline"
        }
    };

    public List<AchievementTagDto> EvaluateAndGetTags(string friendCode, string? equippedTag)
    {
        const long ThousandHoursSec = 3_600_000L;
        const long TenThousandHoursSec = 36_000_000L;

        var (editorSec, codeSec, artSec, audioSec, researchSec) = GetCumulativeCategoryTotals();
        long maxDiscipline = Math.Max(editorSec, Math.Max(codeSec, Math.Max(artSec, Math.Max(audioSec, researchSec))));

        var naturalUnlocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (codeSec >= ThousandHoursSec) naturalUnlocks.Add("0x3E8");
        if (artSec >= ThousandHoursSec) naturalUnlocks.Add("#FF00FF");
        if (audioSec >= ThousandHoursSec) naturalUnlocks.Add("0dBFS");
        if (editorSec >= ThousandHoursSec) naturalUnlocks.Add("World Origin");
        if (maxDiscipline >= TenThousandHoursSec) naturalUnlocks.Add("SINGULARITY");

        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();

            string nowUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

            foreach (string tagId in naturalUnlocks)
            {
                using var insCmd = conn.CreateCommand();
                insCmd.CommandText = @"
                    INSERT INTO UnlockedTags (TagId, UnlockedAt, IsTestUnlock)
                    VALUES (@id, @now, 0)
                    ON CONFLICT(TagId) DO UPDATE SET IsTestUnlock = 0;
                ";
                insCmd.Parameters.AddWithValue("@id", tagId);
                insCmd.Parameters.AddWithValue("@now", nowUtc);
                insCmd.ExecuteNonQuery();
            }

            var storedMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var selCmd = conn.CreateCommand())
            {
                selCmd.CommandText = "SELECT TagId, UnlockedAt FROM UnlockedTags WHERE IsTestUnlock = 0;";
                using var reader = selCmd.ExecuteReader();
                while (reader.Read())
                {
                    storedMap[reader.GetString(0)] = reader.GetString(1);
                }
            }

            var catalog = GetTagCatalogDefinitions();
            foreach (var tag in catalog)
            {
                bool unlocked = naturalUnlocks.Contains(tag.Id) || storedMap.ContainsKey(tag.Id);
                tag.IsNaturallyUnlocked = unlocked;
                tag.IsUnlocked = unlocked;
                tag.UnlockedAt = storedMap.TryGetValue(tag.Id, out var ts) ? ts : null;
                tag.IsEquipped = tag.IsUnlocked &&
                                 !string.IsNullOrWhiteSpace(equippedTag) &&
                                 string.Equals(tag.Id, equippedTag, StringComparison.OrdinalIgnoreCase);
            }

            return catalog;
        }
    }

    public bool EquipTag(string? tagId)
    {
        var settings = GetAllSettings();
        if (string.IsNullOrWhiteSpace(tagId))
        {
            SetSetting("EquippedTag", "");
            return true;
        }

        var tags = EvaluateAndGetTags(settings.FriendCode, settings.EquippedTag);
        var target = tags.FirstOrDefault(t => t.Id.Equals(tagId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (target == null || !target.IsUnlocked)
        {
            return false;
        }

        SetSetting("EquippedTag", target.Id);
        return true;
    }

    public string ExportDatabaseToJson()
    {
        lock (_lock)
        {
            using var conn = CreateConnection();
            conn.Open();

            var projects = GetAllProjectsSummary();
            var sessions = new List<Session>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"SELECT {SessionSelectColumns} FROM Sessions ORDER BY StartTime ASC;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    sessions.Add(ReadSession(reader));
                }
            }

            var rules = GetAllRules();
            var settings = GetAllSettings();
            var creativeApps = GetCreativeStudioSummary();

            var exportObject = new
            {
                ExportedAtUtc = DateTime.UtcNow.ToString("o"),
                Version = "2.0",
                Projects = projects,
                CreativeStudio = creativeApps,
                Sessions = sessions,
                Rules = rules,
                Settings = settings
            };

            return JsonSerializer.Serialize(exportObject, new JsonSerializerOptions { WriteIndented = true });
        }
    }

    public string ExportSessionsToCsv()
    {
        lock (_lock)
        {
            var projects = GetAllProjectsSummary().ToDictionary(p => p.Id, p => p.DisplayName);
            var sb = new StringBuilder();
            sb.AppendLine("SessionId,ProjectId,ProjectName,StandaloneAppName,DetailLabel,StartTime,EndTime,TotalActiveSeconds,TotalActiveHours,UnityEditorSeconds,CodeIdeSeconds,Art3DSeconds,AudioSeconds,ResearchDocsSeconds,Note");

            using var conn = CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {SessionSelectColumns} FROM Sessions ORDER BY StartTime DESC;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var s = ReadSession(reader);
                string pName = s.ProjectId.HasValue
                    ? (projects.TryGetValue(s.ProjectId.Value, out var name) ? name : $"Project #{s.ProjectId}")
                    : $"Creative Studio ({s.StandaloneAppName ?? "App"})";
                double hours = Math.Round(s.TotalActiveSeconds / 3600.0, 2);
                string escapedNote = s.Note != null ? $"\"{s.Note.Replace("\"", "\"\"")}\"" : "";
                string escapedPName = $"\"{pName.Replace("\"", "\"\"")}\"";
                string escapedSApp = s.StandaloneAppName != null ? $"\"{s.StandaloneAppName.Replace("\"", "\"\"")}\"" : "";
                string escapedDetail = s.DetailLabel != null ? $"\"{s.DetailLabel.Replace("\"", "\"\"")}\"" : "";

                sb.AppendLine($"{s.Id},{s.ProjectId?.ToString() ?? ""},{escapedPName},{escapedSApp},{escapedDetail},{s.StartTime},{s.EndTime},{s.TotalActiveSeconds},{hours},{s.UnityEditorSeconds},{s.CodeIdeSeconds},{s.Art3DSeconds},{s.AudioSeconds},{s.ResearchDocsSeconds},{escapedNote}");
            }

            return sb.ToString();
        }
    }

    private static Project ReadProject(SqliteDataReader reader)
    {
        return new Project
        {
            Id = reader.GetInt64(0),
            ProjectGuid = reader.IsDBNull(1) ? null : reader.GetString(1),
            FolderPath = reader.GetString(2),
            DisplayName = reader.GetString(3),
            EngineName = reader.IsDBNull(4) ? "Unity" : reader.GetString(4),
            UnityVersion = reader.IsDBNull(5) ? null : reader.GetString(5),
            IsPinned = reader.GetInt32(6) == 1,
            IsArchived = reader.GetInt32(7) == 1,
            CreatedAt = reader.GetString(8),
            LastWorkedAt = reader.GetString(9)
        };
    }

    private static Session ReadSession(SqliteDataReader reader)
    {
        return new Session
        {
            Id = reader.GetInt64(0),
            ProjectId = reader.IsDBNull(1) ? null : reader.GetInt64(1),
            StandaloneAppName = reader.IsDBNull(2) ? null : reader.GetString(2),
            DetailLabel = reader.IsDBNull(3) ? null : reader.GetString(3),
            StartTime = reader.GetString(4),
            EndTime = reader.GetString(5),
            TotalActiveSeconds = reader.GetInt64(6),
            UnityEditorSeconds = reader.GetInt64(7),
            CodeIdeSeconds = reader.GetInt64(8),
            Art3DSeconds = reader.GetInt64(9),
            AudioSeconds = reader.GetInt64(10),
            ResearchDocsSeconds = reader.GetInt64(11),
            Note = reader.IsDBNull(12) ? null : reader.GetString(12)
        };
    }
}

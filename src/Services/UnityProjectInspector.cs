using System.Diagnostics;
using System.Management;
using System.Text.RegularExpressions;

namespace UnityTimeTracker.Services;

public class OpenUnityProjectInfo
{
    public int ProcessId { get; set; }
    public string EngineName { get; set; } = "Unity";
    public string FolderPath { get; set; } = string.Empty;
    public string ProjectName { get; set; } = string.Empty;
    public string? UnityVersion { get; set; }
    public string? ProjectGuid { get; set; }
    public bool UsesDynamicTitle { get; set; }
    public DateTime LastFocusedTimestamp { get; set; } = DateTime.UtcNow;
}

public class UnityProjectInspector
{
    private static readonly Regex UnityProjectPathRegex = new(
        @"-projectPath\s+(?:""([^""]+)""|'([^']*)'|([^\s]+))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UnityEditorVersionRegex = new(
        @"m_EditorVersion:\s*([^\r\n]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UnityProductGuidRegex = new(
        @"(?:productGUID|cloudProjectId):\s*([a-fA-F0-9\-]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UprojectFileRegex = new(
        @"(?:""([^""]+\.uproject)""|'([^']+\.uproject)'|([^\s""'=]+\.uproject))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UnrealAssociationRegex = new(
        @"""EngineAssociation""\s*:\s*""([^""]+)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UnrealExeVersionRegex = new(
        @"UE[_-](\d+\.\d+(?:\.\d+)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GodotPathArgRegex = new(
        @"--path\s+(?:""([^""]+)""|'([^']*)'|([^\s]+))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GodotProjectFileRegex = new(
        @"(?:""([^""]*project\.godot)""|'([^']*project\.godot)'|([^\s""'=]*project\.godot))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GodotNameRegex = new(
        @"config/name\s*=\s*""([^""]+)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GodotFeaturesRegex = new(
        @"config/features\s*=\s*PackedStringArray\(([^)]+)\)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GodotExeVersionRegex = new(
        @"_v(\d+\.\d+(?:\.\d+)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GameMakerFileRegex = new(
        @"(?:""([^""]+\.(?:yyp|gmx))""|'([^']+\.(?:yyp|gmx))'|([^\s""'=]+\.(?:yyp|gmx)))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GameMakerIdeVersionRegex = new(
        @"""IDEVersion""\s*:\s*""([^""]+)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly Dictionary<int, OpenUnityProjectInfo> _cache = new();
    private readonly HashSet<int> _invalidPids = new();
    private readonly Dictionary<int, string> _lastTitleByPid = new();
    private DateTime _lastGodotDiscoveryUtc = DateTime.MinValue;

    private static readonly string[] ExactEngineProcessNames = new[]
    {
        "Unity", "UnrealEditor", "UE4Editor", "GameMaker", "GameMaker-Studio"
    };

    public List<OpenUnityProjectInfo> GetRunningProjects()
    {
        var runningPids = new HashSet<int>();
        var candidateProcs = new List<Process>();

        try
        {
            foreach (var name in ExactEngineProcessNames)
            {
                try
                {
                    var matches = Process.GetProcessesByName(name);
                    if (matches.Length > 0) candidateProcs.AddRange(matches);
                }
                catch { }
            }

            bool scanForNewGodot = (DateTime.UtcNow - _lastGodotDiscoveryUtc).TotalSeconds >= 10.0;
            if (scanForNewGodot)
            {
                _lastGodotDiscoveryUtc = DateTime.UtcNow;
                Process[]? allProcs = null;
                try
                {
                    allProcs = Process.GetProcesses();
                    foreach (var p in allProcs)
                    {
                        bool keep = false;
                        try
                        {
                            string pn = p.ProcessName;
                            if (pn.StartsWith("Godot", StringComparison.OrdinalIgnoreCase) &&
                                !pn.Contains("Crash", StringComparison.OrdinalIgnoreCase))
                            {
                                candidateProcs.Add(p);
                                keep = true;
                            }
                        }
                        catch { }

                        if (!keep)
                        {
                            try { p.Dispose(); } catch { }
                        }
                    }
                }
                catch { }
            }
            else
            {
                foreach (var kv in _cache)
                {
                    if (!kv.Value.EngineName.Equals("Godot", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        candidateProcs.Add(Process.GetProcessById(kv.Key));
                    }
                    catch { }
                }
            }

            foreach (var proc in candidateProcs)
            {
                string procName;
                int pid;
                try
                {
                    procName = proc.ProcessName;
                    pid = proc.Id;
                }
                catch
                {
                    continue;
                }

                string? engine = IdentifyEngineProcess(procName);
                if (engine == null)
                {
                    continue;
                }

                runningPids.Add(pid);

                if (_cache.TryGetValue(pid, out var cached) && !cached.UsesDynamicTitle)
                {
                    continue;
                }

                if (_invalidPids.Contains(pid))
                {
                    continue;
                }

                string mainTitle = string.Empty;
                try { mainTitle = proc.MainWindowTitle ?? string.Empty; } catch { }

                if (_lastTitleByPid.TryGetValue(pid, out var prevTitle) &&
                    string.Equals(prevTitle, mainTitle, StringComparison.Ordinal) &&
                    (cached != null || engine is "GameMaker" or "Unreal" or "Godot"))
                {
                    continue;
                }
                _lastTitleByPid[pid] = mainTitle;

                var info = InspectProcess(pid, procName, engine, mainTitle);
                if (info != null)
                {
                    if (cached != null &&
                        string.Equals(cached.FolderPath, info.FolderPath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    _cache[pid] = info;
                }
                else
                {
                    bool supportsTitleFallback = engine is "GameMaker" or "Unreal" or "Godot";
                    if (supportsTitleFallback)
                    {
                        _cache.Remove(pid);
                    }
                    else
                    {
                        _invalidPids.Add(pid);
                    }
                }
            }
        }
        finally
        {
            foreach (var p in candidateProcs)
            {
                try { p.Dispose(); } catch { }
            }
        }

        foreach (var deadPid in _cache.Keys.Where(k => !runningPids.Contains(k)).ToList())
        {
            _cache.Remove(deadPid);
        }

        foreach (var deadPid in _invalidPids.Where(k => !runningPids.Contains(k)).ToList())
        {
            _invalidPids.Remove(deadPid);
        }

        foreach (var deadPid in _lastTitleByPid.Keys.Where(k => !runningPids.Contains(k)).ToList())
        {
            _lastTitleByPid.Remove(deadPid);
        }

        return _cache.Values.ToList();
    }

    public static string? IdentifyEngineProcess(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return null;

        if (processName.Equals("Unity", StringComparison.OrdinalIgnoreCase))
            return "Unity";

        if (processName.Equals("UnrealEditor", StringComparison.OrdinalIgnoreCase) ||
            processName.Equals("UE4Editor", StringComparison.OrdinalIgnoreCase))
            return "Unreal";

        if (processName.StartsWith("Godot", StringComparison.OrdinalIgnoreCase) &&
            !processName.Contains("Crash", StringComparison.OrdinalIgnoreCase))
            return "Godot";

        if (processName.Equals("GameMaker", StringComparison.OrdinalIgnoreCase) ||
            processName.Equals("GameMaker-Studio", StringComparison.OrdinalIgnoreCase))
            return "GameMaker";

        return null;
    }

    public void MarkProjectFocused(int pid)
    {
        if (_cache.TryGetValue(pid, out var project))
        {
            project.LastFocusedTimestamp = DateTime.UtcNow;
        }
    }

    public OpenUnityProjectInfo? GetMostRecentlyFocusedProject()
    {
        if (_cache.Count == 0) return null;
        return _cache.Values.OrderByDescending(p => p.LastFocusedTimestamp).FirstOrDefault();
    }

    public OpenUnityProjectInfo? GetProjectByPid(int pid)
    {
        _cache.TryGetValue(pid, out var project);
        return project;
    }

    private OpenUnityProjectInfo? InspectProcess(int pid, string procName, string engine, string windowTitle)
    {
        string? commandLine = GetProcessCommandLine(pid);

        return engine switch
        {
            "Unity" => InspectUnityProcess(pid, commandLine),
            "Unreal" => InspectUnrealProcess(pid, commandLine, windowTitle),
            "Godot" => InspectGodotProcess(pid, procName, commandLine, windowTitle),
            "GameMaker" => InspectGameMakerProcess(pid, commandLine, windowTitle),
            _ => null
        };
    }

    private static OpenUnityProjectInfo? InspectUnityProcess(int pid, string? commandLine)
    {
        string? rawPath = ExtractUnityProjectPath(commandLine);
        if (string.IsNullOrWhiteSpace(rawPath)) return null;

        try
        {
            string fullPath = Path.GetFullPath(rawPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!Directory.Exists(fullPath)) return null;

            string projectName = Path.GetFileName(fullPath);
            if (string.IsNullOrWhiteSpace(projectName)) projectName = fullPath;

            return new OpenUnityProjectInfo
            {
                ProcessId = pid,
                EngineName = "Unity",
                FolderPath = fullPath,
                ProjectName = projectName,
                UnityVersion = ParseUnityVersion(fullPath),
                ProjectGuid = ParseUnityProjectGuid(fullPath),
                LastFocusedTimestamp = DateTime.UtcNow
            };
        }
        catch
        {
            return null;
        }
    }

    private static OpenUnityProjectInfo? InspectUnrealProcess(int pid, string? commandLine, string windowTitle)
    {
        string? uprojectPath = ExtractMatchGroup(UprojectFileRegex, commandLine);
        if (!string.IsNullOrWhiteSpace(uprojectPath))
        {
            try
            {
                string fullFile = Path.GetFullPath(uprojectPath);
                if (File.Exists(fullFile))
                {
                    string folderPath = Path.GetDirectoryName(fullFile)!
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string projectName = Path.GetFileNameWithoutExtension(fullFile);
                    string? version = ParseUnrealVersion(fullFile, commandLine);

                    return new OpenUnityProjectInfo
                    {
                        ProcessId = pid,
                        EngineName = "Unreal",
                        FolderPath = folderPath,
                        ProjectName = projectName,
                        UnityVersion = version,
                        LastFocusedTimestamp = DateTime.UtcNow
                    };
                }
            }
            catch { }
        }

        string? titleProj = ParseUnrealWindowTitle(windowTitle);
        if (!string.IsNullOrWhiteSpace(titleProj))
        {
            return new OpenUnityProjectInfo
            {
                ProcessId = pid,
                EngineName = "Unreal",
                FolderPath = $"unreal://{titleProj}",
                ProjectName = titleProj,
                UnityVersion = ExtractUnrealVersionFromCmd(commandLine),
                UsesDynamicTitle = true,
                LastFocusedTimestamp = DateTime.UtcNow
            };
        }

        return null;
    }

    private static OpenUnityProjectInfo? InspectGodotProcess(int pid, string procName, string? commandLine, string windowTitle)
    {
        if (!string.IsNullOrWhiteSpace(commandLine) &&
            (commandLine.Contains("--project-manager", StringComparison.OrdinalIgnoreCase) ||
             Regex.IsMatch(commandLine, @"(?:^|\s)-p(?:\s|$)")) &&
            !commandLine.Contains("--path", StringComparison.OrdinalIgnoreCase) &&
            !commandLine.Contains("project.godot", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string? rawFolder = ExtractGodotProjectPath(commandLine);
        if (!string.IsNullOrWhiteSpace(rawFolder))
        {
            try
            {
                string fullPath = Path.GetFullPath(rawFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (Directory.Exists(fullPath))
                {
                    var (projName, projVersion) = ParseGodotProjectMetadata(fullPath, procName, commandLine);
                    return new OpenUnityProjectInfo
                    {
                        ProcessId = pid,
                        EngineName = "Godot",
                        FolderPath = fullPath,
                        ProjectName = projName,
                        UnityVersion = projVersion,
                        LastFocusedTimestamp = DateTime.UtcNow
                    };
                }
            }
            catch { }
        }

        string? titleProj = ParseGodotWindowTitle(windowTitle);
        if (!string.IsNullOrWhiteSpace(titleProj))
        {
            return new OpenUnityProjectInfo
            {
                ProcessId = pid,
                EngineName = "Godot",
                FolderPath = $"godot://{titleProj}",
                ProjectName = titleProj,
                UnityVersion = ExtractGodotExeVersion(procName, commandLine),
                UsesDynamicTitle = true,
                LastFocusedTimestamp = DateTime.UtcNow
            };
        }

        return null;
    }

    private static OpenUnityProjectInfo? InspectGameMakerProcess(int pid, string? commandLine, string windowTitle)
    {
        string? yypPath = ExtractMatchGroup(GameMakerFileRegex, commandLine);
        if (!string.IsNullOrWhiteSpace(yypPath))
        {
            try
            {
                string fullFile = Path.GetFullPath(yypPath);
                if (File.Exists(fullFile))
                {
                    string folderPath = Path.GetDirectoryName(fullFile)!
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string projectName = Path.GetFileNameWithoutExtension(fullFile);

                    return new OpenUnityProjectInfo
                    {
                        ProcessId = pid,
                        EngineName = "GameMaker",
                        FolderPath = folderPath,
                        ProjectName = projectName,
                        UnityVersion = ParseGameMakerVersion(fullFile),
                        LastFocusedTimestamp = DateTime.UtcNow
                    };
                }
            }
            catch { }
        }

        string? titleProj = ParseGameMakerWindowTitle(windowTitle);
        if (!string.IsNullOrWhiteSpace(titleProj))
        {
            string? diskFolder = FindGameMakerProjectFolder(titleProj);
            string folderPath = diskFolder ?? $"gamemaker://{titleProj}";
            string? version = diskFolder != null
                ? ParseGameMakerVersion(Path.Combine(diskFolder, $"{titleProj}.yyp"))
                : null;

            return new OpenUnityProjectInfo
            {
                ProcessId = pid,
                EngineName = "GameMaker",
                FolderPath = folderPath,
                ProjectName = titleProj,
                UnityVersion = version,
                UsesDynamicTitle = true,
                LastFocusedTimestamp = DateTime.UtcNow
            };
        }

        return null;
    }

    public static string? ExtractUnityProjectPath(string? commandLine) =>
        ExtractMatchGroup(UnityProjectPathRegex, commandLine);

    public static string? ExtractUnrealProjectFile(string? commandLine) =>
        ExtractMatchGroup(UprojectFileRegex, commandLine);

    public static string? ExtractGodotProjectPath(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return null;

        string? pathArg = ExtractMatchGroup(GodotPathArgRegex, commandLine);
        if (!string.IsNullOrWhiteSpace(pathArg))
        {
            return pathArg;
        }

        string? godotFile = ExtractMatchGroup(GodotProjectFileRegex, commandLine);
        if (!string.IsNullOrWhiteSpace(godotFile))
        {
            return Path.GetDirectoryName(godotFile);
        }

        return null;
    }

    public static string? ExtractGameMakerProjectFile(string? commandLine) =>
        ExtractMatchGroup(GameMakerFileRegex, commandLine);

    public static string? ParseGameMakerWindowTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        string trimmed = title.Trim();

        if (!trimmed.Contains("GameMaker", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string cleaned = Regex.Replace(trimmed, @"\s*[-—–]\s*GameMaker.*$", "", RegexOptions.IgnoreCase).Trim();
        cleaned = cleaned.TrimEnd('*').Trim();

        if (string.IsNullOrWhiteSpace(cleaned) ||
            cleaned.Equals("GameMaker", StringComparison.OrdinalIgnoreCase) ||
            cleaned.Equals("Start Page", StringComparison.OrdinalIgnoreCase) ||
            cleaned.Equals("Splash", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return cleaned;
    }

    public static string? ParseUnrealWindowTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        string trimmed = title.Trim();
        if (trimmed.Contains("Project Browser", StringComparison.OrdinalIgnoreCase)) return null;

        var m = Regex.Match(trimmed, @"^(.+?)\s*[-—–]\s*Unreal Editor", RegexOptions.IgnoreCase);
        if (!m.Success) return null;

        string name = m.Groups[1].Value.TrimEnd('*').Trim();
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    public static string? ParseGodotWindowTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        string trimmed = title.Trim();
        if (!trimmed.Contains("Godot Engine", StringComparison.OrdinalIgnoreCase)) return null;
        if (trimmed.Contains("Project Manager", StringComparison.OrdinalIgnoreCase)) return null;

        string withoutSuffix = Regex.Replace(trimmed, @"\s*[-—–]\s*Godot Engine.*$", "", RegexOptions.IgnoreCase).Trim();
        var parts = withoutSuffix.Split(" - ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;

        string name = parts[^1].TrimEnd('*').Trim();
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private static string? ExtractMatchGroup(Regex regex, string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var match = regex.Match(input);
        if (!match.Success) return null;

        for (int i = 1; i < match.Groups.Count; i++)
        {
            if (match.Groups[i].Success && !string.IsNullOrWhiteSpace(match.Groups[i].Value))
            {
                return match.Groups[i].Value.Trim();
            }
        }
        return null;
    }

    private static string? GetProcessCommandLine(int pid)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                $"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {pid}");
            using var collection = searcher.Get();
            foreach (var obj in collection)
            {
                return obj["CommandLine"]?.ToString();
            }
        }
        catch { }
        return null;
    }

    private static string? ParseUnityVersion(string projectPath)
    {
        try
        {
            string versionFile = Path.Combine(projectPath, "ProjectSettings", "ProjectVersion.txt");
            if (File.Exists(versionFile))
            {
                string text = File.ReadAllText(versionFile);
                var match = UnityEditorVersionRegex.Match(text);
                if (match.Success)
                {
                    return match.Groups[1].Value.Trim();
                }
            }
        }
        catch { }
        return null;
    }

    private static string? ParseUnityProjectGuid(string projectPath)
    {
        try
        {
            string settingsFile = Path.Combine(projectPath, "ProjectSettings", "ProjectSettings.asset");
            if (File.Exists(settingsFile))
            {
                foreach (var line in File.ReadLines(settingsFile).Take(300))
                {
                    var match = UnityProductGuidRegex.Match(line);
                    if (match.Success)
                    {
                        return match.Groups[1].Value.Trim();
                    }
                }
            }
        }
        catch { }
        return null;
    }

    private static string? ParseUnrealVersion(string uprojectPath, string? commandLine)
    {
        try
        {
            string text = File.ReadAllText(uprojectPath);
            var match = UnrealAssociationRegex.Match(text);
            if (match.Success)
            {
                string assoc = match.Groups[1].Value.Trim();
                if (!assoc.StartsWith("{"))
                {
                    return assoc;
                }
            }
        }
        catch { }

        return ExtractUnrealVersionFromCmd(commandLine);
    }

    private static string? ExtractUnrealVersionFromCmd(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return null;
        var m = UnrealExeVersionRegex.Match(commandLine);
        if (m.Success) return m.Groups[1].Value;
        if (commandLine.Contains("UE4Editor", StringComparison.OrdinalIgnoreCase)) return "4.x";
        return null;
    }

    private static (string ProjectName, string? Version) ParseGodotProjectMetadata(string folderPath, string procName, string? commandLine)
    {
        string projName = Path.GetFileName(folderPath);
        if (string.IsNullOrWhiteSpace(projName)) projName = folderPath;

        string? version = ExtractGodotExeVersion(procName, commandLine);
        try
        {
            string godotFile = Path.Combine(folderPath, "project.godot");
            if (File.Exists(godotFile))
            {
                string text = File.ReadAllText(godotFile);
                var nameMatch = GodotNameRegex.Match(text);
                if (nameMatch.Success && !string.IsNullOrWhiteSpace(nameMatch.Groups[1].Value))
                {
                    projName = nameMatch.Groups[1].Value.Trim();
                }

                if (string.IsNullOrEmpty(version))
                {
                    var featMatch = GodotFeaturesRegex.Match(text);
                    if (featMatch.Success)
                    {
                        var verMatch = Regex.Match(featMatch.Groups[1].Value, @"""(\d+\.\d+(?:\.\d+)?)""");
                        if (verMatch.Success)
                        {
                            version = verMatch.Groups[1].Value;
                        }
                    }
                }
            }
        }
        catch { }

        return (projName, version);
    }

    private static string? ExtractGodotExeVersion(string procName, string? commandLine)
    {
        var m1 = GodotExeVersionRegex.Match(procName ?? string.Empty);
        if (m1.Success) return m1.Groups[1].Value;

        var m2 = GodotExeVersionRegex.Match(commandLine ?? string.Empty);
        if (m2.Success) return m2.Groups[1].Value;

        return null;
    }

    private static string? ParseGameMakerVersion(string yypPath)
    {
        try
        {
            if (File.Exists(yypPath))
            {
                string text = File.ReadAllText(yypPath);
                var match = GameMakerIdeVersionRegex.Match(text);
                if (match.Success)
                {
                    return match.Groups[1].Value.Trim();
                }
            }
        }
        catch { }
        return null;
    }

    private static string? FindGameMakerProjectFolder(string projectName)
    {
        try
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var candidates = new[]
            {
                Path.Combine(userProfile, "GameMakerStudio2", projectName),
                Path.Combine(docs, "GameMakerStudio2", projectName),
                Path.Combine(docs, "GameMaker", projectName)
            };

            foreach (var dir in candidates)
            {
                if (Directory.Exists(dir) && File.Exists(Path.Combine(dir, $"{projectName}.yyp")))
                {
                    return dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }
            }
        }
        catch { }
        return null;
    }
}

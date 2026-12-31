using System.Text.RegularExpressions;
using UnityTimeTracker.Common;

namespace UnityTimeTracker.Services;

public static class CreativeTitleParser
{
    private static readonly Dictionary<string, (string AppName, string Discipline)> KnownCreativeApps =
        new(StringComparer.OrdinalIgnoreCase)
        {
            { "blender.exe", ("Blender", "3D Art") },
            { "maya.exe", ("Maya", "3D Art") },
            { "Substance Painter.exe", ("Substance Painter", "3D Art") },
            { "Adobe Substance 3D Painter.exe", ("Substance Painter", "3D Art") },
            { "ZBrush.exe", ("ZBrush", "3D Art") },

            { "Aseprite.exe", ("Aseprite", "2D / Pixel Art") },
            { "Photoshop.exe", ("Photoshop", "2D / Pixel Art") },
            { "krita.exe", ("Krita", "2D / Pixel Art") },
            { "GIMP.exe", ("GIMP", "2D / Pixel Art") },

            { "FMOD Studio.exe", ("FMOD Studio", "Audio") },
            { "reaper.exe", ("REAPER", "Audio") },
            { "FL64.exe", ("FL Studio", "Audio") },
            { "Ableton Live.exe", ("Ableton Live", "Audio") },
            { "Audacity.exe", ("Audacity", "Audio") },

            { "Code.exe", ("VS Code", "Code / IDE") },
            { "devenv.exe", ("Visual Studio", "Code / IDE") },
            { "rider64.exe", ("Rider", "Code / IDE") },
            { "sublime_text.exe", ("Sublime Text", "Code / IDE") },
            { "notepad++.exe", ("Notepad++", "Code / IDE") }
        };

    private static readonly Regex PhotoshopZoomSuffixRegex = new(@"\s*@\s*\d+(?:\.\d+)?%\s*\([^)]*\)\s*\*?$", RegexOptions.Compiled);
    private static readonly Regex ReaperSuffixRegex = new(@"\s*-\s*REAPER\s+v[\d\.]+.*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ModifiedBracketRegex = new(@"\s*\[(?:modified|\*)\]\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> ProjectOnlyProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal.exe",
        "powershell.exe",
        "pwsh.exe",
        "cmd.exe"
    };

    public static bool IsCreativeCategory(ActivityCategory category)
    {
        return category == ActivityCategory.Art3D ||
               category == ActivityCategory.Audio ||
               category == ActivityCategory.CodeIDE;
    }

    public static bool IsStandaloneEligible(ActivityCategory category, string processName)
    {
        if (!IsCreativeCategory(category)) return false;
        if (!string.IsNullOrWhiteSpace(processName) && ProjectOnlyProcesses.Contains(processName.Trim()))
        {
            return false;
        }
        return true;
    }

    public static string GetStandaloneAppName(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return "Creative App";
        if (KnownCreativeApps.TryGetValue(processName.Trim(), out var info))
        {
            return info.AppName;
        }

        string stripped = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;
        return string.IsNullOrWhiteSpace(stripped) ? "Creative App" : stripped;
    }

    public static (string Discipline, string ColorHex) GetDisciplineInfo(string appNameOrExe, ActivityCategory? fallbackCategory = null)
    {
        string discipline = "3D Art";

        if (KnownCreativeApps.TryGetValue(appNameOrExe, out var byExe))
        {
            discipline = byExe.Discipline;
        }
        else
        {
            var byName = KnownCreativeApps.Values.FirstOrDefault(v =>
                v.AppName.Equals(appNameOrExe, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(byName.Discipline))
            {
                discipline = byName.Discipline;
            }
            else if (fallbackCategory == ActivityCategory.Audio)
            {
                discipline = "Audio";
            }
            else if (fallbackCategory == ActivityCategory.CodeIDE)
            {
                discipline = "Code / IDE";
            }
            else if (fallbackCategory == ActivityCategory.Art3D)
            {
                discipline = "3D Art";
            }
        }

        string color = discipline switch
        {
            "3D Art" => "#8b5cf6",
            "2D / Pixel Art" => "#06b6d4",
            "Audio" => "#ec4899",
            "Code / IDE" => "#10b981",
            _ => "#8b5cf6"
        };

        return (discipline, color);
    }

    public static string ParseDetailLabel(string processName, string windowTitle)
    {
        string appName = GetStandaloneAppName(processName);
        if (string.IsNullOrWhiteSpace(windowTitle))
        {
            return "Untitled";
        }

        string title = windowTitle.Trim();

        if (processName.Equals("blender.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "Blender");
            if (title.StartsWith("Blender", StringComparison.OrdinalIgnoreCase) && title.Contains('[') && title.EndsWith(']'))
            {
                int start = title.IndexOf('[') + 1;
                int end = title.LastIndexOf(']');
                if (end > start)
                {
                    title = title[start..end];
                }
            }
        }
        else if (processName.Equals("Aseprite.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "Aseprite");
        }
        else if (processName.Equals("Photoshop.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "Adobe Photoshop");
            title = StripTrailingAppMarker(title, "Photoshop");
            title = PhotoshopZoomSuffixRegex.Replace(title, "").Trim();
        }
        else if (processName.Equals("krita.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "Krita");
        }
        else if (processName.Equals("maya.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "Autodesk Maya");
            int colonIdx = title.IndexOf(": ", StringComparison.Ordinal);
            if (colonIdx > 0 && title[..colonIdx].Contains("Maya", StringComparison.OrdinalIgnoreCase))
            {
                title = title[(colonIdx + 2)..].Trim();
            }
        }
        else if (processName.Contains("Substance", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "Adobe Substance 3D Painter");
            title = StripTrailingAppMarker(title, "Substance 3D Painter");
            title = StripTrailingAppMarker(title, "Substance Painter");
            title = StripLeadingAppMarker(title, "Adobe Substance 3D Painter");
            title = StripLeadingAppMarker(title, "Substance 3D Painter");
            title = StripLeadingAppMarker(title, "Substance Painter");
        }
        else if (processName.Equals("ZBrush.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripLeadingAppMarker(title, "ZBrush");
            title = StripTrailingAppMarker(title, "ZBrush");
        }
        else if (processName.Equals("FMOD Studio.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "FMOD Studio");
            title = StripLeadingAppMarker(title, "FMOD Studio");
        }
        else if (processName.Equals("reaper.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = ReaperSuffixRegex.Replace(title, "").Trim();
            title = StripTrailingAppMarker(title, "REAPER");
        }
        else if (processName.Equals("FL64.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "FL Studio");
        }
        else if (processName.Equals("Ableton Live.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "Ableton Live");
        }
        else if (processName.Equals("Audacity.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "Audacity");
        }
        else if (processName.Equals("GIMP.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "GIMP");
        }
        else if (processName.Equals("Code.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "Visual Studio Code");
            title = title.TrimStart('●', ' ').Trim();
        }
        else if (processName.Equals("devenv.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = Regex.Replace(title, @"\s*\((?:Administrator|Running|Debugging)\)\s*$", "", RegexOptions.IgnoreCase).Trim();
            title = StripTrailingAppMarker(title, "Microsoft Visual Studio");
        }
        else if (processName.Equals("rider64.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "JetBrains Rider");
        }
        else if (processName.Equals("sublime_text.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "Sublime Text");
        }
        else if (processName.Equals("notepad++.exe", StringComparison.OrdinalIgnoreCase))
        {
            title = StripTrailingAppMarker(title, "Notepad++").TrimStart('*', ' ').Trim();
        }
        else
        {
            title = StripTrailingAppMarker(title, appName);
        }

        title = ModifiedBracketRegex.Replace(title, "").Trim();
        title = title.TrimEnd('*', ' ').Trim();

        if ((title.Contains(":\\") || title.Contains(":/")) && !title.EndsWith('\\') && !title.EndsWith('/'))
        {
            try
            {
                string fileName = Path.GetFileName(title.Replace('/', Path.DirectorySeparatorChar));
                if (!string.IsNullOrWhiteSpace(fileName))
                {
                    title = fileName;
                }
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(title) ||
            title.Equals(appName, StringComparison.OrdinalIgnoreCase) ||
            Regex.IsMatch(title, $@"^{Regex.Escape(appName)}(?:\s+v?\d+(?:\.\d+)*.*)?$", RegexOptions.IgnoreCase))
        {
            return "Untitled";
        }

        return title;
    }

    private static string StripTrailingAppMarker(string title, string appMarker)
    {
        string[] separators = { " - ", " — ", " – " };
        foreach (var sep in separators)
        {
            int idx = title.LastIndexOf(sep, StringComparison.Ordinal);
            if (idx > 0)
            {
                string tail = title[(idx + sep.Length)..].Trim();
                if (tail.StartsWith(appMarker, StringComparison.OrdinalIgnoreCase))
                {
                    return title[..idx].Trim();
                }
            }
        }
        return title;
    }

    private static string StripLeadingAppMarker(string title, string appMarker)
    {
        string[] separators = { " - ", " — ", " – " };
        foreach (var sep in separators)
        {
            int idx = title.IndexOf(sep, StringComparison.Ordinal);
            if (idx > 0)
            {
                string head = title[..idx].Trim();
                if (head.StartsWith(appMarker, StringComparison.OrdinalIgnoreCase))
                {
                    return title[(idx + sep.Length)..].Trim();
                }
            }
        }
        return title;
    }
}

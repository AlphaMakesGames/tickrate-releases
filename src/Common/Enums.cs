namespace UnityTimeTracker.Common;

public enum ActivityCategory
{
    GameEditor,
    CodeIDE,
    Art3D,
    Audio,
    ResearchDocs,
    Ignored
}

public static class ActivityCategoryExtensions
{
    public static string GetDisplayName(this ActivityCategory category) => category switch
    {
        ActivityCategory.GameEditor => "Game Editor",
        ActivityCategory.CodeIDE => "Code / IDE",
        ActivityCategory.Art3D => "Art / 3D",
        ActivityCategory.Audio => "Audio",
        ActivityCategory.ResearchDocs => "Research / Docs",
        ActivityCategory.Ignored => "Ignored",
        _ => category.ToString()
    };

    public static string GetColorHex(this ActivityCategory category) => category switch
    {
        ActivityCategory.GameEditor => "#3b82f6",
        ActivityCategory.CodeIDE => "#10b981",
        ActivityCategory.Art3D => "#8b5cf6",
        ActivityCategory.Audio => "#ec4899",
        ActivityCategory.ResearchDocs => "#f59e0b",
        ActivityCategory.Ignored => "#64748b",
        _ => "#94a3b8"
    };

    public static bool IsCountable(this ActivityCategory category) => category != ActivityCategory.Ignored;

    public static ActivityCategory ParseCategory(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return ActivityCategory.Ignored;

        if (value.Equals("UnityEditor", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("GameEditor", StringComparison.OrdinalIgnoreCase))
        {
            return ActivityCategory.GameEditor;
        }

        if (Enum.TryParse<ActivityCategory>(value, true, out var result))
        {
            return result;
        }
        return ActivityCategory.Ignored;
    }
}

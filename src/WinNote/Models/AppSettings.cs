namespace WinNote.Models;

public sealed class FolderInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#4C8DFF";
}

public sealed class AppSettings
{
    public string Theme { get; set; } = "light";
    public string ThemeId { get; set; } = "flat";
    public string Accent { get; set; } = "blue";
    public string RadiusStyle { get; set; } = "squircle";
    public bool Animations { get; set; } = true;
    public int TopSafeInset { get; set; }
    public string OcrLanguage { get; set; } = "zh-Hans";
    public List<FolderInfo> Folders { get; set; } = new();
    public Dictionary<string, string> Shortcuts { get; set; } = CreateDefaultShortcuts();
    public string TranslationProvider { get; set; } = "mymemory";
    public string TranslationSource { get; set; } = "auto";
    public string TranslationTarget { get; set; } = "zh-CN";
    public string? TranslationApiKey { get; set; }
    public string? TranslationRegion { get; set; }
    public string? LockSalt { get; set; }
    public string? LockHash { get; set; }

    public static Dictionary<string, string> CreateDefaultShortcuts() => new()
    {
        ["newNote"] = "Ctrl+N",
        ["importFile"] = "Ctrl+O",
        ["search"] = "Ctrl+F",
        ["save"] = "Ctrl+S",
        ["openSettings"] = "Ctrl+,",
        ["globalQuickNote"] = "Ctrl+Alt+N",
        ["moveWindow"] = "Ctrl+Alt+M",
    };
}

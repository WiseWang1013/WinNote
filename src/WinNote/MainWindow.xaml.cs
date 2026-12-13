using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using WinNote.Models;
using WinNote.Services;

namespace WinNote;

public partial class MainWindow : Window
{
    private readonly ProfileStore _profiles;
    private readonly NoteStore _store;
    private readonly VoiceService _voice = new();
    private readonly AudioRecorder _recorder = new();
    private readonly TranslationService _translation = new();
    private readonly SyncService _sync = new();
    private ImportService _importer;
    private HwndSource? _hwndSource;
    private IntPtr _hotKeyHandle;
    private bool _quickHotKeyRegistered;
    private bool _moveHotKeyRegistered;
    private const int QuickNoteHotKeyId = 0x574E;
    private const int MoveWindowHotKeyId = 0x574F;
    private bool _allowClose;
    private string _theme = "light";
    private CoreWebView2Environment? _webEnvironment;
    private string _webDir = "";
    private readonly Dictionary<string, DetachedNoteWindow> _detachedWindows = new(StringComparer.OrdinalIgnoreCase);

    public string CurrentTheme => _theme;
    public string CurrentStyle => _store.Settings.ThemeId;
    public string StoreImagesDir => _store.ImagesDir;
    public string StoreFilesDir => _store.FilesDir;
    public string StoreAppearanceDir => _store.AppearanceDir;
    public string ModelsDir { get; private set; } = "";

    public MainWindow()
    {
        InitializeComponent();

        _profiles = new ProfileStore();
        _store = new NoteStore(_profiles.Active.Path);
        _store.Load();
        DataMigration.Ensure(_store.DataDir);
        _theme = _store.Theme;
        _importer = new ImportService(_store.ImagesDir);
        ModelsDir = ResolveModelsDir();
        ApplyTheme(_theme);

        _voice.FinalText += OnVoiceFinalText;
        _voice.Hypothesis += OnVoiceHypothesis;
        _voice.ListeningChanged += OnVoiceListeningChanged;
        _voice.Failed += OnVoiceFailed;

        Loaded += MainWindow_Loaded;
        StateChanged += MainWindow_StateChanged;
        Closing += MainWindow_Closing;
        Closed += (_, _) =>
        {
            _voice.Dispose();
            _recorder.Dispose();
            UnregisterQuickNoteHotKey();
        };
        SourceInitialized += MainWindow_SourceInitialized;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await InitWebAsync();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(
                "电脑上没有检测到 WebView2 运行时。\n请安装 Microsoft Edge WebView2 Runtime 后再打开备忘录。",
                "备忘录", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show("界面初始化失败：" + ex.Message, "备忘录", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task InitWebAsync()
    {
        var webDir = WebAssets.Extract();
        var userDataDir = Path.Combine(_store.DataDir, "WebView2");
        Directory.CreateDirectory(userDataDir);
        Directory.CreateDirectory(_store.ImagesDir);
        Directory.CreateDirectory(_store.FilesDir);

        var environment = await CoreWebView2Environment.CreateAsync(null, userDataDir);
        _webEnvironment = environment;
        _webDir = webDir;
        await Web.EnsureCoreWebView2Async(environment);

        var core = Web.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping("app.local", webDir, CoreWebView2HostResourceAccessKind.Allow);
        core.SetVirtualHostNameToFolderMapping("media.local", _store.ImagesDir, CoreWebView2HostResourceAccessKind.Allow);
        core.SetVirtualHostNameToFolderMapping("files.local", _store.FilesDir, CoreWebView2HostResourceAccessKind.Allow);
        core.SetVirtualHostNameToFolderMapping("appearance.local", _store.AppearanceDir, CoreWebView2HostResourceAccessKind.Allow);

        var settings = core.Settings;
        settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("WINNOTE_DEV") == "1";
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;

        core.WebMessageReceived += OnWebMessageReceived;
        core.NavigationCompleted += OnNavigationCompleted;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;

        UpdateWebBackground();
        core.Navigate("https://app.local/index.html");
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Uri)
            || e.Uri.StartsWith("https://app.local/", StringComparison.OrdinalIgnoreCase)
            || e.Uri.StartsWith("https://media.local/", StringComparison.OrdinalIgnoreCase)
            || e.Uri.StartsWith("https://files.local/", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        e.Cancel = true;
        try
        {
            if (e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || e.Uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true });
            }
        }
        catch
        {
            // ignored
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        try
        {
            if (e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true });
            }
        }
        catch
        {
            // ignored
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess)
        {
            return;
        }

        MessageBox.Show("页面加载失败：" + e.WebErrorStatus, "备忘录", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        BridgeMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<BridgeMessage>(e.WebMessageAsJson, JsonDefaults.Options);
        }
        catch
        {
            return;
        }

        if (message?.Cmd is null)
        {
            return;
        }

        var payload = message.Payload;
        try
        {
            switch (message.Cmd)
            {
                case "load":
                    Reply(message, BuildDataPayload());
                    break;

                case "saveNotes":
                {
                    var notes = payload.Deserialize<List<Note>>(JsonDefaults.Options) ?? new List<Note>();
                    _store.SaveAll(notes);
                    Reply(message, new { savedAt = DateTimeOffset.Now.ToString("o") });
                    break;
                }

                case "setTheme":
                {
                    var theme = PayloadString(payload, "theme") == "dark" ? "dark" : "light";
                    ApplyTheme(theme);
                    _store.SaveTheme(theme);
                    Reply(message, new { theme });
                    break;
                }

                case "setOcrLanguage":
                {
                    var language = PayloadString(payload, "language") ?? "zh-Hans";
                    _store.SaveOcrLanguage(language);
                    Reply(message, new { language });
                    break;
                }

                case "saveAppearance":
                {
                    var oldInset = _store.Settings.TopSafeInset;
                    _store.SaveAppearance(
                        PayloadString(payload, "themeId") ?? "flat",
                        PayloadString(payload, "accent") ?? "blue",
                        PayloadString(payload, "radiusStyle") ?? "squircle",
                        PayloadBool(payload, "animations", true),
                        PayloadInt(payload, "topSafeInset", 0));
                    if (oldInset != _store.Settings.TopSafeInset && WindowState == WindowState.Maximized)
                    {
                        WindowState = WindowState.Normal;
                        WindowState = WindowState.Maximized;
                    }
                    Reply(message, BuildAppearancePayload());
                    break;
                }

                case "saveShortcuts":
                {
                    var shortcuts = payload.Deserialize<Dictionary<string, string>>(JsonDefaults.Options)
                                    ?? new Dictionary<string, string>();
                    var oldShortcuts = new Dictionary<string, string>(_store.Settings.Shortcuts);
                    if (!TryRegisterHotKeys(shortcuts, out var error))
                    {
                        TryRegisterHotKeys(oldShortcuts, out _);
                        throw new InvalidOperationException(error);
                    }

                    _store.SaveShortcuts(shortcuts);
                    Reply(message, new { shortcuts = _store.Settings.Shortcuts });
                    break;
                }

                case "setChrome":
                {
                    ApplyChromeColors(
                        ParseColor(PayloadString(payload, "bg"), Color.FromRgb(0xF2, 0xF3, 0xF5)),
                        ParseColor(PayloadString(payload, "fg"), Color.FromRgb(0x1A, 0x1A, 0x1C)),
                        ParseColor(PayloadString(payload, "sub"), Color.FromRgb(0x8E, 0x90, 0x96)),
                        ParseColor(PayloadString(payload, "hover"), Color.FromRgb(0xE4, 0xE6, 0xEA)),
                        ParseColor(PayloadString(payload, "pressed"), Color.FromRgb(0xD9, 0xDB, 0xE0)),
                        ParseColor(PayloadString(payload, "line"), Color.FromRgb(0xE6, 0xE8, 0xEC)));
                    Reply(message, null);
                    break;
                }

                case "listCustomThemes":
                    Reply(message, new { files = ListCustomThemes(), dir = _store.AppearanceDir });
                    break;

                case "importTheme":
                {
                    var dialog = new OpenFileDialog
                    {
                        Title = "导入外观主题（JavaScript 配置文件）",
                        Filter = "WinNote 主题|*.js|所有文件|*.*",
                        CheckFileExists = true,
                        Multiselect = false,
                        InitialDirectory = Directory.Exists(@"D:\app\appearance")
                            ? @"D:\app\appearance"
                            : "",
                    };
                    if (dialog.ShowDialog(this) != true)
                    {
                        Reply(message, null);
                        break;
                    }

                    var fileName = SanitizeThemeFileName(Path.GetFileName(dialog.FileName));
                    var destination = Path.Combine(_store.AppearanceDir, fileName);
                    File.Copy(dialog.FileName, destination, true);
                    Reply(message, new { file = fileName });
                    break;
                }

                case "importThemeLibrary":
                {
                    var source = @"D:\app\appearance";
                    if (!Directory.Exists(source))
                    {
                        throw new InvalidOperationException("没有找到 D:\\app\\appearance 目录。");
                    }

                    var count = 0;
                    foreach (var file in Directory.GetFiles(source, "*.js"))
                    {
                        var name = SanitizeThemeFileName(Path.GetFileName(file));
                        File.Copy(file, Path.Combine(_store.AppearanceDir, name), true);
                        count++;
                    }

                    Reply(message, new { count, files = ListCustomThemes() });
                    break;
                }

                case "deleteTheme":
                {
                    var fileName = Path.GetFileName(PayloadString(payload, "file") ?? "");
                    if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("主题文件名不正确。");
                    }

                    var path = Path.Combine(_store.AppearanceDir, fileName);
                    if (!path.StartsWith(_store.AppearanceDir, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("主题路径不正确。");
                    }
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                    Reply(message, new { files = ListCustomThemes() });
                    break;
                }

                case "openAppearanceFolder":
                    Directory.CreateDirectory(_store.AppearanceDir);
                    Process.Start(new ProcessStartInfo("explorer.exe", _store.AppearanceDir) { UseShellExecute = true });
                    Reply(message, new { path = _store.AppearanceDir });
                    break;

                case "setWindowInset":
                {
                    var inset = Math.Clamp(PayloadInt(payload, "topSafeInset", 0), 0, 80);
                    _store.SaveAppearance(
                        _store.Settings.ThemeId,
                        _store.Settings.Accent,
                        _store.Settings.RadiusStyle,
                        _store.Settings.Animations,
                        inset);
                    if (WindowState == WindowState.Maximized)
                    {
                        WindowState = WindowState.Normal;
                        WindowState = WindowState.Maximized;
                    }
                    Reply(message, BuildAppearancePayload());
                    break;
                }

                case "moveWindow":
                    StartMoveWindow();
                    Reply(message, null);
                    break;

                case "detachNote":
                {
                    var id = PayloadString(payload, "id") ?? "";
                    var screenX = PayloadInt(payload, "screenX", int.MinValue);
                    var screenY = PayloadInt(payload, "screenY", int.MinValue);
                    OpenDetachedNote(id, screenX, screenY);
                    Reply(message, new { id });
                    break;
                }

                case "translateText":
                {
                    var text = PayloadString(payload, "text") ?? "";
                    var from = PayloadString(payload, "from") ?? "en";
                    var to = PayloadString(payload, "to") ?? "zh-CN";
                    var translated = await _translation.TranslateAsync(
                        text,
                        from,
                        to,
                        _store.Settings.TranslationProvider,
                        _store.Settings.TranslationApiKey,
                        _store.Settings.TranslationRegion,
                        ModelsDir);
                    Reply(message, new { text = translated, from, to });
                    break;
                }

                case "switchProfile":
                {
                    CloseAllDetachedWindows();
                    var id = PayloadString(payload, "id") ?? "";
                    var password = PayloadString(payload, "password") ?? "";
                    var profile = _profiles.SetActive(id);
                    _store.SwitchTo(profile.Path);
                    DataMigration.Ensure(profile.Path);
                    if (_store.IsPrivate && _store.IsLocked && !string.IsNullOrEmpty(password))
                    {
                        _store.Unlock(password);
                    }
                    _theme = _store.Theme;
                    _importer = new ImportService(_store.ImagesDir);
                    ApplyTheme(_theme);
                    RemapMediaHosts();
                    Reply(message, BuildDataPayload());
                    break;
                }

                case "unlockProfile":
                {
                    var password = PayloadString(payload, "password") ?? "";
                    _store.Unlock(password);
                    _theme = _store.Theme;
                    _importer = new ImportService(_store.ImagesDir);
                    ApplyTheme(_theme);
                    RemapMediaHosts();
                    Reply(message, BuildDataPayload());
                    break;
                }

                case "lockProfile":
                {
                    _store.Lock();
                    Reply(message, BuildDataPayload());
                    break;
                }

                case "listProfileNotes":
                {
                    var id = PayloadString(payload, "id") ?? "";
                    var profile = _profiles.Profiles.FirstOrDefault(item => item.Id == id)
                                  ?? throw new InvalidOperationException("找不到这个数据文件夹。");
                    var source = new NoteStore(profile.Path);
                    source.Load();
                    var reply = BuildTransferNotesReply(source, payload, profile.Id, profile.Name, profile.Path, profile.Private);
                    Reply(message, reply);
                    break;
                }

                case "chooseTransferFolder":
                {
                    var dialog = new OpenFolderDialog
                    {
                        Title = "选择要导入笔记的数据文件夹",
                        Multiselect = false,
                    };
                    if (dialog.ShowDialog(this) != true)
                    {
                        Reply(message, null);
                        break;
                    }

                    var path = dialog.FolderName;
                    if (!File.Exists(Path.Combine(path, "notes.json")))
                    {
                        throw new InvalidOperationException("这个文件夹里没有 notes.json，不是 WinNote 数据文件夹。");
                    }
                    var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    Reply(message, new { path, name = string.IsNullOrWhiteSpace(name) ? path : name });
                    break;
                }

                case "listTransferFolder":
                {
                    var path = PayloadString(payload, "path") ?? "";
                    if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                    {
                        throw new InvalidOperationException("找不到这个数据文件夹。");
                    }
                    if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(_store.DataDir), StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("来源不能是当前数据文件夹。");
                    }
                    if (!File.Exists(Path.Combine(path, "notes.json")))
                    {
                        throw new InvalidOperationException("这个文件夹里没有 notes.json，不是 WinNote 数据文件夹。");
                    }

                    var source = new NoteStore(path);
                    source.Load();
                    var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    var reply = BuildTransferNotesReply(source, payload, "external", name, path, source.IsPrivate);
                    Reply(message, reply);
                    break;
                }

                case "importProfileNotes":
                {
                    var sourceId = PayloadString(payload, "sourceId") ?? "";
                    var profile = _profiles.Profiles.FirstOrDefault(item => item.Id == sourceId)
                                  ?? throw new InvalidOperationException("找不到来源数据文件夹。");
                    if (profile.Id == _profiles.ActiveId)
                    {
                        throw new InvalidOperationException("来源不能是当前数据文件夹。");
                    }
                    var source = new NoteStore(profile.Path);
                    var added = ImportProfileNotes(source, payload);
                    Reply(message, new
                    {
                        added,
                        data = BuildDataPayload(),
                    });
                    break;
                }

                case "importTransferFolder":
                {
                    var path = PayloadString(payload, "sourcePath") ?? "";
                    if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)
                        || string.Equals(Path.GetFullPath(path), Path.GetFullPath(_store.DataDir), StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("来源不能是当前数据文件夹。");
                    }
                    var source = new NoteStore(path);
                    var added = ImportProfileNotes(source, payload);
                    Reply(message, new
                    {
                        added,
                        data = BuildDataPayload(),
                    });
                    break;
                }

                case "createProfile":
                {
                    CloseAllDetachedWindows();
                    var name = PayloadString(payload, "name") ?? "新数据文件夹";
                    var profile = _profiles.Add(name);
                    _store.SwitchTo(profile.Path);
                    DataMigration.Ensure(profile.Path);
                    _theme = _store.Theme;
                    _importer = new ImportService(_store.ImagesDir);
                    ApplyTheme(_theme);
                    RemapMediaHosts();
                    Reply(message, BuildDataPayload());
                    break;
                }

                case "createPrivateProfile":
                {
                    CloseAllDetachedWindows();
                    var name = PayloadString(payload, "name") ?? "私密数据文件夹";
                    var password = PayloadString(payload, "password") ?? "";
                    if (password.Length < 4)
                    {
                        throw new InvalidOperationException("私密文件夹密码至少 4 位。");
                    }
                    var profile = _profiles.Add(name, null, true);
                    _store.SwitchTo(profile.Path);
                    DataMigration.Ensure(profile.Path);
                    _store.EnablePrivate(password);
                    _theme = _store.Theme;
                    _importer = new ImportService(_store.ImagesDir);
                    ApplyTheme(_theme);
                    RemapMediaHosts();
                    Reply(message, BuildDataPayload());
                    break;
                }

                case "chooseDataFolder":
                {
                    CloseAllDetachedWindows();
                    var dialog = new OpenFolderDialog
                    {
                        Title = "选择数据文件夹（原有内容不会被移动或删除）",
                        Multiselect = false,
                    };
                    if (dialog.ShowDialog(this) != true)
                    {
                        Reply(message, null);
                        break;
                    }

                    var selected = dialog.FolderName;
                    var name = Path.GetFileName(selected.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        name = "数据文件夹";
                    }

                    var profile = _profiles.Add(name, selected);
                    _store.SwitchTo(profile.Path);
                    DataMigration.Ensure(profile.Path);
                    _theme = _store.Theme;
                    _importer = new ImportService(_store.ImagesDir);
                    ApplyTheme(_theme);
                    RemapMediaHosts();
                    Reply(message, BuildDataPayload());
                    break;
                }

                case "renameProfile":
                {
                    var id = PayloadString(payload, "id") ?? "";
                    var name = PayloadString(payload, "name") ?? "";
                    var profile = _profiles.Rename(id, name);
                    Reply(message, new
                    {
                        profile = new
                        {
                            id = _profiles.ActiveId,
                            name = _profiles.Active.Name,
                            path = _profiles.Active.Path,
                            profiles = _profiles.Profiles,
                        },
                    });
                    break;
                }

                case "saveFolders":
                {
                    var folders = payload.Deserialize<List<FolderInfo>>(JsonDefaults.Options)
                                  ?? new List<FolderInfo>();
                    _store.SaveFolders(folders);
                    Reply(message, new { folders = _store.Settings.Folders });
                    break;
                }

                case "pickFile":
                {
                    var dialog = new OpenFileDialog
                    {
                        Title = "插入文件",
                        Filter =
                            "音频|*.mp3;*.wav;*.m4a;*.aac;*.ogg;*.flac;*.wma" +
                            "|视频|*.mp4;*.webm;*.mov;*.mkv;*.avi;*.wmv" +
                            "|图片|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp" +
                            "|所有文件|*.*",
                        CheckFileExists = true,
                        Multiselect = false,
                    };

                    if (dialog.ShowDialog(this) != true)
                    {
                        Reply(message, null);
                        break;
                    }

                    var sourceName = Path.GetFileName(dialog.FileName);
                    var extension = Path.GetExtension(dialog.FileName);
                    var kind = GetFileKind(extension);
                    if (kind == "image")
                    {
                        Reply(message, ImportImage(dialog.FileName));
                    }
                    else
                    {
                        var fileName = $"{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}{extension}";
                        var destination = Path.Combine(_store.FilesDir, fileName);
                        File.Copy(dialog.FileName, destination, false);
                        Reply(message, new
                        {
                            file = fileName,
                            url = "https://files.local/" + fileName,
                            name = sourceName,
                            size = new FileInfo(destination).Length,
                            kind,
                        });
                    }

                    break;
                }

                case "startRecording":
                {
                    _recorder.Start();
                    Reply(message, new { recording = true });
                    break;
                }

                case "stopRecording":
                {
                    var fileName = $"rec_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}.wav";
                    var path = Path.Combine(_store.FilesDir, fileName);
                    _recorder.Stop(path);
                    Reply(message, new
                    {
                        file = fileName,
                        url = "https://files.local/" + fileName,
                        name = "录音 " + DateTime.Now.ToString("MM-dd HH:mm"),
                        size = new FileInfo(path).Length,
                        kind = "audio",
                    });
                    break;
                }

                case "openFile":
                {
                    var fileName = Path.GetFileName(PayloadString(payload, "file") ?? "");
                    if (string.IsNullOrEmpty(fileName))
                    {
                        throw new InvalidOperationException("没有指定文件。");
                    }

                    var path = Path.Combine(_store.FilesDir, fileName);
                    if (!File.Exists(path))
                    {
                        throw new InvalidOperationException("文件不存在。");
                    }

                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    Reply(message, new { path });
                    break;
                }

                case "setPasscode":
                {
                    var oldPasscode = PayloadString(payload, "oldPasscode") ?? "";
                    var newPasscode = PayloadString(payload, "newPasscode") ?? "";
                    if (newPasscode.Length < 4)
                    {
                        throw new InvalidOperationException("备忘录密码至少需要 4 位。");
                    }

                    if (_store.HasPasscode)
                    {
                        if (!NoteCrypto.Verify(oldPasscode, _store.Settings.LockSalt, _store.Settings.LockHash))
                        {
                            throw new InvalidOperationException("原密码不正确。");
                        }

                        if (_store.Notes.Any(n => n.Locked))
                        {
                            throw new InvalidOperationException("请先解锁所有已锁定的备忘录，再修改密码。");
                        }
                    }

                    var (salt, hash) = NoteCrypto.CreatePasscode(newPasscode);
                    _store.SaveLock(salt, hash);
                    Reply(message, new { hasPasscode = true });
                    break;
                }

                case "lockNote":
                {
                    var id = PayloadString(payload, "noteId") ?? "";
                    var passcode = PayloadString(payload, "passcode") ?? "";
                    if (_store.Settings.LockSalt is null
                        || !NoteCrypto.Verify(passcode, _store.Settings.LockSalt, _store.Settings.LockHash))
                    {
                        throw new InvalidOperationException("密码不正确。");
                    }

                    var note = _store.Notes.FirstOrDefault(n => n.Id == id && !n.Deleted)
                               ?? throw new InvalidOperationException("找不到这条备忘录。");
                    if (note.Locked)
                    {
                        throw new InvalidOperationException("这条备忘录已经锁定了。");
                    }

                    var content = new NoteLockContent
                    {
                        Title = note.Title,
                        Html = note.Html,
                        Text = note.Text,
                        Tags = note.Tags,
                        Images = note.Images,
                        Files = note.Files,
                    };
                    note.LockedPayload = NoteCrypto.Encrypt(content, passcode, _store.Settings.LockSalt);
                    note.Locked = true;
                    note.Title = "";
                    note.Html = "";
                    note.Text = "";
                    note.Tags = Array.Empty<string>();
                    note.Images = Array.Empty<string>();
                    note.Files = Array.Empty<string>();
                    note.UpdatedAt = DateTimeOffset.Now.ToString("o");
                    _store.SaveAll(_store.Notes);
                    Reply(message, note);
                    break;
                }

                case "unlockNote":
                {
                    var id = PayloadString(payload, "noteId") ?? "";
                    var passcode = PayloadString(payload, "passcode") ?? "";
                    if (_store.Settings.LockSalt is null
                        || !NoteCrypto.Verify(passcode, _store.Settings.LockSalt, _store.Settings.LockHash))
                    {
                        throw new InvalidOperationException("密码不正确。");
                    }

                    var note = _store.Notes.FirstOrDefault(n => n.Id == id)
                               ?? throw new InvalidOperationException("找不到这条备忘录。");
                    if (!note.Locked || string.IsNullOrEmpty(note.LockedPayload))
                    {
                        throw new InvalidOperationException("这条备忘录没有被锁定。");
                    }

                    var content = NoteCrypto.Decrypt(note.LockedPayload, passcode, _store.Settings.LockSalt);
                    note.Title = content.Title;
                    note.Html = content.Html;
                    note.Text = content.Text;
                    note.Tags = content.Tags ?? Array.Empty<string>();
                    note.Images = content.Images ?? Array.Empty<string>();
                    note.Files = content.Files ?? Array.Empty<string>();
                    note.Locked = false;
                    note.LockedPayload = null;
                    note.UpdatedAt = DateTimeOffset.Now.ToString("o");
                    _store.SaveAll(_store.Notes);
                    Reply(message, note);
                    break;
                }

                case "pickImage":
                {
                    var dialog = new OpenFileDialog
                    {
                        Title = "选择图片",
                        Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.tif;*.tiff|所有文件|*.*",
                        CheckFileExists = true,
                        Multiselect = false,
                    };

                    if (dialog.ShowDialog(this) != true)
                    {
                        Reply(message, null);
                        break;
                    }

                    Reply(message, ImportImage(dialog.FileName));
                    break;
                }

                case "saveImage":
                {
                    var dataUrl = PayloadString(payload, "dataUrl");
                    if (string.IsNullOrEmpty(dataUrl))
                    {
                        throw new InvalidOperationException("图片数据为空。");
                    }

                    Reply(message, SaveImageData(dataUrl));
                    break;
                }

                case "ocr":
                {
                    var fileName = Path.GetFileName(PayloadString(payload, "file") ?? "");
                    if (string.IsNullOrEmpty(fileName))
                    {
                        throw new InvalidOperationException("没有指定要识别的图片。");
                    }

                    var path = Path.Combine(_store.ImagesDir, fileName);
                    if (!File.Exists(path))
                    {
                        throw new InvalidOperationException("图片文件不存在。");
                    }

                    var text = await OcrService.RecognizeAsync(path, _store.Settings.OcrLanguage);
                    Reply(message, new { text });
                    break;
                }

                case "exportText":
                {
                    var title = PayloadString(payload, "title") ?? "备忘录";
                    var text = PayloadString(payload, "text") ?? "";
                    var path = ChooseExportPath(payload, "导出备忘录", title, "文本文件|*.txt", ".txt");
                    if (path is null)
                    {
                        Reply(message, null);
                        break;
                    }

                    ExportService.ExportText(path, title, text);
                    Reply(message, new { path });
                    break;
                }

                case "importFile":
                {
                    var dialog = new OpenFileDialog
                    {
                        Title = "导入备忘录文件",
                        Filter =
                            "所有支持的备忘录文件|*.txt;*.md;*.markdown;*.html;*.htm;*.mht;*.mhtml;*.eml;*.docx;*.doc;*.pdf;*.rtf;*.hdoc;*.xlsx;*.xlsm;*.xls;*.csv;*.pptx;*.pptm;*.ppt;*.wps;*.et;*.dps;*.one;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.tif;*.tiff" +
                            "|文本 / Markdown|*.txt;*.md;*.markdown" +
                            "|网页 / 邮件|*.html;*.htm;*.mht;*.mhtml;*.eml" +
                            "|Word / WPS 文字|*.docx;*.doc;*.rtf;*.wps" +
                            "|Excel / WPS 表格|*.xlsx;*.xlsm;*.xls;*.csv;*.et" +
                            "|PowerPoint / WPS 演示|*.pptx;*.pptm;*.ppt;*.dps" +
                            "|OneNote|*.one" +
                            "|PDF|*.pdf" +
                            "|图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.tif;*.tiff" +
                            "|所有文件|*.*",
                        CheckFileExists = true,
                        Multiselect = false,
                    };

                    if (dialog.ShowDialog(this) != true)
                    {
                        Reply(message, null);
                        break;
                    }

                    var result = await _importer.ImportFileAsync(dialog.FileName);
                    Reply(message, ToImportDto(result));
                    break;
                }

                case "importPath":
                case "importData":
                {
                    ImportResult result;
                    if (message.Cmd == "importPath")
                    {
                        var path = PayloadString(payload, "path");
                        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                        {
                            throw new InvalidOperationException("找不到要打开的文件。");
                        }

                        result = await _importer.ImportFileAsync(path);
                    }
                    else
                    {
                        var name = PayloadString(payload, "name") ?? "导入的文件";
                        var base64 = PayloadString(payload, "base64") ?? "";
                        var comma = base64.IndexOf(',');
                        if (comma >= 0)
                        {
                            base64 = base64[(comma + 1)..];
                        }

                        result = await _importer.ImportBytesAsync(name, Convert.FromBase64String(base64), null);
                    }

                    Reply(message, ToImportDto(result));
                    break;
                }

                case "startupFile":
                    Reply(message, GetStartupFile());
                    break;

                case "exportMarkdown":
                {
                    var title = PayloadString(payload, "title") ?? "备忘录";
                    var markdown = PayloadString(payload, "markdown") ?? "";
                    var path = ChooseExportPath(payload, "导出为 Markdown", title, "Markdown 文件|*.md", ".md");
                    if (path is null)
                    {
                        Reply(message, null);
                        break;
                    }

                    ExportService.ExportMarkdown(path, markdown, _store.ImagesDir);
                    Reply(message, new { path });
                    break;
                }

                case "exportHtml":
                {
                    var title = PayloadString(payload, "title") ?? "备忘录";
                    var html = PayloadString(payload, "html") ?? "";
                    var path = ChooseExportPath(payload, "导出为网页", title, "网页文件|*.html", ".html");
                    if (path is null)
                    {
                        Reply(message, null);
                        break;
                    }

                    ExportService.ExportHtml(path, title, html, _store.ImagesDir);
                    Reply(message, new { path });
                    break;
                }

                case "exportDocx":
                {
                    var document = payload.Deserialize<ExportDoc>(JsonDefaults.Options)
                                   ?? throw new InvalidOperationException("导出内容为空。");
                    var path = ChooseExportPath(payload, "导出为 Word 文档", document.Title, "Word 文档|*.docx", ".docx");
                    if (path is null)
                    {
                        Reply(message, null);
                        break;
                    }

                    DocxExport.Export(path, document, _store.ImagesDir);
                    Reply(message, new { path });
                    break;
                }

                case "exportPdf":
                {
                    var title = PayloadString(payload, "title") ?? "备忘录";
                    var path = ChooseExportPath(payload, "导出为 PDF", title, "PDF 文件|*.pdf", ".pdf");
                    if (path is null)
                    {
                        Reply(message, null);
                        break;
                    }

                    var printSettings = Web.CoreWebView2.Environment.CreatePrintSettings();
                    printSettings.PageWidth = 8.27;
                    printSettings.PageHeight = 11.69;
                    printSettings.MarginTop = 0.45;
                    printSettings.MarginBottom = 0.45;
                    printSettings.MarginLeft = 0.45;
                    printSettings.MarginRight = 0.45;
                    printSettings.ShouldPrintBackgrounds = true;
                    printSettings.ShouldPrintHeaderAndFooter = false;

                    var success = await Web.CoreWebView2.PrintToPdfAsync(path, printSettings);
                    if (!success)
                    {
                        throw new InvalidOperationException("PDF 生成失败。");
                    }

                    Reply(message, new { path });
                    break;
                }

                case "openDataFolder":
                    Process.Start(new ProcessStartInfo("explorer.exe", _store.DataDir) { UseShellExecute = true });
                    Reply(message, new { path = _store.DataDir });
                    break;

                case "openModelsFolder":
                    Directory.CreateDirectory(ModelsDir);
                    Process.Start(new ProcessStartInfo("explorer.exe", ModelsDir) { UseShellExecute = true });
                    Reply(message, new { path = ModelsDir });
                    break;

                case "syncGetStatus":
                {
                    Reply(message, BuildSyncPayload());
                    break;
                }

                case "syncAddAccount":
                {
                    var providerId = PayloadString(payload, "provider") ?? "";
                    var provider = CloudProviders.Find(providerId);
                    if (provider is null)
                    {
                        ReplyError(message, "不支持的网盘。");
                        break;
                    }
                    // 不能在 WebView2 的消息回调里直接 ShowDialog：会在 WebView2 的消息循环里
                    // 再套一个模态循环，新开的登录窗口初始化会卡十几秒甚至超时。
                    // 延后到这条消息处理完之后再打开。
                    _ = Dispatcher.BeginInvoke(
                        new Action(() => OpenCloudLogin(provider, message)),
                        System.Windows.Threading.DispatcherPriority.Normal);
                    break;
                }

                case "syncRemoveAccount":
                {
                    var accountId = PayloadString(payload, "id") ?? "";
                    _sync.RemoveAccount(accountId);
                    Reply(message, new { accounts = _sync.ListAccounts() });
                    break;
                }

                case "syncAddManualAccount":
                {
                    var rawKind = PayloadString(payload, "kind") ?? "webdav";
                    var kind = rawKind == "folder" || rawKind == "onedrive" ? rawKind : "webdav";
                    var remote = (PayloadString(payload, "remote") ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(remote))
                    {
                        ReplyError(message, kind == "folder" || kind == "onedrive" ? "文件夹路径不能为空。" : "远端地址不能为空。");
                        break;
                    }
                    // OneDrive 只是本机文件夹：用户填 OneDrive 根目录，实际同步到它下面的 WinNote 子目录
                    if (kind == "onedrive")
                    {
                        remote = Path.Combine(remote, "WinNote");
                    }
                    var backend = kind == "webdav" ? "webdav" : "folder";
                    var account = _sync.AddManualAccount(
                        kind,
                        backend,
                        remote,
                        PayloadString(payload, "username") ?? "",
                        PayloadString(payload, "password") ?? "");
                    Reply(message, new { accounts = _sync.ListAccounts(), added = account });
                    break;
                }

                case "pickFolder":
                {
                    var dialog = new Microsoft.Win32.OpenFolderDialog
                    {
                        Title = "选择文件夹",
                        Multiselect = false,
                    };
                    var initial = PayloadString(payload, "initial") ?? "";
                    if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial))
                    {
                        dialog.InitialDirectory = initial;
                    }
                    Reply(message, new { path = dialog.ShowDialog(this) == true ? dialog.FolderName : "" });
                    break;
                }

                case "syncPushAccount":
                {
                    if (_store.IsPrivate && _store.IsLocked)
                    {
                        ReplyError(message, "私密数据文件夹已锁定，先解锁再上传。");
                        break;
                    }
                    var accountId = PayloadString(payload, "id") ?? "";
                    var account = _sync.GetAccount(accountId);
                    if (account is null)
                    {
                        ReplyError(message, "找不到这个网盘账号。");
                        break;
                    }
                    if (account.Kind == "cloud")
                    {
                        if (account.Provider != "lanzou")
                        {
                            ReplyError(message, "这个网盘的上传适配器还没接好，先用蓝奏云、WebDAV 或同步文件夹。");
                            break;
                        }
                        _store.SaveAll(_store.Notes);
                        var secret = _sync.LoadAccountSecret(account.Id);
                        var cookiesJson = "";
                        try
                        {
                            using var secretDoc = JsonDocument.Parse(secret);
                            cookiesJson = secretDoc.RootElement.TryGetProperty("cookies", out var cookiesValue)
                                ? cookiesValue.GetString() ?? ""
                                : "";
                        }
                        catch
                        {
                            // ignored
                        }
                        var cookieHeader = LanzouCloudClient.CookieHeader(cookiesJson);
                        var zipName = "WinNote-" + _profiles.ActiveId + ".zip";
                        var zipPath = Path.Combine(_sync.StagingDir(account.Id), zipName);
                        LanzouCloudClient.BuildDataZip(_store.DataDir, zipPath);
                        var upload = await LanzouCloudClient.UploadAsync(
                            cookieHeader, zipPath, zipName, CancellationToken.None);
                        if (!upload.Ok)
                        {
                            ReplyError(message, upload.Error ?? "蓝奏云上传失败");
                            break;
                        }
                        Reply(message, new
                        {
                            uploaded = upload.Uploaded,
                            deleted = 0,
                            skipped = 0,
                            fileId = upload.FileId,
                        });
                        break;
                    }
                    _store.SaveAll(_store.Notes);
                    var result = await _sync.PushAccountAsync(
                        account, _store.DataDir, _sync.LoadAccountPassword(accountId), CancellationToken.None);
                    if (!result.Ok)
                    {
                        ReplyError(message, result.Error ?? "上传失败");
                        break;
                    }
                    Reply(message, new
                    {
                        uploaded = result.Uploaded,
                        deleted = result.Deleted,
                        skipped = result.Skipped,
                    });
                    break;
                }

                case "syncPullAccount":
                {
                    var accountId = PayloadString(payload, "id") ?? "";
                    var account = _sync.GetAccount(accountId);
                    if (account is null)
                    {
                        ReplyError(message, "找不到这个网盘账号。");
                        break;
                    }
                    if (account.Kind == "cloud")
                    {
                        if (account.Provider != "lanzou")
                        {
                            ReplyError(message, "这个网盘的下载适配器还没接好，先用蓝奏云、WebDAV 或同步文件夹。");
                            break;
                        }
                        if (_store.IsPrivate && _store.IsLocked)
                        {
                            ReplyError(message, "私密数据文件夹已锁定，先解锁再下载。");
                            break;
                        }
                        var cloudSecret = _sync.LoadAccountSecret(account.Id);
                        var cloudCookies = "";
                        try
                        {
                            using var secretDoc = JsonDocument.Parse(cloudSecret);
                            cloudCookies = secretDoc.RootElement.TryGetProperty("cookies", out var cookiesValue)
                                ? cookiesValue.GetString() ?? ""
                                : "";
                        }
                        catch
                        {
                            // ignored
                        }
                        var cloudStaging = _sync.StagingDir(account.Id);
                        if (Directory.Exists(cloudStaging))
                        {
                            Directory.Delete(cloudStaging, true);
                        }
                        Directory.CreateDirectory(cloudStaging);
                        var zipName = "WinNote-" + _profiles.ActiveId + ".zip";
                        var download = await LanzouCloudClient.DownloadAsync(
                            LanzouCloudClient.CookieHeader(cloudCookies), zipName, cloudStaging, CancellationToken.None);
                        if (!download.Ok)
                        {
                            ReplyError(message, download.Error ?? "蓝奏云下载失败");
                            break;
                        }
                        var cloudApplied = _sync.ApplyPull(_store.DataDir, cloudStaging);
                        _store.SwitchTo(_store.DataDir);
                        DataMigration.Ensure(_store.DataDir);
                        _importer = new ImportService(_store.ImagesDir);
                        _theme = _store.Theme;
                        ApplyTheme(_theme);
                        RemapMediaHosts();
                        Reply(message, new
                        {
                            reload = true,
                            downloaded = download.Downloaded,
                            copied = cloudApplied.copied,
                            removed = cloudApplied.removed,
                        });
                        break;
                    }
                    if (_store.IsPrivate && !_store.IsLocked)
                    {
                        _store.Seal();
                    }
                    var staging = _sync.StagingDir(account.Id);
                    var result = await _sync.PullAccountAsync(
                        account, staging, _sync.LoadAccountPassword(accountId), CancellationToken.None);
                    if (!result.Ok)
                    {
                        ReplyError(message, result.Error ?? "下载失败");
                        break;
                    }
                    var applied = _sync.ApplyPull(_store.DataDir, staging);
                    _store.SwitchTo(_store.DataDir);
                    DataMigration.Ensure(_store.DataDir);
                    _importer = new ImportService(_store.ImagesDir);
                    _theme = _store.Theme;
                    ApplyTheme(_theme);
                    RemapMediaHosts();
                    Reply(message, new
                    {
                        reload = true,
                        downloaded = result.Downloaded,
                        copied = applied.copied,
                        removed = applied.removed,
                    });
                    break;
                }

                case "syncSaveConfig":
                {
                    var profile = _sync.SaveProfile(
                        _profiles.ActiveId,
                        PayloadString(payload, "backend"),
                        PayloadString(payload, "remote"),
                        PayloadString(payload, "username"));
                    var password = PayloadString(payload, "password") ?? "";
                    if (!string.IsNullOrEmpty(password))
                    {
                        _sync.SavePassword(_profiles.ActiveId, password);
                    }
                    Reply(message, BuildSyncPayload());
                    break;
                }

                case "syncTest":
                {
                    var profile = _sync.GetProfile(_profiles.ActiveId);
                    var result = await _sync.TestAsync(profile, PayloadString(payload, "password"), CancellationToken.None);
                    Reply(message, new { ok = result.Ok, error = result.Error });
                    break;
                }

                case "syncPush":
                {
                    if (_store.IsPrivate && _store.IsLocked)
                    {
                        ReplyError(message, "私密数据文件夹已锁定，先解锁再上传。");
                        break;
                    }
                    _store.SaveAll(_store.Notes);
                    var profile = _sync.GetProfile(_profiles.ActiveId);
                    var result = await _sync.PushAsync(
                        profile, _store.DataDir, PayloadString(payload, "password"), CancellationToken.None);
                    if (!result.Ok)
                    {
                        ReplyError(message, result.Error ?? "上传失败");
                        break;
                    }
                    Reply(message, new
                    {
                        uploaded = result.Uploaded,
                        deleted = result.Deleted,
                        skipped = result.Skipped,
                    });
                    break;
                }

                case "syncPull":
                {
                    if (_store.IsPrivate && !_store.IsLocked)
                    {
                        _store.Seal();
                    }
                    var profile = _sync.GetProfile(_profiles.ActiveId);
                    var staging = _sync.StagingDir(profile.SyncId);
                    var result = await _sync.PullAsync(
                        profile, staging, PayloadString(payload, "password"), CancellationToken.None);
                    if (!result.Ok)
                    {
                        ReplyError(message, result.Error ?? "下载失败");
                        break;
                    }
                    var applied = _sync.ApplyPull(_store.DataDir, staging);
                    _store.SwitchTo(_store.DataDir);
                    DataMigration.Ensure(_store.DataDir);
                    _importer = new ImportService(_store.ImagesDir);
                    _theme = _store.Theme;
                    ApplyTheme(_theme);
                    RemapMediaHosts();
                    Reply(message, new
                    {
                        reload = true,
                        downloaded = result.Downloaded,
                        copied = applied.copied,
                        removed = applied.removed,
                    });
                    break;
                }

                case "saveTranslationSettings":
                {
                    var provider = PayloadString(payload, "provider") ?? "mymemory";
                    var source = PayloadString(payload, "source") ?? "auto";
                    var target = PayloadString(payload, "target") ?? "zh-CN";
                    var apiKey = PayloadString(payload, "apiKey") ?? "";
                    var region = PayloadString(payload, "region") ?? "";
                    _store.SaveTranslationSettings(provider, source, target, apiKey, region);
                    Reply(message, new
                    {
                        provider = _store.Settings.TranslationProvider,
                        source = _store.Settings.TranslationSource,
                        target = _store.Settings.TranslationTarget,
                        hasApiKey = !string.IsNullOrWhiteSpace(_store.Settings.TranslationApiKey),
                        region = _store.Settings.TranslationRegion,
                        modelsDir = ModelsDir,
                    });
                    break;
                }

                case "voiceStart":
                {
                    if (_voice.Start(out var error))
                    {
                        Reply(message, new { listening = true });
                    }
                    else
                    {
                        ReplyError(message, error ?? "无法启动语音识别。");
                    }

                    break;
                }

                case "voiceStop":
                    _voice.Stop();
                    Reply(message, new { listening = false });
                    break;

                case "winMin":
                    WindowState = WindowState.Minimized;
                    Reply(message, null);
                    break;

                case "winMax":
                    ToggleMaximize();
                    Reply(message, null);
                    break;

                case "winClose":
                    Reply(message, null);
                    _ = Dispatcher.BeginInvoke(Close);
                    break;

                default:
                    ReplyError(message, "未知命令：" + message.Cmd);
                    break;
            }
        }
        catch (Exception ex)
        {
            ReplyError(message, ex.Message);
        }
    }

    private object ImportImage(string sourcePath)
    {
        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".webp" or ".tif" or ".tiff"))
        {
            extension = ".png";
        }

        var fileName = $"{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}{extension}";
        File.Copy(sourcePath, Path.Combine(_store.ImagesDir, fileName), false);
        return new { file = fileName, url = "https://media.local/" + fileName };
    }

    private object SaveImageData(string dataUrl)
    {
        var comma = dataUrl.IndexOf(',');
        if (comma < 0)
        {
            throw new InvalidOperationException("图片数据格式不正确。");
        }

        var header = dataUrl[..comma];
        var extension = header.Contains("image/jpeg", StringComparison.OrdinalIgnoreCase) ? ".jpg"
            : header.Contains("image/webp", StringComparison.OrdinalIgnoreCase) ? ".webp"
            : ".png";
        var bytes = Convert.FromBase64String(dataUrl[(comma + 1)..]);
        var fileName = $"{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}{extension}";
        File.WriteAllBytes(Path.Combine(_store.ImagesDir, fileName), bytes);
        return new { file = fileName, url = "https://media.local/" + fileName };
    }

    private static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }

        name = name.Trim();
        return string.IsNullOrWhiteSpace(name) ? "备忘录" : name;
    }

    private string? ChooseExportPath(
        JsonElement payload,
        string dialogTitle,
        string fileTitle,
        string filter,
        string extension)
    {
        var explicitPath = PayloadString(payload, "path");
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var fullPath = Path.GetFullPath(explicitPath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            return fullPath;
        }

        var dialog = new SaveFileDialog
        {
            Title = dialogTitle,
            Filter = filter,
            FileName = SanitizeFileName(string.IsNullOrWhiteSpace(fileTitle) ? "无标题备忘录" : fileTitle.Trim()) + extension,
        };

        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private static string? PayloadString(JsonElement payload, string name)
    {
        if (payload.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static object ToImportDto(ImportResult result)
    {
        return new
        {
            title = result.Title,
            html = result.Html,
            text = result.Text,
            warning = result.Warning,
            sourceName = result.SourceName,
            needsSanitize = result.NeedsSanitize,
            images = result.Images,
        };
    }

    private static string? GetStartupFile()
    {
        var args = Environment.GetCommandLineArgs();
        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith("-", StringComparison.Ordinal) || arg.StartsWith("/", StringComparison.Ordinal))
            {
                continue;
            }

            if (File.Exists(arg))
            {
                return Path.GetFullPath(arg);
            }
        }

        return null;
    }

    private string EnsureOcrLanguage()
    {
        var languages = OcrService.AvailableLanguages();
        if (languages.Count == 0)
        {
            return _store.Settings.OcrLanguage;
        }

        if (languages.Any(language =>
                string.Equals(language.Tag, _store.Settings.OcrLanguage, StringComparison.OrdinalIgnoreCase)))
        {
            return _store.Settings.OcrLanguage;
        }

        var fallback = languages[0].Tag;
        _store.SaveOcrLanguage(fallback);
        return fallback;
    }

    private object BuildAppearancePayload()
    {
        return new
        {
            themeId = _store.Settings.ThemeId,
            accent = _store.Settings.Accent,
            radiusStyle = _store.Settings.RadiusStyle,
            animations = _store.Settings.Animations,
            topSafeInset = _store.Settings.TopSafeInset,
        };
    }

    private List<string> ListCustomThemes()
    {
        try
        {
            return Directory.GetFiles(_store.AppearanceDir, "*.js")
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList()!;
        }
        catch
        {
            return new List<string>();
        }
    }

    private void ApplyChromeColors(
        Color background,
        Color foreground,
        Color sub,
        Color hover,
        Color pressed,
        Color line)
    {
        Resources["ChromeBg"] = new SolidColorBrush(background);
        Resources["ChromeFg"] = new SolidColorBrush(foreground);
        Resources["ChromeSub"] = new SolidColorBrush(sub);
        Resources["ChromeHover"] = new SolidColorBrush(hover);
        Resources["ChromePressed"] = new SolidColorBrush(pressed);
        Resources["ChromeLine"] = new SolidColorBrush(line);

        RootGrid.Background = new SolidColorBrush(background);
        TitleBar.Background = new SolidColorBrush(background);
        TitleBar.BorderBrush = new SolidColorBrush(line);
        AppTitle.Foreground = new SolidColorBrush(foreground);
        AppSub.Foreground = new SolidColorBrush(sub);
        BtnMin.Foreground = new SolidColorBrush(foreground);
        BtnMax.Foreground = new SolidColorBrush(foreground);
        BtnClose.Foreground = new SolidColorBrush(foreground);
        Background = new SolidColorBrush(background);
        UpdateWebBackground();
    }

    private static Color ParseColor(string? value, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        try
        {
            return (Color)ColorConverter.ConvertFromString(value);
        }
        catch
        {
            return fallback;
        }
    }

    private static string SanitizeThemeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }

        name = name.Trim();
        if (!name.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
        {
            name += ".js";
        }
        return string.IsNullOrWhiteSpace(name) ? "theme-" + Guid.NewGuid().ToString("N")[..8] + ".js" : name;
    }

    private static bool PayloadBool(JsonElement payload, string name, bool fallback)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty(name, out var value))
        {
            return fallback;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) ? parsed : fallback,
            _ => fallback,
        };
    }

    private static int PayloadInt(JsonElement payload, string name, int fallback)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty(name, out var value))
        {
            return fallback;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return number;
        }
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed))
        {
            return parsed;
        }
        return fallback;
    }

    private static readonly Regex NoteMediaRegex = new(
        @"https://(media|files)\.local/([^""'\s<>]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private void CopyNoteMedia(NoteStore source, Note note)
    {
        if (string.IsNullOrEmpty(note.Html))
        {
            return;
        }

        note.Html = NoteMediaRegex.Replace(note.Html, match =>
        {
            var kind = match.Groups[1].Value.ToLowerInvariant();
            var encodedName = match.Groups[2].Value;
            string name;
            try
            {
                name = Uri.UnescapeDataString(encodedName);
            }
            catch
            {
                return match.Value;
            }

            name = Path.GetFileName(name);
            if (string.IsNullOrWhiteSpace(name))
            {
                return match.Value;
            }

            var sourceDir = kind == "media" ? source.ImagesDir : source.FilesDir;
            var targetDir = kind == "media" ? _store.ImagesDir : _store.FilesDir;
            var sourcePath = Path.Combine(sourceDir, name);
            if (!File.Exists(sourcePath))
            {
                return match.Value;
            }

            var targetName = name;
            var targetPath = Path.Combine(targetDir, targetName);
            if (File.Exists(targetPath))
            {
                targetName = $"transfer_{Guid.NewGuid():N}_{name}";
                targetPath = Path.Combine(targetDir, targetName);
            }
            Directory.CreateDirectory(targetDir);
            File.Copy(sourcePath, targetPath, false);
            return $"https://{kind}.local/{Uri.EscapeDataString(targetName)}";
        });
    }

    public object? GetDetachedNote(string id)
    {
        var note = _store.Notes.FirstOrDefault(item => item.Id == id);
        if (note is null)
        {
            return null;
        }

        return new
        {
            note,
            theme = _theme,
            style = _store.Settings.ThemeId,
            accent = _store.Settings.Accent,
            radiusStyle = _store.Settings.RadiusStyle,
            appearance = BuildAppearancePayload(),
        };
    }

    public object? SaveDetachedNote(string id, Note incoming)
    {
        var existing = _store.Notes.FirstOrDefault(item => item.Id == id);
        if (existing is null)
        {
            return null;
        }

        existing.Title = incoming.Title ?? "";
        existing.Html = incoming.Html ?? "";
        existing.Text = incoming.Text ?? "";
        existing.Images = incoming.Images ?? Array.Empty<string>();
        existing.Files = incoming.Files ?? Array.Empty<string>();
        existing.Tags = incoming.Tags ?? Array.Empty<string>();
        existing.UpdatedAt = DateTimeOffset.Now.ToString("o");
        _store.SaveAll(_store.Notes.ToList());
        BroadcastNoteChanged(existing);
        return new
        {
            note = existing,
            savedAt = existing.UpdatedAt,
        };
    }

    private void BroadcastNoteChanged(Note note)
    {
        foreach (var window in _detachedWindows.Values.ToList())
        {
            window.NotifyNoteChanged(note);
        }

        try
        {
            Web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                @event = "noteChanged",
                note,
            }, JsonDefaults.Options));
        }
        catch
        {
            // ignored
        }
    }

    private void OpenDetachedNote(string id, int screenX, int screenY)
    {
        if (_detachedWindows.TryGetValue(id, out var existing))
        {
            existing.Activate();
            return;
        }
        if (_webEnvironment is null || string.IsNullOrWhiteSpace(_webDir))
        {
            return;
        }

        var note = _store.Notes.FirstOrDefault(item => item.Id == id);
        if (note is null)
        {
            return;
        }

        var window = new DetachedNoteWindow(this, id, _webEnvironment, _webDir)
        {
            Title = string.IsNullOrWhiteSpace(note.Title) ? "无标题便签" : note.Title,
        };
        if (screenX != int.MinValue && screenY != int.MinValue)
        {
            window.Left = Math.Max(0, screenX + 12);
            window.Top = Math.Max(0, screenY + 12);
        }
        else
        {
            window.Left = Math.Max(0, Left + 80);
            window.Top = Math.Max(0, Top + 80);
        }

        _detachedWindows[id] = window;
        window.Show();
        try
        {
            Web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                @event = "detachedOpened",
                id,
            }, JsonDefaults.Options));
        }
        catch
        {
            // ignored
        }
    }

    public void DetachedWindowClosed(DetachedNoteWindow window)
    {
        if (_detachedWindows.TryGetValue(window.NoteId, out var tracked) && ReferenceEquals(tracked, window))
        {
            _detachedWindows.Remove(window.NoteId);
        }

        try
        {
            Web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                @event = "detachedClosed",
                id = window.NoteId,
            }, JsonDefaults.Options));
        }
        catch
        {
            // ignored
        }
    }

    public void ReturnFromDetached(string id, DetachedNoteWindow window)
    {
        window.Close();
        Activate();
        try
        {
            Web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                @event = "selectNote",
                id,
            }, JsonDefaults.Options));
        }
        catch
        {
            // ignored
        }
    }

    private void CloseAllDetachedWindows()
    {
        foreach (var window in _detachedWindows.Values.ToList())
        {
            try
            {
                window.Close();
            }
            catch
            {
                // ignored
            }
        }
        _detachedWindows.Clear();
    }

    private object BuildTransferNotesReply(
        NoteStore source,
        JsonElement payload,
        string id,
        string name,
        string path,
        bool isPrivate)
    {
        if (source.IsPrivate && source.IsLocked)
        {
            var password = PayloadString(payload, "password") ?? "";
            if (string.IsNullOrEmpty(password))
            {
                source.Lock();
                return new
                {
                    locked = true,
                    profile = new { id, name, path, isPrivate = true },
                    notes = Array.Empty<object>(),
                };
            }
            source.Unlock(password);
        }

        var summaries = source.Notes
            .Where(note => !note.Deleted)
            .OrderByDescending(note => note.UpdatedAt)
            .Select(note => new
            {
                id = note.Id,
                title = note.Title,
                text = note.Text,
                updatedAt = note.UpdatedAt,
                locked = note.Locked,
            })
            .ToList();
        source.Lock();
        return new
        {
            locked = false,
            profile = new { id, name, path, isPrivate },
            notes = summaries,
        };
    }

    private int ImportProfileNotes(NoteStore source, JsonElement payload)
    {
        var password = PayloadString(payload, "password") ?? "";
        var selected = payload.TryGetProperty("noteIds", out var idsElement)
            ? idsElement.EnumerateArray().Select(item => item.GetString() ?? "").Where(item => item.Length > 0).ToHashSet()
            : new HashSet<string>();
        if (selected.Count == 0)
        {
            throw new InvalidOperationException("没有选择要导入的笔记。");
        }

        source.Load();
        if (source.IsPrivate)
        {
            if (string.IsNullOrEmpty(password))
            {
                throw new UnauthorizedAccessException("来源私密文件夹需要密码。");
            }
            source.Unlock(password);
        }

        var targetNotes = _store.Notes.ToList();
        var added = 0;
        foreach (var note in source.Notes.Where(note => !note.Deleted && selected.Contains(note.Id)))
        {
            var clone = JsonSerializer.Deserialize<Note>(
                JsonSerializer.Serialize(note, JsonDefaults.Options),
                JsonDefaults.Options);
            if (clone is null)
            {
                continue;
            }

            if (targetNotes.Any(item => item.Id == clone.Id))
            {
                clone.Id = "n_" + Guid.NewGuid().ToString("N")[..10];
            }
            CopyNoteMedia(source, clone);
            targetNotes.Add(clone);
            added++;
        }

        source.Lock();
        if (added > 0)
        {
            _store.SaveAll(targetNotes);
        }
        return added;
    }

    private static string ResolveModelsDir()
    {
        var portable = Path.Combine(AppContext.BaseDirectory, "WinNote-Models");
        try
        {
            Directory.CreateDirectory(portable);
            var probe = Path.Combine(portable, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return portable;
        }
        catch
        {
            var local = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinNote",
                "Models");
            Directory.CreateDirectory(local);
            return local;
        }
    }

    public void OpenSyncSheetFromDetached()
    {
        Post(new { @event = "openSyncSheet" });
    }

    public void OpenTestLogin()
    {
        var providerId = Environment.GetEnvironmentVariable("WINNOTE_AUTO_LOGIN_PROVIDER") ?? "pan123";
        var provider = CloudProviders.Find(providerId);
        if (provider is null)
        {
            return;
        }
        var login = new CloudLoginWindow(provider) { Owner = this };
        if (login.ShowDialog() == true && login.Result is not null)
        {
            _sync.AddCloudAccount(provider, login.Result);
        }
    }

    /// <summary>
    /// 从「添加网盘」进来的登录流程。和 OpenTestLogin 的区别是这里要回 JSON 给前端，
    /// 所以由 Dispatcher 延后执行，避免在 WebView2 的消息回调里开模态窗口。
    /// </summary>
    private void OpenCloudLogin(CloudProvider provider, BridgeMessage message)
    {
        try
        {
            var login = new CloudLoginWindow(provider) { Owner = this };
            if (login.ShowDialog() != true || login.Result is null)
            {
                ReplyError(message, "已取消登录。");
                return;
            }
            var account = _sync.AddCloudAccount(provider, login.Result);
            Reply(message, new { accounts = _sync.ListAccounts(), added = account });
        }
        catch (Exception ex)
        {
            ReplyError(message, ex.Message);
        }
    }

    private object BuildSyncPayload()    {
        var profile = _sync.GetProfile(_profiles.ActiveId);
        return new
        {
            configured = !string.IsNullOrWhiteSpace(profile.Remote),
            backend = profile.Backend,
            remote = profile.Remote,
            username = profile.Username,
            syncId = profile.SyncId,
            hasPassword = _sync.HasPassword(_profiles.ActiveId),
            sidecar = _sync.EngineAvailable,
            accounts = _sync.ListAccounts(),
            providers = CloudProviders.All.Select(provider => new
            {
                id = provider.Id,
                name = provider.Name,
                accent = provider.Accent,
                note = provider.Note,
            }),
        };
    }

    private object BuildDataPayload()
    {        return new
        {
            notes = _store.Notes,
            settings = new
            {
                theme = _theme,
                folders = _store.Settings.Folders,
                hasPasscode = _store.HasPasscode,
                ocrLanguage = EnsureOcrLanguage(),
                ocrLanguages = OcrService.AvailableLanguages(),
                appearance = BuildAppearancePayload(),
                customThemes = ListCustomThemes(),
                appearanceDir = _store.AppearanceDir,
                shortcuts = _store.Settings.Shortcuts,
                translation = new
                {
                    provider = _store.Settings.TranslationProvider,
                    source = _store.Settings.TranslationSource,
                    target = _store.Settings.TranslationTarget,
                    hasApiKey = !string.IsNullOrWhiteSpace(_store.Settings.TranslationApiKey),
                    region = _store.Settings.TranslationRegion,
                },
                modelsDir = ModelsDir,
                sync = BuildSyncPayload(),
            },
            profile = new
            {
                id = _profiles.ActiveId,
                name = _profiles.Active.Name,
                path = _profiles.Active.Path,
                profiles = _profiles.Profiles,
            },
            vault = new
            {
                isPrivate = _store.IsPrivate,
                locked = _store.IsLocked,
            },
        };
    }

    private void RemapMediaHosts()
    {
        try
        {
            if (Web.CoreWebView2 is not null)
            {
                Web.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "media.local", _store.ImagesDir, CoreWebView2HostResourceAccessKind.Allow);
                Web.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "files.local", _store.FilesDir, CoreWebView2HostResourceAccessKind.Allow);
                Web.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "appearance.local", _store.AppearanceDir, CoreWebView2HostResourceAccessKind.Allow);
                UpdateWebBackground();
            }
        }
        catch
        {
            // ignored
        }
    }

    private void Reply(BridgeMessage message, object? data)
    {
        Post(new { id = message.Id, ok = true, data });
    }

    private void ReplyError(BridgeMessage message, string error)
    {
        Post(new { id = message.Id, ok = false, error });
    }

    private void Post(object payload)
    {
        if (Dispatcher.CheckAccess())
        {
            Send(payload);
        }
        else
        {
            Dispatcher.BeginInvoke(() => Send(payload));
        }
    }

    private void Send(object payload)
    {
        try
        {
            Web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(payload, JsonDefaults.Options));
        }
        catch
        {
            // ignored
        }
    }

    private void OnVoiceFinalText(string text) =>
        Post(new { @event = "voiceText", data = new { text } });

    private void OnVoiceHypothesis(string text) =>
        Post(new { @event = "voiceHypo", data = new { text } });

    private void OnVoiceListeningChanged(bool listening) =>
        Post(new { @event = "voiceState", data = new { state = listening ? "listening" : "stopped" } });

    private void OnVoiceFailed(string message) =>
        Post(new { @event = "voiceState", data = new { state = "error", message } });

    private void ApplyTheme(string theme)
    {
        _theme = theme == "dark" ? "dark" : "light";
        var dark = _theme == "dark";

        var background = dark ? Color.FromRgb(0x0E, 0x0F, 0x12) : Color.FromRgb(0xF2, 0xF3, 0xF5);
        var foreground = dark ? Color.FromRgb(0xEC, 0xED, 0xEF) : Color.FromRgb(0x1A, 0x1A, 0x1C);
        var sub = dark ? Color.FromRgb(0x8A, 0x8D, 0x94) : Color.FromRgb(0x8E, 0x90, 0x96);
        var hover = dark ? Color.FromRgb(0x25, 0x27, 0x2C) : Color.FromRgb(0xE4, 0xE6, 0xEA);
        var pressed = dark ? Color.FromRgb(0x2F, 0x31, 0x37) : Color.FromRgb(0xD9, 0xDB, 0xE0);
        var line = dark ? Color.FromRgb(0x22, 0x24, 0x28) : Color.FromRgb(0xE6, 0xE8, 0xEC);

        Resources["ChromeBg"] = new SolidColorBrush(background);
        Resources["ChromeFg"] = new SolidColorBrush(foreground);
        Resources["ChromeSub"] = new SolidColorBrush(sub);
        Resources["ChromeHover"] = new SolidColorBrush(hover);
        Resources["ChromePressed"] = new SolidColorBrush(pressed);
        Resources["ChromeLine"] = new SolidColorBrush(line);

        RootGrid.Background = new SolidColorBrush(background);
        TitleBar.Background = new SolidColorBrush(background);
        TitleBar.BorderBrush = new SolidColorBrush(line);
        AppTitle.Foreground = new SolidColorBrush(foreground);
        AppSub.Foreground = new SolidColorBrush(sub);
        BtnMin.Foreground = new SolidColorBrush(foreground);
        BtnMax.Foreground = new SolidColorBrush(foreground);
        BtnClose.Foreground = new SolidColorBrush(foreground);
        Background = new SolidColorBrush(background);
        UpdateWebBackground();
    }

    private void UpdateWebBackground()
    {
        if (Web?.CoreWebView2 is null)
        {
            return;
        }

        try
        {
            var c = ((SolidColorBrush)Background).Color;
            Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, c.R, c.G, c.B);
        }
        catch
        {
            // ignored
        }
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            _hotKeyHandle = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(_hotKeyHandle);
            _hwndSource?.AddHook(WndProc);

            var preference = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(_hotKeyHandle, 33, ref preference, sizeof(int));
            TryRegisterHotKeys(_store.Settings.Shortcuts, out _);
        }
        catch
        {
            // ignored
        }
    }

    private void UnregisterQuickNoteHotKey()
    {
        try
        {
            UnregisterHotKeysOnly();
            _hwndSource?.RemoveHook(WndProc);
            _hwndSource = null;
        }
        catch
        {
            // ignored
        }
    }

    private void UnregisterHotKeysOnly()
    {
        if (_hotKeyHandle == IntPtr.Zero)
        {
            return;
        }

        if (_quickHotKeyRegistered)
        {
            UnregisterHotKey(_hotKeyHandle, QuickNoteHotKeyId);
            _quickHotKeyRegistered = false;
        }
        if (_moveHotKeyRegistered)
        {
            UnregisterHotKey(_hotKeyHandle, MoveWindowHotKeyId);
            _moveHotKeyRegistered = false;
        }
    }

    private bool TryRegisterHotKeys(Dictionary<string, string> shortcuts, out string error)
    {
        error = "";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in shortcuts)
        {
            if (!string.IsNullOrWhiteSpace(pair.Value) && !seen.Add(pair.Value.Trim()))
            {
                error = $"快捷键 {pair.Value.Trim()} 重复了。";
                return false;
            }
        }

        if (!shortcuts.TryGetValue("globalQuickNote", out var quickText)
            || !TryParseHotKey(quickText, out var quickMods, out var quickKey))
        {
            error = "全局快速新建的快捷键格式不正确。";
            return false;
        }
        if (!shortcuts.TryGetValue("moveWindow", out var moveText)
            || !TryParseHotKey(moveText, out var moveMods, out var moveKey))
        {
            error = "移动窗口的快捷键格式不正确。";
            return false;
        }

        UnregisterHotKeysOnly();
        if (_hotKeyHandle == IntPtr.Zero)
        {
            error = "窗口还没有准备好。";
            return false;
        }

        if (!RegisterHotKey(_hotKeyHandle, QuickNoteHotKeyId, quickMods, quickKey))
        {
            error = $"全局快速新建 {quickText} 已被其他程序占用。";
            return false;
        }
        _quickHotKeyRegistered = true;

        if (!RegisterHotKey(_hotKeyHandle, MoveWindowHotKeyId, moveMods, moveKey))
        {
            UnregisterHotKey(_hotKeyHandle, QuickNoteHotKeyId);
            _quickHotKeyRegistered = false;
            error = $"移动窗口 {moveText} 已被其他程序占用。";
            return false;
        }
        _moveHotKeyRegistered = true;
        return true;
    }

    private static bool TryParseHotKey(string text, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            return false;
        }

        foreach (var part in parts[..^1])
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= 0x0002;
                    break;
                case "alt":
                    modifiers |= 0x0001;
                    break;
                case "shift":
                    modifiers |= 0x0004;
                    break;
                case "win":
                case "meta":
                    modifiers |= 0x0008;
                    break;
                default:
                    return false;
            }
        }

        var key = parts[^1].ToUpperInvariant();
        if (key.Length == 1 && key[0] is >= 'A' and <= 'Z' or >= '0' and <= '9')
        {
            virtualKey = key[0];
            return true;
        }
        if (key.Length is 2 or 3 && key[0] == 'F' && int.TryParse(key[1..], out var f) && f is >= 1 and <= 24)
        {
            virtualKey = (uint)(0x70 + f - 1);
            return true;
        }

        virtualKey = key switch
        {
            "," or "COMMA" => 0xBC,
            "." or "PERIOD" => 0xBE,
            "SPACE" => 0x20,
            "ENTER" or "RETURN" => 0x0D,
            "TAB" => 0x09,
            "BACKSPACE" => 0x08,
            "DELETE" => 0x2E,
            "INSERT" => 0x2D,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" => 0x21,
            "PAGEDOWN" => 0x22,
            "LEFT" => 0x25,
            "UP" => 0x26,
            "RIGHT" => 0x27,
            "DOWN" => 0x28,
            _ => 0,
        };
        return virtualKey != 0;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmGetMinMaxInfo = 0x0024;
        const int wmHotKey = 0x0312;

        if (msg == wmGetMinMaxInfo)
        {
            ApplyMonitorWorkArea(hwnd, lParam);
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == wmHotKey && wParam.ToInt32() == QuickNoteHotKeyId)
        {
            handled = true;
            ShowQuickNote();
        }
        else if (msg == wmHotKey && wParam.ToInt32() == MoveWindowHotKeyId)
        {
            handled = true;
            StartMoveWindow();
        }

        return IntPtr.Zero;
    }

    private void StartMoveWindow()
    {
        Activate();
        _ = Dispatcher.BeginInvoke(() =>
        {
            try
            {
                DragMove();
            }
            catch
            {
                // ignored
            }
        });
    }

    private void ShowQuickNote()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Show();
        Activate();
        Post(new { @event = "quickNote", data = new { } });
    }

    private void ApplyMonitorWorkArea(IntPtr hwnd, IntPtr lParam)
    {
        var monitor = MonitorFromWindow(hwnd, 0x00000002); // MONITOR_DEFAULTTONEAREST
        if (monitor == IntPtr.Zero)
        {
            return;
        }

        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return;
        }

        var minMax = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var inset = Math.Clamp(_store.Settings.TopSafeInset, 0, 80);
        if (inset > 0)
        {
            // WindowChrome 最大化时会吃掉 8px 边框，补回来保证实际留白等于用户设置值。
            inset += 8;
        }
        minMax.ptMaxPosition.X = info.rcWork.Left - info.rcMonitor.Left;
        minMax.ptMaxPosition.Y = info.rcWork.Top - info.rcMonitor.Top + inset;
        minMax.ptMaxSize.X = info.rcWork.Right - info.rcWork.Left;
        minMax.ptMaxSize.Y = Math.Max(200, info.rcWork.Bottom - info.rcWork.Top - inset);
        Marshal.StructureToPtr(minMax, lParam, true);
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        var maximized = WindowState == WindowState.Maximized;
        MaxGlyph.Text = maximized ? "\uE923" : "\uE922";
        if (WebHost is not null)
        {
            WebHost.Margin = maximized ? new Thickness(0) : new Thickness(5, 0, 5, 5);
        }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
                // ignored
            }
        }
    }

    private void BtnMin_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void BtnMax_Click(object sender, RoutedEventArgs e)
    {
        ToggleMaximize();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        e.Cancel = true;
        try
        {
            if (Web.CoreWebView2 is not null)
            {
                var flush = Web.CoreWebView2.ExecuteScriptAsync("window.__flushSave ? window.__flushSave() : null");
                await Task.WhenAny(flush, Task.Delay(1500));
                await Task.Delay(300);
            }
        }
        catch
        {
            // ignored
        }

        try
        {
            CloseAllDetachedWindows();
            _store.Seal();
        }
        catch
        {
            // ignored: 关闭时不要因为私密文件夹同步失败阻止退出
        }

        _allowClose = true;
        _voice.Stop();
        _recorder.Dispose();
        Close();
    }

    private static string GetFileKind(string extension)
    {
        return extension.ToLowerInvariant() switch
        {
            ".mp3" or ".wav" or ".m4a" or ".aac" or ".ogg" or ".flac" or ".wma" => "audio",
            ".mp4" or ".webm" or ".mov" or ".mkv" or ".avi" or ".wmv" => "video",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff" => "image",
            _ => "file",
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint ptReserved;
        public NativePoint ptMaxSize;
        public NativePoint ptMaxPosition;
        public NativePoint ptMinTrackSize;
        public NativePoint ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public sealed class BridgeMessage
    {
        public long Id { get; set; }
        public string? Cmd { get; set; }
        public JsonElement Payload { get; set; }
    }
}

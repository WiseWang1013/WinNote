using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinNote.Models;

namespace WinNote.Services;

public sealed class NoteStore
{
    private readonly object _gate = new();
    private string _notesFile = "";
    private string _settingsFile = "";
    private List<Note> _notes = new();
    private AppSettings _settings = new();
    private bool _isPrivate;
    private bool _locked;
    private byte[]? _vaultKey;
    private string _vaultSalt = "";
    private int _vaultIterations = VaultCrypto.DefaultIterations;
    private string _vaultImagesDir = "";
    private string _vaultFilesDir = "";
    private string _sessionDir = "";

    public NoteStore(string? dataDir = null)
    {
        Configure(dataDir);
    }

    public string DataDir { get; private set; } = "";
    public string ImagesDir { get; private set; } = "";
    public string FilesDir { get; private set; } = "";
    public string AppearanceDir { get; private set; } = "";
    public AppSettings Settings => _settings;
    public string Theme => _settings.Theme;
    public bool HasPasscode => !string.IsNullOrEmpty(_settings.LockHash);
    public bool IsPrivate => _isPrivate;
    public bool IsLocked => _isPrivate && _locked;
    public string VaultSessionDir => _sessionDir;
    public IReadOnlyList<Note> Notes => _notes;

    public void SwitchTo(string dataDir)
    {
        lock (_gate)
        {
            Seal();
            Configure(dataDir);
            _notes = new List<Note>();
            _settings = new AppSettings();
            Load();
        }
    }

    private void Configure(string? dataDir)
    {
        _isPrivate = false;
        _locked = false;
        if (_vaultKey is not null)
        {
            CryptographicOperations.ZeroMemory(_vaultKey);
            _vaultKey = null;
        }
        _vaultSalt = "";
        _vaultIterations = VaultCrypto.DefaultIterations;
        _sessionDir = "";
        _vaultImagesDir = "";
        _vaultFilesDir = "";

        DataDir = System.IO.Path.GetFullPath(
            string.IsNullOrWhiteSpace(dataDir)
                ? System.IO.Path.Combine(AppContext.BaseDirectory, "data")
                : dataDir);
        ImagesDir = System.IO.Path.Combine(DataDir, "images");
        FilesDir = System.IO.Path.Combine(DataDir, "files");
        AppearanceDir = System.IO.Path.Combine(DataDir, "appearance");
        Directory.CreateDirectory(ImagesDir);
        Directory.CreateDirectory(FilesDir);
        Directory.CreateDirectory(AppearanceDir);
        Directory.CreateDirectory(System.IO.Path.Combine(DataDir, "web"));
        _notesFile = System.IO.Path.Combine(DataDir, "notes.json");
        _settingsFile = System.IO.Path.Combine(DataDir, "settings.json");

        if (File.Exists(_notesFile) && VaultCrypto.IsEnvelope(File.ReadAllText(_notesFile, Encoding.UTF8)))
        {
            _isPrivate = true;
            _locked = true;
            SetupPrivatePaths();
        }
    }

    public List<Note> Load()
    {
        lock (_gate)
        {
            LoadSettings();
            if (!File.Exists(_notesFile))
            {
                _notes = CreateSeedNotes();
                WriteNotes();
                return _notes;
            }

            var raw = File.ReadAllText(_notesFile, Encoding.UTF8);
            if (VaultCrypto.IsEnvelope(raw))
            {
                _isPrivate = true;
                _locked = true;
                _notes = new List<Note>();
                SetupPrivatePaths();
                return _notes;
            }

            try
            {
                _notes = JsonSerializer.Deserialize<List<Note>>(raw, JsonDefaults.Options) ?? new List<Note>();
            }
            catch
            {
                try
                {
                    File.Move(_notesFile, _notesFile + ".bad-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true);
                }
                catch
                {
                    // ignored
                }

                _notes = CreateSeedNotes();
                WriteNotes();
                return _notes;
            }

            var cutoff = DateTimeOffset.Now.AddDays(-30);
            var removed = _notes.RemoveAll(n =>
                n.Deleted &&
                DateTimeOffset.TryParse(n.DeletedAt, out var deletedAt) &&
                deletedAt < cutoff);
            if (removed > 0)
            {
                WriteNotes();
            }

            return _notes;
        }
    }

    public void SaveAll(IEnumerable<Note> notes)
    {
        lock (_gate)
        {
            if (_isPrivate && _locked)
            {
                throw new InvalidOperationException("私密数据文件夹已锁定。");
            }

            _notes = notes.ToList();
            WriteNotes();
            if (_isPrivate)
            {
                SyncPrivateMedia();
            }
        }
    }

    public List<Note> Unlock(string password)
    {
        lock (_gate)
        {
            if (!_isPrivate)
            {
                return _notes;
            }

            var envelope = VaultCrypto.ReadEnvelope(_notesFile);
            var plain = VaultCrypto.Decrypt(envelope, password);
            var salt = Convert.FromBase64String(envelope.Salt);
            _vaultSalt = envelope.Salt;
            _vaultIterations = envelope.Iterations;
            _vaultKey = VaultCrypto.DeriveKey(password, salt, envelope.Iterations);
            _notes = JsonSerializer.Deserialize<List<Note>>(plain, JsonDefaults.Options) ?? new List<Note>();
            _locked = false;
            SetupPrivatePaths();
            RestorePrivateMedia();
            return _notes;
        }
    }

    public void EnablePrivate(string password)
    {
        lock (_gate)
        {
            if (_isPrivate)
            {
                throw new InvalidOperationException("当前数据文件夹已经是私密文件夹。");
            }
            if (string.IsNullOrWhiteSpace(password) || password.Length < 4)
            {
                throw new ArgumentException("私密文件夹密码至少 4 位。", nameof(password));
            }

            var oldImages = ImagesDir;
            var oldFiles = FilesDir;
            var salt = RandomNumberGenerator.GetBytes(VaultCrypto.SaltBytes);
            _vaultSalt = Convert.ToBase64String(salt);
            _vaultIterations = VaultCrypto.DefaultIterations;
            _vaultKey = VaultCrypto.DeriveKey(password, salt, _vaultIterations);
            _isPrivate = true;
            _locked = false;
            SetupPrivatePaths();

            CopyDirectory(oldImages, ImagesDir);
            CopyDirectory(oldFiles, FilesDir);
            SyncPrivateMedia();
            WriteNotes();

            TryDeleteDirectory(oldImages);
            TryDeleteDirectory(oldFiles);
        }
    }

    public void Seal()
    {
        lock (_gate)
        {
            if (!_isPrivate)
            {
                return;
            }

            if (!_locked && _vaultKey is not null)
            {
                WriteNotes();
                SyncPrivateMedia();
            }

            ClearPrivateSession();
            if (_vaultKey is not null)
            {
                CryptographicOperations.ZeroMemory(_vaultKey);
                _vaultKey = null;
            }
            _locked = true;
            _notes.Clear();
        }
    }

    public void Lock()
    {
        Seal();
    }

    public void SaveTheme(string theme)
    {
        lock (_gate)
        {
            _settings.Theme = theme == "dark" ? "dark" : "light";
            WriteSettings();
        }
    }

    public void SaveOcrLanguage(string language)
    {
        lock (_gate)
        {
            _settings.OcrLanguage = string.IsNullOrWhiteSpace(language) ? "zh-Hans" : language;
            WriteSettings();
        }
    }

    public void SaveAppearance(
        string themeId,
        string accent,
        string radiusStyle,
        bool animations,
        int topSafeInset)
    {
        lock (_gate)
        {
            _settings.ThemeId = string.IsNullOrWhiteSpace(themeId) ? "flat" : themeId.Trim();
            _settings.Accent = string.IsNullOrWhiteSpace(accent) ? "blue" : accent.Trim();
            _settings.RadiusStyle = string.IsNullOrWhiteSpace(radiusStyle) ? "squircle" : radiusStyle.Trim();
            _settings.Animations = animations;
            _settings.TopSafeInset = Math.Clamp(topSafeInset, 0, 80);
            WriteSettings();
        }
    }

    public void SaveShortcuts(Dictionary<string, string> shortcuts)
    {
        lock (_gate)
        {
            var merged = AppSettings.CreateDefaultShortcuts();
            foreach (var pair in shortcuts)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                {
                    merged[pair.Key] = pair.Value.Trim();
                }
            }
            _settings.Shortcuts = merged;
            WriteSettings();
        }
    }

    public void SaveTranslationSettings(
        string provider,
        string source,
        string target,
        string? apiKey,
        string? region)
    {
        lock (_gate)
        {
            _settings.TranslationProvider = string.IsNullOrWhiteSpace(provider) ? "mymemory" : provider.Trim();
            _settings.TranslationSource = string.IsNullOrWhiteSpace(source) ? "auto" : source.Trim();
            _settings.TranslationTarget = string.IsNullOrWhiteSpace(target) ? "zh-CN" : target.Trim();
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                _settings.TranslationApiKey = apiKey.Trim();
            }
            _settings.TranslationRegion = string.IsNullOrWhiteSpace(region) ? null : region.Trim();
            WriteSettings();
        }
    }

    public void SaveFolders(IEnumerable<FolderInfo> folders)
    {
        lock (_gate)
        {
            _settings.Folders = folders
                .Where(f => !string.IsNullOrWhiteSpace(f.Id))
                .Select(f => new FolderInfo
                {
                    Id = f.Id.Trim(),
                    Name = string.IsNullOrWhiteSpace(f.Name) ? "未命名文件夹" : f.Name.Trim(),
                    Color = NormalizeColor(f.Color),
                })
                .ToList();

            if (_settings.Folders.Count == 0)
            {
                _settings.Folders = CreateDefaultFolders();
            }

            WriteSettings();
        }
    }

    public void SaveLock(string? salt, string? hash)
    {
        lock (_gate)
        {
            _settings.LockSalt = salt;
            _settings.LockHash = hash;
            WriteSettings();
        }
    }

    private static string NormalizeColor(string? color)
    {
        if (string.IsNullOrWhiteSpace(color))
        {
            return "#4C8DFF";
        }

        var value = color.Trim();
        return System.Text.RegularExpressions.Regex.IsMatch(value, "^#[0-9A-Fa-f]{6}$")
            ? value.ToUpperInvariant()
            : "#4C8DFF";
    }

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsFile))
            {
                var json = File.ReadAllText(_settingsFile, Encoding.UTF8);
                _settings = JsonSerializer.Deserialize<AppSettings>(json, JsonDefaults.Options)
                            ?? new AppSettings();
            }
            else
            {
                _settings = new AppSettings();
            }
        }
        catch
        {
            _settings = new AppSettings();
        }

        _settings.Theme = _settings.Theme == "dark" ? "dark" : "light";
        _settings.ThemeId = string.IsNullOrWhiteSpace(_settings.ThemeId) ? "flat" : _settings.ThemeId;
        _settings.Accent = string.IsNullOrWhiteSpace(_settings.Accent) ? "blue" : _settings.Accent;
        _settings.RadiusStyle = string.IsNullOrWhiteSpace(_settings.RadiusStyle) ? "squircle" : _settings.RadiusStyle;
        _settings.TopSafeInset = Math.Clamp(_settings.TopSafeInset, 0, 80);
        _settings.Folders ??= new List<FolderInfo>();
        if (_settings.Folders.Count == 0)
        {
            _settings.Folders = CreateDefaultFolders();
        }

        var defaultShortcuts = AppSettings.CreateDefaultShortcuts();
        _settings.Shortcuts ??= new Dictionary<string, string>();
        foreach (var pair in defaultShortcuts)
        {
            if (string.IsNullOrWhiteSpace(_settings.Shortcuts.GetValueOrDefault(pair.Key)))
            {
                _settings.Shortcuts[pair.Key] = pair.Value;
            }
        }

        foreach (var folder in _settings.Folders)
        {
            folder.Name = string.IsNullOrWhiteSpace(folder.Name) ? "未命名文件夹" : folder.Name.Trim();
            folder.Color = NormalizeColor(folder.Color);
        }

        if (!File.Exists(_settingsFile))
        {
            WriteSettings();
        }
    }

    private void WriteSettings()
    {
        var json = JsonSerializer.Serialize(_settings, JsonDefaults.Options);
        var temp = _settingsFile + ".tmp";
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        File.Move(temp, _settingsFile, true);
    }

    private void WriteNotes()
    {
        if (_isPrivate)
        {
            if (_locked || _vaultKey is null || string.IsNullOrEmpty(_vaultSalt))
            {
                throw new InvalidOperationException("私密数据文件夹已锁定。");
            }

            var plain = JsonSerializer.SerializeToUtf8Bytes(_notes, JsonDefaults.Options);
            var envelope = VaultCrypto.EncryptWithKey(
                _vaultKey,
                Convert.FromBase64String(_vaultSalt),
                _vaultIterations,
                plain);
            VaultCrypto.WriteEnvelope(_notesFile, envelope);
            return;
        }

        var json = JsonSerializer.Serialize(_notes, JsonDefaults.Options);
        var temp = _notesFile + ".tmp";
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        File.Move(temp, _notesFile, true);
    }

    private void SetupPrivatePaths()
    {
        _sessionDir = Path.Combine(DataDir, ".session");
        _vaultImagesDir = Path.Combine(DataDir, "vault-media", "images");
        _vaultFilesDir = Path.Combine(DataDir, "vault-media", "files");
        Directory.CreateDirectory(_vaultImagesDir);
        Directory.CreateDirectory(_vaultFilesDir);
        ImagesDir = Path.Combine(_sessionDir, "images");
        FilesDir = Path.Combine(_sessionDir, "files");
        Directory.CreateDirectory(ImagesDir);
        Directory.CreateDirectory(FilesDir);
    }

    private void RestorePrivateMedia()
    {
        if (_vaultKey is null)
        {
            return;
        }

        ClearPrivateSession();
        Directory.CreateDirectory(ImagesDir);
        Directory.CreateDirectory(FilesDir);
        RestoreMediaDir(_vaultImagesDir, ImagesDir);
        RestoreMediaDir(_vaultFilesDir, FilesDir);
    }

    private void RestoreMediaDir(string vaultDir, string targetDir)
    {
        if (!Directory.Exists(vaultDir))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(vaultDir, "*.vault"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }
            var bytes = File.ReadAllBytes(file);
            var plain = VaultCrypto.DecryptMedia(_vaultKey!, bytes);
            File.WriteAllBytes(Path.Combine(targetDir, name), plain);
        }
    }

    private void SyncPrivateMedia()
    {
        if (_vaultKey is null || _locked)
        {
            return;
        }

        Directory.CreateDirectory(_vaultImagesDir);
        Directory.CreateDirectory(_vaultFilesDir);
        SyncMediaDir(ImagesDir, _vaultImagesDir);
        SyncMediaDir(FilesDir, _vaultFilesDir);
    }

    private void SyncMediaDir(string sourceDir, string vaultDir)
    {
        if (!Directory.Exists(sourceDir))
        {
            return;
        }

        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            var name = Path.GetFileName(file);
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }
            var target = Path.Combine(vaultDir, name + ".vault");
            if (!File.Exists(target) ||
                File.GetLastWriteTimeUtc(file) > File.GetLastWriteTimeUtc(target))
            {
                var encrypted = VaultCrypto.EncryptMedia(_vaultKey!, File.ReadAllBytes(file));
                var temp = target + ".tmp";
                File.WriteAllBytes(temp, encrypted);
                File.Move(temp, target, true);
            }
            live.Add(name + ".vault");
        }

        foreach (var stale in Directory.EnumerateFiles(vaultDir, "*.vault"))
        {
            if (!live.Contains(Path.GetFileName(stale)))
            {
                File.Delete(stale);
            }
        }
    }

    private void ClearPrivateSession()
    {
        TryDeleteDirectory(_sessionDir);
    }

    private static void CopyDirectory(string source, string target)
    {
        if (!Directory.Exists(source))
        {
            return;
        }
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
        }
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
        catch
        {
            // ignored
        }
    }

    public static List<FolderInfo> CreateDefaultFolders()
    {
        return new List<FolderInfo>
        {
            new() { Id = "work", Name = "工作", Color = "#4C8DFF" },
            new() { Id = "life", Name = "生活", Color = "#34C759" },
            new() { Id = "study", Name = "学习", Color = "#FF9F0A" },
            new() { Id = "idea", Name = "灵感", Color = "#BF5AF2" },
        };
    }

    private static List<Note> CreateSeedNotes()
    {
        var now = DateTimeOffset.Now;
        return new List<Note>
        {
            new()
            {
                Id = "seed-welcome",
                Title = "欢迎使用备忘录 2.0",
                Color = "yellow",
                Category = "life",
                Pinned = true,
                CreatedAt = now.AddHours(-2).ToString("o"),
                UpdatedAt = now.AddHours(-1).ToString("o"),
                Tags = new[] { "欢迎", "使用说明" },
                Text = "这是一款参照华为/苹果/小米备忘录做的桌面备忘录。左边文件夹和笔记列表，右边编辑，输入即自动保存。",
                Html =
                    """
                    <div>这是一款参照华为、苹果、小米备忘录做的桌面备忘录，功能都在这一页里：</div>
                    <div><br></div>
                    <div>· 左边是文件夹、标签、智能文件夹和笔记列表，右边编辑，输入即自动保存</div>
                    <div>· 笔记颜色、文件夹、标签、置顶、搜索、最近删除、深色模式</div>
                    <div>· 待办清单、表格、链接、插入图片/音频/视频/文件、录音</div>
                    <div>· 语音输入、图片文字识别、手写涂鸦</div>
                    <div>· 备忘录密码锁定、导入导出 TXT/Markdown/HTML/Word/PDF/EML</div>
                    <div><br></div>
                    <div>试试底部的「语音」「识图」或「插入」吧。所有内容都只存在这台电脑上。</div>
                    """,
            },
            new()
            {
                Id = "seed-todo",
                Title = "本周待办",
                Color = "green",
                Category = "work",
                Pinned = false,
                CreatedAt = now.AddHours(-3).ToString("o"),
                UpdatedAt = now.AddHours(-2).ToString("o"),
                Tags = new[] { "待办" },
                Text = "这周要做的几件事：整理会议记录 提交周报 预约牙医",
                Html =
                    """
                    <div>这周要做的几件事：</div>
                    <div><br></div>
                    <div class="todo-item" data-checked="false"><span class="todo-box" contenteditable="false"></span><span class="todo-text">整理会议记录</span></div>
                    <div class="todo-item" data-checked="true"><span class="todo-box" contenteditable="false"></span><span class="todo-text">提交周报</span></div>
                    <div class="todo-item" data-checked="false"><span class="todo-box" contenteditable="false"></span><span class="todo-text">预约牙医</span></div>
                    <div><br></div>
                    <div>点一下小方框就能打勾。</div>
                    """,
            },
        };
    }
}

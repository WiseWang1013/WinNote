using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using WinNote.Models;

namespace WinNote.Services;

public sealed class SyncProgress
{
    public string Phase { get; set; } = "";
    public int Done { get; set; }
    public int Total { get; set; }
}

public sealed class SyncRunResult
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public int Uploaded { get; set; }
    public int Downloaded { get; set; }
    public int Deleted { get; set; }
    public int Skipped { get; set; }
    public string? Staging { get; set; }
}

public sealed class SyncService
{
    private static readonly string[] ScopeDirs = { "images", "files", "appearance", "vault-media" };
    private readonly string _root;
    private int _seq;

    public SyncService()
    {
        _root = AppContext.BaseDirectory;
        Directory.CreateDirectory(Path.Combine(_root, "sync", "credentials"));
        Directory.CreateDirectory(Path.Combine(_root, "sync", "accounts"));
        Directory.CreateDirectory(Path.Combine(_root, "sync", "staging"));
        Directory.CreateDirectory(Path.Combine(_root, "sync", "backup"));
    }

    public string SidecarPath
    {
        get
        {
            var extracted = Path.Combine(_root, "WinNote-Sync", "winnote-sync.exe");
            return File.Exists(extracted)
                ? extracted
                : Path.Combine(_root, "tools", "winnote-sync", "winnote-sync.exe");
        }
    }
    public bool SidecarExists => File.Exists(SidecarPath);
    public string StagingRoot => Path.Combine(_root, "sync", "staging");
    private string ConfigPath => Path.Combine(_root, "sync", "config.json");

    public SyncProfileConfig GetProfile(string profileId)
    {
        var document = LoadConfig();
        var profile = document.Profiles.FirstOrDefault(p => p.ProfileId == profileId);
        if (profile is null)
        {
            profile = new SyncProfileConfig
            {
                ProfileId = profileId,
                SyncId = profileId,
            };
            document.Profiles.Add(profile);
            SaveConfig(document);
        }
        return profile;
    }

    public SyncProfileConfig SaveProfile(string profileId, string? backend, string? remote, string? username)
    {
        var document = LoadConfig();
        var profile = document.Profiles.FirstOrDefault(p => p.ProfileId == profileId);
        if (profile is null)
        {
            profile = new SyncProfileConfig { ProfileId = profileId, SyncId = profileId };
            document.Profiles.Add(profile);
        }
        profile.Backend = string.IsNullOrWhiteSpace(backend) ? "webdav" : backend.Trim();
        profile.Remote = remote?.Trim() ?? "";
        profile.Username = username?.Trim() ?? "";
        profile.Enabled = !string.IsNullOrWhiteSpace(profile.Remote);
        if (string.IsNullOrWhiteSpace(profile.SyncId))
        {
            profile.SyncId = profileId;
        }
        SaveConfig(document);
        return profile;
    }

    public bool HasPassword(string profileId) => File.Exists(CredentialPath(profileId));

    public IReadOnlyList<SyncAccount> ListAccounts() => LoadConfig().Accounts;

    public SyncAccount? GetAccount(string id) => LoadConfig().Accounts.FirstOrDefault(a => a.Id == id);

    public SyncAccount AddCloudAccount(CloudProvider provider, CloudLoginResult result)
    {
        var document = LoadConfig();
        var account = new SyncAccount
        {
            Id = "a_" + Guid.NewGuid().ToString("N")[..10],
            Provider = provider.Id,
            Kind = "cloud",
            DisplayName = provider.Name,
            Bound = true,
            CreatedAt = DateTimeOffset.Now.ToString("o"),
        };
        document.Accounts.Add(account);
        SaveConfig(document);

        var secret = JsonSerializer.Serialize(new
        {
            provider = provider.Id,
            cookies = result.CookiesJson,
            localStorage = result.LocalStorageJson,
            capturedAt = result.CapturedAt,
        });
        SaveAccountSecret(account.Id, secret);
        Log("account added " + account.Id + " provider=" + provider.Id + " cookies=" + result.CookiesJson.Length);
        return account;
    }

    public SyncAccount AddManualAccount(
        string kind, string backend, string remote, string username, string password)
    {
        var document = LoadConfig();
        var account = new SyncAccount
        {
            Id = "a_" + Guid.NewGuid().ToString("N")[..10],
            Provider = kind,
            Kind = kind,
            DisplayName = kind == "folder" ? "同步文件夹" : "WebDAV",
            Backend = backend,
            Remote = remote,
            Username = username,
            Bound = true,
            CreatedAt = DateTimeOffset.Now.ToString("o"),
        };
        document.Accounts.Add(account);
        SaveConfig(document);
        SaveAccountSecret(account.Id, JsonSerializer.Serialize(new { password }));
        return account;
    }

    public string LoadAccountPassword(string id)
    {
        var raw = LoadAccountSecret(id);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "";
        }
        try
        {
            using var document = JsonDocument.Parse(raw);
            return document.RootElement.TryGetProperty("password", out var value)
                ? value.GetString() ?? ""
                : "";
        }
        catch
        {
            return "";
        }
    }

    public Task<SyncRunResult> PushAccountAsync(
        SyncAccount account, string dataDir, string password, CancellationToken cancellationToken)
    {
        var request = new
        {
            id = NextId(),
            cmd = "push",
            backend = account.Backend,
            remote = account.Remote,
            username = account.Username,
            password,
            local = dataDir,
        };
        return RunAsync(request, null, cancellationToken);
    }

    public Task<SyncRunResult> PullAccountAsync(
        SyncAccount account, string stagingDir, string password, CancellationToken cancellationToken)
    {
        var request = new
        {
            id = NextId(),
            cmd = "pull",
            backend = account.Backend,
            remote = account.Remote,
            username = account.Username,
            password,
            staging = stagingDir,
        };
        return RunAsync(request, null, cancellationToken);
    }

    public void RemoveAccount(string id)
    {
        var document = LoadConfig();
        var removed = document.Accounts.RemoveAll(account => account.Id == id);
        SaveConfig(document);
        TryDelete(AccountSecretPath(id));
        Log("account removed " + id + " count=" + removed);
    }

    public string LoadAccountSecret(string id)
    {
        var path = AccountSecretPath(id);
        if (!File.Exists(path))
        {
            return "";
        }
        try
        {
            return Encoding.UTF8.GetString(Dpapi.Unprotect(File.ReadAllBytes(path)));
        }
        catch
        {
            return "";
        }
    }

    private void SaveAccountSecret(string accountId, string secret)
    {
        File.WriteAllBytes(AccountSecretPath(accountId), Dpapi.Protect(Encoding.UTF8.GetBytes(secret)));
    }

    private string AccountSecretPath(string accountId)
        => Path.Combine(_root, "sync", "accounts", Sanitize(accountId) + ".bin");

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // ignored
        }
    }

    public void SavePassword(string profileId, string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return;
        }
        var bytes = Encoding.UTF8.GetBytes(password);
        var protectedBytes = Dpapi.Protect(bytes);
        File.WriteAllBytes(CredentialPath(profileId), protectedBytes);
    }

    public string LoadPassword(string profileId)
    {
        var path = CredentialPath(profileId);
        if (!File.Exists(path))
        {
            return "";
        }
        try
        {
            return Encoding.UTF8.GetString(Dpapi.Unprotect(File.ReadAllBytes(path)));
        }
        catch
        {
            return "";
        }
    }

    public Task<SyncRunResult> TestAsync(SyncProfileConfig profile, string? password, CancellationToken cancellationToken)
    {
        var request = new
        {
            id = NextId(),
            cmd = "test",
            backend = profile.Backend,
            remote = profile.Remote,
            username = profile.Username,
            password = ResolvePassword(profile.ProfileId, password),
        };
        return RunAsync(request, null, cancellationToken);
    }

    public Task<SyncRunResult> PushAsync(SyncProfileConfig profile, string dataDir, string? password, CancellationToken cancellationToken)
    {
        var request = new
        {
            id = NextId(),
            cmd = "push",
            backend = profile.Backend,
            remote = profile.Remote,
            username = profile.Username,
            password = ResolvePassword(profile.ProfileId, password),
            local = dataDir,
        };
        return RunAsync(request, null, cancellationToken);
    }

    public Task<SyncRunResult> PullAsync(SyncProfileConfig profile, string stagingDir, string? password, CancellationToken cancellationToken)
    {
        var request = new
        {
            id = NextId(),
            cmd = "pull",
            backend = profile.Backend,
            remote = profile.Remote,
            username = profile.Username,
            password = ResolvePassword(profile.ProfileId, password),
            staging = stagingDir,
        };
        return RunAsync(request, null, cancellationToken);
    }

    public string StagingDir(string syncId) => Path.Combine(StagingRoot, Sanitize(syncId));

    public (int copied, int removed) ApplyPull(string dataDir, string stagingDir)
    {
        var notes = Path.Combine(stagingDir, "notes.json");
        if (!File.Exists(notes))
        {
            throw new InvalidOperationException("云端快照缺少 notes.json。");
        }
        using (JsonDocument.Parse(File.ReadAllText(notes, Encoding.UTF8)))
        {
            // 只校验能解析，vault 信封也是 JSON
        }

        var local = EnumerateScope(dataDir);
        var staged = EnumerateScope(stagingDir);

        var backup = Path.Combine(_root, "sync", "backup", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        CopyScope(dataDir, backup);

        var removed = 0;
        foreach (var rel in local.Keys)
        {
            if (staged.ContainsKey(rel))
            {
                continue;
            }
            File.Delete(local[rel]);
            removed++;
        }

        var copied = 0;
        foreach (var pair in staged)
        {
            var dst = Path.Combine(dataDir, pair.Key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(pair.Value, dst, true);
            copied++;
        }
        return (copied, removed);
    }

    private async Task<SyncRunResult> RunAsync(object request, Action<SyncProgress>? progress, CancellationToken cancellationToken)
    {
        if (!SidecarExists)
        {
            return new SyncRunResult { Ok = false, Error = "同步组件缺失：tools\\winnote-sync\\winnote-sync.exe" };
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = SidecarPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        using var process = Process.Start(startInfo)
                            ?? throw new InvalidOperationException("无法启动同步组件。");
        var payload = JsonSerializer.Serialize(request);
        await process.StandardInput.WriteLineAsync(payload);
        await process.StandardInput.FlushAsync();
        process.StandardInput.Close();

        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var result = new SyncRunResult();
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                break;
            }
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.TryGetProperty("event", out var evt) && evt.GetString() == "progress")
            {
                progress?.Invoke(new SyncProgress
                {
                    Phase = root.TryGetProperty("phase", out var phase) ? phase.GetString() ?? "" : "",
                    Done = root.TryGetProperty("done", out var done) ? done.GetInt32() : 0,
                    Total = root.TryGetProperty("total", out var total) ? total.GetInt32() : 0,
                });
                continue;
            }
            result.Ok = root.TryGetProperty("ok", out var ok) && ok.GetBoolean();
            if (root.TryGetProperty("error", out var error))
            {
                result.Error = error.GetString();
            }
            if (root.TryGetProperty("uploaded", out var uploaded)) result.Uploaded = uploaded.GetInt32();
            if (root.TryGetProperty("downloaded", out var downloaded)) result.Downloaded = downloaded.GetInt32();
            if (root.TryGetProperty("deleted", out var deleted)) result.Deleted = deleted.GetInt32();
            if (root.TryGetProperty("skipped", out var skipped)) result.Skipped = skipped.GetInt32();
            if (root.TryGetProperty("staging", out var staging)) result.Staging = staging.GetString();
        }
        await process.WaitForExitAsync(cancellationToken);
        var stderr = (await errorTask).Trim();
        if (!result.Ok && string.IsNullOrWhiteSpace(result.Error))
        {
            result.Error = stderr.Length > 0 ? stderr : $"同步组件退出码 {process.ExitCode}";
        }
        return result;
    }

    private string ResolvePassword(string profileId, string? password)
    {
        if (!string.IsNullOrEmpty(password))
        {
            SavePassword(profileId, password);
            return password;
        }
        return LoadPassword(profileId);
    }

    private int NextId() => Interlocked.Increment(ref _seq);

    private string CredentialPath(string profileId)
        => Path.Combine(_root, "sync", "credentials", Sanitize(profileId) + ".bin");

    private static string Sanitize(string value)
    {
        var chars = value.Where(ch => !Path.GetInvalidFileNameChars().Contains(ch)).ToArray();
        var result = new string(chars).Trim();
        return string.IsNullOrEmpty(result) ? "default" : result;
    }

    private SyncConfigDocument LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                return JsonSerializer.Deserialize<SyncConfigDocument>(
                           File.ReadAllText(ConfigPath, Encoding.UTF8),
                           JsonDefaults.Options)
                       ?? new SyncConfigDocument();
            }
        }
        catch
        {
            // ignored
        }
        return new SyncConfigDocument();
    }

    private void SaveConfig(SyncConfigDocument document)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        var json = JsonSerializer.Serialize(document, JsonDefaults.Options);
        var temp = ConfigPath + ".tmp";
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        File.Move(temp, ConfigPath, true);
        Log("config saved accounts=" + document.Accounts.Count + " profiles=" + document.Profiles.Count);
    }

    private static void Log(string message)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(AppContext.BaseDirectory, "sync.log"),
                DateTime.Now.ToString("HH:mm:ss") + " " + message + Environment.NewLine);
        }
        catch
        {
            // ignored
        }
    }

    private static Dictionary<string, string> EnumerateScope(string root)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var notes = Path.Combine(root, "notes.json");
        if (File.Exists(notes))
        {
            dict["notes.json"] = notes;
        }
        foreach (var dir in ScopeDirs)
        {
            var baseDir = Path.Combine(root, dir);
            if (!Directory.Exists(baseDir))
            {
                continue;
            }
            foreach (var file in Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                dict[rel] = file;
            }
        }
        return dict;
    }

    private static void CopyScope(string sourceRoot, string targetRoot)
    {
        foreach (var pair in EnumerateScope(sourceRoot))
        {
            var dst = Path.Combine(targetRoot, pair.Key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(pair.Value, dst, true);
        }
    }

    private static class Dpapi
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(
            ref DataBlob pDataIn, string? szDataDescr, IntPtr pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DataBlob pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(
            ref DataBlob pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DataBlob pDataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static byte[] Protect(byte[] data) => Convert(data, protect: true);
        public static byte[] Unprotect(byte[] data) => Convert(data, protect: false);

        private static byte[] Convert(byte[] data, bool protect)
        {
            var input = new DataBlob
            {
                cbData = data.Length,
                pbData = Marshal.AllocHGlobal(data.Length),
            };
            Marshal.Copy(data, 0, input.pbData, data.Length);
            var output = new DataBlob();
            try
            {
                var ok = protect
                    ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x1, ref output)
                    : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x1, ref output);
                if (!ok)
                {
                    throw new InvalidOperationException("DPAPI 操作失败。");
                }
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(input.pbData);
                if (output.pbData != IntPtr.Zero)
                {
                    LocalFree(output.pbData);
                }
            }
        }
    }
}

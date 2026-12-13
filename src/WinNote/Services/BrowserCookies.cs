using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace WinNote.Services;

public sealed class BrowserCookie
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string Domain { get; set; } = "";
    public string Path { get; set; } = "/";
    public bool Secure { get; set; }
    public bool HttpOnly { get; set; }
}

/// <summary>
/// 从系统默认浏览器（Edge / Chrome / Firefox）读取指定域名的登录 Cookie。
/// Chromium 用 DPAPI + AES-GCM 解 v10/v11；Firefox 是明文 SQLite。
/// </summary>
public static class BrowserCookies
{
    public static string DefaultBrowserId()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            var progId = key?.GetValue("ProgId")?.ToString() ?? "";
            if (progId.Contains("Firefox", StringComparison.OrdinalIgnoreCase)) return "firefox";
            if (progId.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return "chrome";
            if (progId.Contains("Edge", StringComparison.OrdinalIgnoreCase)) return "edge";
        }
        catch
        {
            // ignored
        }
        return "edge";
    }

    public static string DefaultBrowserName(string id) => id switch
    {
        "firefox" => "Firefox",
        "chrome" => "Chrome",
        _ => "Edge",
    };

    public static string RequiredCookie(string providerId) => providerId switch
    {
        "lanzou" => "phpdisk_info",
        "quark" => "__puus",
        "onedrive" => "MSPAuth",
        _ => "",
    };

    /// <summary>
    /// 登录成功后才会出现的会话 Cookie。用于内置登录窗口的自动检测：
    /// 网页里出现其中任意一个，就认为登录完成。没有列出的网盘走 localStorage 里的 token 判断。
    /// </summary>
    public static string[] LoginCookieNames(string providerId) => providerId switch
    {
        // 蓝奏云个人盘要同时有 ylogin + phpdisk_info（对照 YunX 的 requiredKeys）
        "lanzou" => new[] { "ylogin", "phpdisk_info" },
        "quark" => new[] { "buser-u" },
        "onedrive" => new[] { "MSPAuth", "RPSSecAuth" },
        _ => Array.Empty<string>(),
    };

    public static string[] Domains(string providerId) => providerId switch
    {
        "lanzou" => new[] { "woozooo.com", "lanzou.com" },
        "pan123" => new[] { "123pan.com" },
        "aliyun" => new[] { "alipan.com", "aliyundrive.com", "aliyun.com" },
        "quark" => new[] { "quark.cn" },
        "onedrive" => new[] { "live.com", "microsoft.com", "onedrive.com" },
        _ => Array.Empty<string>(),
    };

    public static bool IsLocked(string browserId)
    {
        try
        {
            foreach (var db in CookieDbPaths(browserId))
            {
                if (!File.Exists(db))
                {
                    continue;
                }
                using var stream = new FileStream(
                    db, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return false;
            }
        }
        catch
        {
            return true;
        }
        return false;
    }

    private static IEnumerable<string> CookieDbPaths(string browserId)
    {
        if (browserId == "firefox")
        {
            foreach (var db in FirefoxCookieDbs())
            {
                yield return db;
            }
            yield break;
        }
        var roots = browserId == "chrome" ? ChromeRoots() : EdgeRoots();
        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }
            foreach (var profile in Directory.EnumerateDirectories(root))
            {
                var db = Path.Combine(profile, "Network", "Cookies");
                if (!File.Exists(db))
                {
                    db = Path.Combine(profile, "Cookies");
                }
                if (File.Exists(db))
                {
                    yield return db;
                }
            }
        }
    }

    public static List<BrowserCookie> Read(string browserId, string[] domains)
    {
        var result = new List<BrowserCookie>();
        if (browserId == "firefox")
        {
            foreach (var db in FirefoxCookieDbs())
            {
                ReadSqlite(db, null, domains, result);
            }
            return result;
        }

        var roots = browserId == "chrome" ? ChromeRoots() : EdgeRoots();
        foreach (var root in roots)
        {
            var key = ReadChromiumKey(root);
            if (key is null)
            {
                continue;
            }
            foreach (var profile in Directory.EnumerateDirectories(root))
            {
                var db = Path.Combine(profile, "Network", "Cookies");
                if (!File.Exists(db))
                {
                    db = Path.Combine(profile, "Cookies");
                }
                if (File.Exists(db))
                {
                    ReadSqlite(db, key, domains, result);
                }
            }
        }
        return result;
    }

    private static IEnumerable<string> EdgeRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "Microsoft", "Edge", "User Data");
    }

    private static IEnumerable<string> ChromeRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "Google", "Chrome", "User Data");
    }

    private static IEnumerable<string> FirefoxCookieDbs()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var profiles = Path.Combine(roaming, "Mozilla", "Firefox", "Profiles");
        if (!Directory.Exists(profiles))
        {
            yield break;
        }
        foreach (var dir in Directory.EnumerateDirectories(profiles))
        {
            var db = Path.Combine(dir, "cookies.sqlite");
            if (File.Exists(db))
            {
                yield return db;
            }
        }
    }

    private static byte[]? ReadChromiumKey(string userDataRoot)
    {
        try
        {
            var localState = Path.Combine(userDataRoot, "Local State");
            if (!File.Exists(localState))
            {
                return null;
            }
            using var document = JsonDocument.Parse(File.ReadAllText(localState));
            var encoded = document.RootElement.GetProperty("os_crypt").GetProperty("encrypted_key").GetString();
            if (string.IsNullOrEmpty(encoded))
            {
                return null;
            }
            var blob = Convert.FromBase64String(encoded);
            if (blob.Length <= 5 || Encoding.ASCII.GetString(blob, 0, 5) != "DPAPI")
            {
                return null;
            }
            return Dpapi.Unprotect(blob[5..]);
        }
        catch
        {
            return null;
        }
    }

    private static void ReadSqlite(string dbPath, byte[]? key, string[] domains, List<BrowserCookie> output)
    {
        var temp = Path.Combine(Path.GetTempPath(), "winnote-cookie-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            CopyLocked(dbPath, temp);
            if (!File.Exists(temp))
            {
                return;
            }
            CopyLocked(dbPath + "-wal", temp + "-wal");
            CopyLocked(dbPath + "-shm", temp + "-shm");
            Sqlite.ReadCookies(temp, key, domains, output);
        }
        catch
        {
            // ignored
        }
        finally
        {
            TryDelete(temp);
            TryDelete(temp + "-wal");
            TryDelete(temp + "-shm");
        }
    }

    /// <summary>
    /// 浏览器运行时 Cookies 会被独占打开，普通复制会失败；
    /// 用 FileShare.ReadWrite 把数据库（连同 WAL）复制到临时目录再读。
    /// </summary>
    private static void CopyLocked(string source, string destination)
    {
        try
        {
            if (!File.Exists(source))
            {
                return;
            }
            using var input = new FileStream(
                source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = new FileStream(
                destination, FileMode.Create, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
        catch
        {
            TryDelete(destination);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // ignored
        }
    }

    private static class Sqlite
    {
        private const int SqliteOk = 0;
        private const int SqliteRow = 100;
        private const int SqliteDone = 101;
        private const int OpenReadOnly = 1;

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nBytes, out IntPtr stmt, IntPtr tail);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_text(IntPtr stmt, int column);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int column);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_column_bytes(IntPtr stmt, int column);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close(IntPtr db);

        public static void ReadCookies(string dbPath, byte[]? key, string[] domains, List<BrowserCookie> output)
        {
            if (sqlite3_open_v2(Utf8(dbPath), out var db, OpenReadOnly, IntPtr.Zero) != SqliteOk)
            {
                return;
            }
            try
            {
                var sql = Utf8("SELECT host_key,name,value,encrypted_value FROM cookies");
                if (sqlite3_prepare_v2(db, sql, -1, out var statement, IntPtr.Zero) != SqliteOk)
                {
                    return;
                }
                try
                {
                    while (sqlite3_step(statement) == SqliteRow)
                    {
                        var host = ColumnText(statement, 0);
                        if (!domains.Any(d => host.Contains(d, StringComparison.OrdinalIgnoreCase)))
                        {
                            continue;
                        }
                        var name = ColumnText(statement, 1);
                        var value = ColumnText(statement, 2);
                        var encrypted = ColumnBlob(statement, 3);
                        if (string.IsNullOrEmpty(value) && encrypted.Length > 0)
                        {
                            value = Decrypt(encrypted, key);
                        }
                        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(value))
                        {
                            continue;
                        }
                        output.Add(new BrowserCookie
                        {
                            Name = name,
                            Value = value,
                            Domain = host,
                        });
                    }
                }
                finally
                {
                    sqlite3_finalize(statement);
                }
            }
            finally
            {
                sqlite3_close(db);
            }
        }

        private static string ColumnText(IntPtr statement, int column)
        {
            var ptr = sqlite3_column_text(statement, column);
            return ptr == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(ptr) ?? "";
        }

        private static byte[] ColumnBlob(IntPtr statement, int column)
        {
            var ptr = sqlite3_column_blob(statement, column);
            var length = sqlite3_column_bytes(statement, column);
            if (ptr == IntPtr.Zero || length <= 0)
            {
                return Array.Empty<byte>();
            }
            var buffer = new byte[length];
            Marshal.Copy(ptr, buffer, 0, length);
            return buffer;
        }

        private static string Decrypt(byte[] blob, byte[]? key)
        {
            if (key is null || blob.Length < 20)
            {
                return "";
            }
            var version = Encoding.ASCII.GetString(blob, 0, 3);
            if (version is not ("v10" or "v11"))
            {
                return "";
            }
            try
            {
                var nonce = blob[3..15];
                var tag = blob[^16..];
                var cipher = blob[15..^16];
                var plain = new byte[cipher.Length];
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, cipher, tag, plain);
                return Encoding.UTF8.GetString(plain);
            }
            catch
            {
                return "";
            }
        }

        private static byte[] Utf8(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            var buffer = new byte[bytes.Length + 1];
            Buffer.BlockCopy(bytes, 0, buffer, 0, bytes.Length);
            return buffer;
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
        private static extern bool CryptUnprotectData(
            ref DataBlob pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DataBlob pDataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static byte[] Unprotect(byte[] data)
        {
            var input = new DataBlob { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
            Marshal.Copy(data, 0, input.pbData, data.Length);
            var output = new DataBlob();
            try
            {
                if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x1, ref output))
                {
                    throw new InvalidOperationException("DPAPI 解密失败。");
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

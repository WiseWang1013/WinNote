using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinNote.Services;

public sealed class LanzouResult
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public int Uploaded { get; set; }
    public string? FileId { get; set; }
}

/// <summary>
/// 蓝奏云个人盘适配器，流程对照 YunX-Desktop 的 LanzouApi：
/// 1) 登录 Cookie 必须同时有 ylogin + phpdisk_info；
/// 2) 用这份 Cookie GET mydisk.php?item=files，从页面里取出 uid / vei（会话绑定）；
/// 3) 之后的 doupload.php / html5up.php 都带 ?uid=&amp;vei=，并带 Referer / Origin / X-Requested-With。
/// 只带 phpdisk_info 不带 uid/vei 的旧写法会被服务器当成未登录。
/// </summary>
public static class LanzouCloudClient
{
    private const string DouploadUrl = "https://pc.woozooo.com/doupload.php";
    private const string Html5UpUrl = "https://pc.woozooo.com/html5up.php";
    private const string MyDiskUrl = "https://pc.woozooo.com/mydisk.php";
    private const string MyDiskFilesUrl = "https://pc.woozooo.com/mydisk.php?item=files&action=index";
    private const string Origin = "https://pc.woozooo.com";
    private const string RootFolderId = "-1";
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public sealed class Session
    {
        public HttpClient Http { get; init; } = null!;
        public string Uid { get; init; } = "";
        public string Vei { get; init; } = "";
    }

    public static string CookieHeader(string cookiesJson)
    {
        if (string.IsNullOrWhiteSpace(cookiesJson))
        {
            return "";
        }
        try
        {
            using var document = JsonDocument.Parse(cookiesJson);
            var parts = new List<string>();
            foreach (var cookie in document.RootElement.EnumerateArray())
            {
                var name = cookie.TryGetProperty("name", out var n) ? n.GetString() : null;
                var value = cookie.TryGetProperty("value", out var v) ? v.GetString() : null;
                var domain = cookie.TryGetProperty("domain", out var d) ? d.GetString() ?? "" : "";
                if (string.IsNullOrEmpty(name) || value is null)
                {
                    continue;
                }
                if (domain.Length > 0
                    && !domain.Contains("woozooo", StringComparison.OrdinalIgnoreCase)
                    && !domain.Contains("lanzou", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                parts.Add(name + "=" + value);
            }
            return string.Join("; ", parts.Distinct());
        }
        catch
        {
            return "";
        }
    }

    /// <summary>校验 Cookie：能不能拿到 uid/vei。拿不到就是没登录或已过期。</summary>
    public static async Task<LanzouResult> TestAsync(string cookieHeader, CancellationToken cancellationToken)
    {
        try
        {
            var session = await OpenSessionAsync(cookieHeader, cancellationToken);
            if (session is null)
            {
                return new LanzouResult
                {
                    Ok = false,
                    Error = "蓝奏云登录态无效：Cookie 需要同时包含 ylogin 和 phpdisk_info，并且能通过 mydisk.php 校验。",
                };
            }
            session.Http.Dispose();
            return new LanzouResult { Ok = true };
        }
        catch (Exception ex)
        {
            Log("test error " + ex);
            return new LanzouResult { Ok = false, Error = ex.Message };
        }
    }

    /// <summary>
    /// 建立登录会话：把 Cookie 灌进 CookieContainer，GET mydisk.php 文件页，
    /// 从页面 JS 里提取 uid / vei。这一步也顺带拿到 PHPSESSID，vei 与它绑定。
    /// </summary>
    private static async Task<Session?> OpenSessionAsync(string cookieHeader, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(cookieHeader))
        {
            return null;
        }
        if (!cookieHeader.Contains("ylogin", StringComparison.OrdinalIgnoreCase) ||
            !cookieHeader.Contains("phpdisk_info", StringComparison.OrdinalIgnoreCase))
        {
            Log("session missing ylogin/phpdisk_info");
            return null;
        }

        var handler = new HttpClientHandler
        {
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
        };
        foreach (var part in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = part.IndexOf('=');
            if (index <= 0)
            {
                continue;
            }
            var name = part[..index].Trim();
            var value = part[(index + 1)..].Trim();
            if (name.Length == 0 || value.Length == 0)
            {
                continue;
            }
            try
            {
                handler.CookieContainer.Add(new Uri(Origin), new Cookie(name, value));
            }
            catch
            {
                // 个别 Cookie 名带特殊字符，忽略
            }
        }

        var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);

        using var response = await http.GetAsync(MyDiskFilesUrl, cancellationToken);
        var html = await response.Content.ReadAsStringAsync(cancellationToken);
        Log("mydisk status=" + (int)response.StatusCode + " len=" + html.Length);
        if (!response.IsSuccessStatusCode)
        {
            http.Dispose();
            return null;
        }

        var uid = Regex.Match(html, "uid['\"]?\\s*[=:]\\s*['\"]?(\\d{1,20})").Groups[1].Value;
        var vei = Regex.Match(html, "vei['\"]?\\s*[=:]\\s*['\"]?([A-Za-z0-9_\\-+/=]{1,256})").Groups[1].Value;
        Log("mydisk uid=" + (uid.Length > 0) + " vei=" + (vei.Length > 0));
        if (uid.Length == 0 || vei.Length == 0)
        {
            http.Dispose();
            return null;
        }
        return new Session { Http = http, Uid = uid, Vei = vei };
    }

    public static async Task<LanzouResult> UploadAsync(
        string cookieHeader, string zipPath, string remoteName, CancellationToken cancellationToken)
    {
        Session? session = null;
        try
        {
            session = await OpenSessionAsync(cookieHeader, cancellationToken);
            if (session is null)
            {
                return new LanzouResult
                {
                    Ok = false,
                    Error = "蓝奏云登录态无效：需要同时有 ylogin 和 phpdisk_info，并且 mydisk.php 能拿到 uid/vei。请重新登录蓝奏云。",
                };
            }

            var zipSize = new FileInfo(zipPath).Length;
            if (zipSize > 100L * 1024 * 1024)
            {
                return new LanzouResult
                {
                    Ok = false,
                    Error = $"数据压缩后约 {zipSize / 1024 / 1024} MB，超过蓝奏云免费账号 100 MB 单文件限制。",
                };
            }

            var existing = await ListRootAsync(session, cancellationToken);
            foreach (var file in existing.Where(file => string.Equals(file.name, remoteName, StringComparison.OrdinalIgnoreCase)))
            {
                await DeleteAsync(session, file.id, cancellationToken);
            }

            using var content = new MultipartFormDataContent();
            content.Add(new StringContent("1"), "task");
            content.Add(new StringContent("2"), "vie");
            content.Add(new StringContent("2"), "ve");
            content.Add(new StringContent("WU_FILE_0"), "id");
            content.Add(new StringContent(RootFolderId), "folder_id_bb_n");
            content.Add(new StringContent(remoteName), "name");
            await using var fileStream = File.OpenRead(zipPath);
            var fileContent = new StreamContent(fileStream);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Add(fileContent, "upload_file", remoteName);

            using var request = new HttpRequestMessage(
                HttpMethod.Post, $"{Html5UpUrl}?uid={session.Uid}&vei={session.Vei}")
            {
                Content = content,
            };
            AddBrowserHeaders(request);

            using var response = await session.Http.SendAsync(request, cancellationToken);
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            Log("upload name=" + remoteName + " size=" + zipSize + " status=" + (int)response.StatusCode +
                " body=" + Truncate(text, 600));

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(text);
            }
            catch
            {
                return new LanzouResult
                {
                    Ok = false,
                    Error = "蓝奏云上传接口返回的不是 JSON：" + Truncate(StripHtml(text), 200),
                };
            }

            using (document)
            {
                var zt = ReadZt(document.RootElement);
                if (zt != 1)
                {
                    return new LanzouResult { Ok = false, Error = "蓝奏云上传失败（zt=" + zt + "）：" + Truncate(text, 300) };
                }
            }

            // 接口说成功不代表真的进网盘了，再列一次根目录确认
            var confirmed = false;
            try
            {
                var after = await ListRootAsync(session, cancellationToken);
                confirmed = after.Any(file => string.Equals(file.name, remoteName, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                Log("verify failed " + ex.Message);
            }
            if (!confirmed)
            {
                return new LanzouResult
                {
                    Ok = false,
                    Error = "蓝奏云返回上传成功，但根目录列表里没有 " + remoteName + "。",
                };
            }

            return new LanzouResult { Ok = true, Uploaded = 1 };
        }
        catch (Exception ex)
        {
            Log("upload error " + ex);
            return new LanzouResult { Ok = false, Error = ex.Message };
        }
        finally
        {
            session?.Http.Dispose();
        }
    }

    private static async Task<List<(string id, string name)>> ListRootAsync(Session session, CancellationToken cancellationToken)
    {
        var root = await PostDouploadAsync(session, new Dictionary<string, string>
        {
            ["task"] = "47",
            ["folder_id"] = RootFolderId,
        }, cancellationToken);
        var zt = ReadZt(root);
        if (zt != 1 && zt != 2)
        {
            throw new InvalidOperationException("蓝奏云列表失败（zt=" + zt + "）：" + Truncate(root.GetRawText(), 200));
        }

        var files = new List<(string id, string name)>();
        if (root.TryGetProperty("text", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                var id = ReadString(item, "id");
                var name = ReadString(item, "name_all");
                if (name.Length == 0)
                {
                    name = ReadString(item, "name");
                }
                if (id.Length > 0 && name.Length > 0)
                {
                    files.Add((id, name));
                }
            }
        }
        Log("list count=" + files.Count);
        return files;
    }

    private static async Task DeleteAsync(Session session, string fileId, CancellationToken cancellationToken)
    {
        var result = await PostDouploadAsync(session, new Dictionary<string, string>
        {
            ["task"] = "6",
            ["file_id"] = fileId,
        }, cancellationToken);
        Log("delete " + fileId + " zt=" + ReadZt(result));
    }

    private static async Task<JsonElement> PostDouploadAsync(
        Session session, Dictionary<string, string> fields, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"{DouploadUrl}?uid={session.Uid}&vei={session.Vei}")
        {
            Content = new FormUrlEncodedContent(fields),
        };
        AddBrowserHeaders(request);

        using var response = await session.Http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        Log("doupload task=" + (fields.TryGetValue("task", out var t) ? t : "?") +
            " status=" + (int)response.StatusCode + " body=" + Truncate(text));
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch
        {
            throw new InvalidOperationException("蓝奏云返回的不是 JSON：" + Truncate(StripHtml(text), 200));
        }
    }

    private static void AddBrowserHeaders(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Referer", MyDiskUrl);
        request.Headers.TryAddWithoutValidation("Origin", Origin);
        request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
    }

    public static void BuildDataZip(string dataDir, string zipPath)
    {
        var directory = Path.GetDirectoryName(zipPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        if (File.Exists(zipPath))
        {
            File.Delete(zipPath);
        }

        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        void Add(string full, string relative)
        {
            if (!File.Exists(full))
            {
                return;
            }
            archive.CreateEntryFromFile(full, relative.Replace('\\', '/'), CompressionLevel.Fastest);
        }

        Add(Path.Combine(dataDir, "notes.json"), "notes.json");
        foreach (var dir in new[] { "images", "files", "appearance", "vault-media" })
        {
            var baseDir = Path.Combine(dataDir, dir);
            if (!Directory.Exists(baseDir))
            {
                continue;
            }
            foreach (var file in Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories))
            {
                Add(file, Path.GetRelativePath(dataDir, file));
            }
        }
    }

    private static int ReadZt(JsonElement root)
    {
        if (!root.TryGetProperty("zt", out var zt))
        {
            return 0;
        }
        if (zt.ValueKind == JsonValueKind.Number && zt.TryGetInt32(out var number))
        {
            return number;
        }
        if (zt.ValueKind == JsonValueKind.String && int.TryParse(zt.GetString(), out var parsed))
        {
            return parsed;
        }
        return 0;
    }

    private static string ReadString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return "";
        }
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            _ => "",
        };
    }

    private static void Log(string message)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(AppContext.BaseDirectory, "lanzou.log"),
                DateTime.Now.ToString("HH:mm:ss") + " " + message + Environment.NewLine);
        }
        catch
        {
            // ignored
        }
    }

    private static string StripHtml(string value)
    {
        var text = Regex.Replace(value, "<[^>]+>", " ");
        text = Regex.Replace(text, "\\s+", " ").Trim();
        return text.Length <= 200 ? text : text[..200] + "…";
    }

    private static string Truncate(string value, int max = 200)
        => value.Length <= max ? value : value[..max] + "…";
}

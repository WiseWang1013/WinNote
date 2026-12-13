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
    public int Downloaded { get; set; }
    public string? FileId { get; set; }
}

/// <summary>
/// 蓝奏云个人盘适配器，流程对照 YunX-Desktop 的 LanzouApi：
/// 1) 登录 Cookie 必须同时有 ylogin + phpdisk_info；
/// 2) GET mydisk.php?item=files 取出 uid / vei（会话绑定，PHPSESSID 也在同一个 CookieContainer 里）；
/// 3) doupload.php / html5up.php 全部带 ?uid=&amp;vei= 和 Referer / Origin / X-Requested-With；
/// 4) 文件统一放在云端的「WinNote」文件夹里：没有就 task=2 建，列表用 task=5（分页），
///    task=47 列的是文件夹不是文件；
/// 5) 下载：task=22 生成该文件的分享链接，再走分享页 → ajaxm.php downprocess → 直链。
/// </summary>
public static class LanzouCloudClient
{
    private const string DouploadUrl = "https://pc.woozooo.com/doupload.php";
    private const string Html5UpUrl = "https://pc.woozooo.com/html5up.php";
    private const string MyDiskUrl = "https://pc.woozooo.com/mydisk.php";
    private const string MyDiskFilesUrl = "https://pc.woozooo.com/mydisk.php?item=files&action=index";
    private const string Origin = "https://pc.woozooo.com";
    private const string RootFolderId = "-1";
    private const string RemoteFolderName = "WinNote";
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public sealed class Session
    {
        public HttpClient Http { get; init; } = null!;
        public CookieContainer Cookies { get; init; } = null!;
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
        Session? session = null;
        try
        {
            session = await OpenSessionAsync(cookieHeader, cancellationToken);
            return session is null
                ? new LanzouResult
                {
                    Ok = false,
                    Error = "蓝奏云登录态无效：Cookie 需要同时包含 ylogin 和 phpdisk_info，并且能通过 mydisk.php 校验。",
                }
                : new LanzouResult { Ok = true };
        }
        catch (Exception ex)
        {
            Log("test error " + ex);
            return new LanzouResult { Ok = false, Error = ex.Message };
        }
        finally
        {
            session?.Http.Dispose();
        }
    }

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
        return new Session { Http = http, Cookies = handler.CookieContainer, Uid = uid, Vei = vei };
    }

    // ---------- 上传 ----------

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

            var folderId = await EnsureRemoteFolderAsync(session, cancellationToken);
            var existing = await ListFilesAsync(session, folderId, cancellationToken);
            foreach (var file in existing.Where(file => string.Equals(file.name, remoteName, StringComparison.OrdinalIgnoreCase)))
            {
                await DeleteAsync(session, file.id, cancellationToken);
            }

            using var content = new MultipartFormDataContent();
            content.Add(new StringContent("1"), "task");
            content.Add(new StringContent("2"), "vie");
            content.Add(new StringContent("2"), "ve");
            content.Add(new StringContent("WU_FILE_0"), "id");
            content.Add(new StringContent(folderId), "folder_id_bb_n");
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
            Log("upload folder=" + folderId + " name=" + remoteName + " size=" + zipSize +
                " status=" + (int)response.StatusCode + " body=" + Truncate(text, 600));

            if (TryParseJson(text, out var uploadJson))
            {
                var zt = ReadZt(uploadJson);
                if (zt != 1)
                {
                    return new LanzouResult { Ok = false, Error = "蓝奏云上传失败（zt=" + zt + "）：" + Truncate(text, 300) };
                }
            }
            else
            {
                return new LanzouResult
                {
                    Ok = false,
                    Error = "蓝奏云上传接口返回的不是 JSON：" + Truncate(StripHtml(text), 200),
                };
            }

            var confirmed = false;
            try
            {
                var after = await ListFilesAsync(session, folderId, cancellationToken);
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
                    Error = "蓝奏云返回上传成功，但「" + RemoteFolderName + "」文件夹里没有 " +
                            remoteName + "，请到网页确认。",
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

    // ---------- 下载 ----------

    /// <summary>
    /// 下载「WinNote」文件夹里的 zip 并解压到 staging（不直接改数据文件夹）。
    /// 蓝奏没有个人盘直链，按 YunX 的做法：task=22 生成分享链接 → 分享页 → downprocess → 直链。
    /// </summary>
    public static async Task<LanzouResult> DownloadAsync(
        string cookieHeader, string remoteName, string stagingDir, CancellationToken cancellationToken)
    {
        Session? session = null;
        try
        {
            session = await OpenSessionAsync(cookieHeader, cancellationToken);
            if (session is null)
            {
                return new LanzouResult { Ok = false, Error = "蓝奏云登录态无效，请重新登录。" };
            }

            var folderId = await EnsureRemoteFolderAsync(session, cancellationToken);
            var files = await ListFilesAsync(session, folderId, cancellationToken);
            var target = files.FirstOrDefault(file =>
                string.Equals(file.name, remoteName, StringComparison.OrdinalIgnoreCase));
            if (target.id is null)
            {
                return new LanzouResult
                {
                    Ok = false,
                    Error = "云端「" + RemoteFolderName + "」文件夹里没有 " + remoteName + "，先上传一次。",
                };
            }

            var share = await CreateShareAsync(session, target.id, cancellationToken);
            var link = await ResolveDownloadLinkAsync(session, share.shareUrl, share.pwd, cancellationToken);
            if (link is null)
            {
                return new LanzouResult { Ok = false, Error = "蓝奏云下载直链解析失败，请稍后重试。" };
            }

            Directory.CreateDirectory(stagingDir);
            var zipPath = Path.Combine(stagingDir, remoteName);
            await DownloadToFileAsync(session, link, zipPath, cancellationToken);

            try
            {
                ZipFile.ExtractToDirectory(zipPath, stagingDir, true);
                File.Delete(zipPath);
            }
            catch (Exception ex)
            {
                Log("extract failed " + ex.Message);
                return new LanzouResult { Ok = false, Error = "下载成功但解压失败：" + ex.Message };
            }

            return new LanzouResult { Ok = true, Downloaded = files.Count, FileId = target.id };
        }
        catch (Exception ex)
        {
            Log("download error " + ex);
            return new LanzouResult { Ok = false, Error = ex.Message };
        }
        finally
        {
            session?.Http.Dispose();
        }
    }

    private static async Task<(string shareUrl, string pwd)> CreateShareAsync(
        Session session, string fileId, CancellationToken cancellationToken)
    {
        var root = await PostDouploadAsync(session, new Dictionary<string, string>
        {
            ["task"] = "22",
            ["file_id"] = fileId,
        }, cancellationToken);

        if (!root.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("蓝奏云没有返回分享链接：" + Truncate(root.GetRawText(), 200));
        }
        var raw = ReadString(info, "new_url");
        var domain = ReadString(info, "is_newd");
        var pwd = ReadString(info, "pwd");
        var baseUrl = domain.Length == 0
            ? "https://pan.lanzoui.com"
            : domain.Contains("://", StringComparison.Ordinal) ? domain : "https://" + domain;
        var shareUrl = raw.Contains("://", StringComparison.Ordinal)
            ? raw
            : new Uri(baseUrl).GetLeftPart(UriPartial.Authority) + "/" + raw.TrimStart('/');
        Log("share " + shareUrl + " pwd=" + (pwd.Length > 0));
        return (shareUrl, pwd);
    }

    private static async Task<string?> ResolveDownloadLinkAsync(
        Session session, string shareUrl, string pwd, CancellationToken cancellationToken)
    {
        var html = await GetTextAsync(session, shareUrl, shareUrl, cancellationToken);
        if (html is null)
        {
            return null;
        }

        var fileId = Regex.Match(html, "(?:ajaxm|ajaxfile)\\.php\\?file=(\\d+)").Groups[1].Value;
        if (fileId.Length == 0)
        {
            fileId = Regex.Match(html, "file=(\\d+)").Groups[1].Value;
        }
        if (fileId.Length == 0)
        {
            throw new InvalidOperationException("蓝奏分享页里找不到文件参数。");
        }

        var origin = new Uri(shareUrl).GetLeftPart(UriPartial.Authority);
        var ajaxUrl = origin + (pwd.Length > 0 ? "/ajaxfile.php?file=" : "/ajaxm.php?file=") + fileId;
        var sign = JsVar(html, "wp_sign") ?? JsVar(html, "sign")
                   ?? throw new InvalidOperationException("蓝奏分享页缺少下载参数（sign）。");

        var fields = new Dictionary<string, string>
        {
            ["action"] = "downprocess",
            ["sign"] = sign,
        };
        if (pwd.Length > 0)
        {
            fields["p"] = pwd;
            fields["kd"] = "1";
        }
        else
        {
            var key = JsVar(html, "ajaxdata") ?? JsVar(html, "websignkey") ?? "";
            fields["signs"] = JsVar(html, "signs") ?? key;
            fields["websignkey"] = key;
            fields["websign"] = JsVar(html, "websign") ?? "";
            fields["kd"] = JsNumber(html, "kdns") ?? "1";
            fields["ves"] = "1";
        }

        var ajaxJson = await PostFormAsync(session, ajaxUrl, fields, shareUrl, origin, cancellationToken);
        if (ajaxJson is null || !TryParseJson(ajaxJson, out var root))
        {
            throw new InvalidOperationException("蓝奏下载接口返回异常：" + Truncate(StripHtml(ajaxJson ?? ""), 160));
        }
        var zt = ReadZt(root);
        if (zt != 1)
        {
            throw new InvalidOperationException("蓝奏下载接口失败（zt=" + zt + "）：" + Truncate(root.GetRawText(), 200));
        }
        var dom = ReadString(root, "dom");
        var rel = ReadString(root, "url");
        if (dom.Length == 0 || rel.Length == 0 || rel.StartsWith('/') || rel.Contains("://", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("蓝奏下载接口没有返回有效地址。");
        }
        var domUri = new Uri(dom);
        return domUri.Scheme + "://" + domUri.Host + "/file/" + rel;
    }

    private static async Task DownloadToFileAsync(
        Session session, string jumpUrl, string dst, CancellationToken cancellationToken)
    {
        var uri = new Uri(jumpUrl);
        try
        {
            session.Cookies.Add(uri, new Cookie("down_ip", "1"));
        }
        catch
        {
            // ignored
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var response = await session.Http.GetAsync(jumpUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException("下载返回 " + (int)response.StatusCode);
            }
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (contentType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                var challenge = ChallengeCookie(body);
                if (challenge is null)
                {
                    throw new InvalidOperationException("蓝奏下载节点返回了验证页面，请稍后重试。");
                }
                session.Cookies.Add(new Uri($"https://{uri.Host}"), new Cookie("acw_sc__v2", challenge));
                continue;
            }

            await using var output = File.Create(dst);
            await response.Content.CopyToAsync(output, cancellationToken);
            return;
        }
        throw new InvalidOperationException("蓝奏下载被验证页拦截，请稍后重试。");
    }

    // ---------- 目录 ----------

    private static async Task<List<(string id, string name)>> ListFoldersAsync(
        Session session, CancellationToken cancellationToken)
    {
        var root = await PostDouploadAsync(session, new Dictionary<string, string>
        {
            ["task"] = "47",
            ["folder_id"] = RootFolderId,
        }, cancellationToken);
        var folders = new List<(string id, string name)>();
        if (root.TryGetProperty("text", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                var id = ReadString(item, "fol_id");
                if (id.Length == 0)
                {
                    id = ReadString(item, "id");
                }
                var name = ReadString(item, "name");
                if (name.Length == 0)
                {
                    name = ReadString(item, "name_all");
                }
                if (id.Length > 0 && name.Length > 0)
                {
                    folders.Add((id, name));
                }
            }
        }
        Log("folders=" + folders.Count);
        return folders;
    }

    private static async Task<string> EnsureRemoteFolderAsync(Session session, CancellationToken cancellationToken)
    {
        var folders = await ListFoldersAsync(session, cancellationToken);
        var existing = folders.FirstOrDefault(folder =>
            string.Equals(folder.name, RemoteFolderName, StringComparison.OrdinalIgnoreCase));
        if (existing.id is not null)
        {
            return existing.id;
        }

        var root = await PostDouploadAsync(session, new Dictionary<string, string>
        {
            ["task"] = "2",
            ["parent_id"] = RootFolderId,
            ["folder_name"] = RemoteFolderName,
            ["folder_description"] = "",
        }, cancellationToken);
        var text = root.TryGetProperty("text", out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText()
            : "";
        text = text.Trim('"');
        if (!int.TryParse(text, out _))
        {
            throw new InvalidOperationException("蓝奏云创建「" + RemoteFolderName + "」文件夹失败：" + Truncate(root.GetRawText(), 160));
        }
        Log("folder created " + text);
        return text;
    }

    private static async Task<List<(string id, string name)>> ListFilesAsync(
        Session session, string folderId, CancellationToken cancellationToken)
    {
        var files = new List<(string id, string name)>();
        var seen = new HashSet<string>();
        for (var page = 1; page <= 200; page++)
        {
            var root = await PostDouploadAsync(session, new Dictionary<string, string>
            {
                ["task"] = "5",
                ["folder_id"] = folderId,
                ["pg"] = page.ToString(),
            }, cancellationToken);
            var zt = ReadZt(root);
            if (zt == 2)
            {
                break;
            }
            if (zt != 1)
            {
                throw new InvalidOperationException("蓝奏云列表失败（zt=" + zt + "）：" + Truncate(root.GetRawText(), 160));
            }
            if (!root.TryGetProperty("text", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                break;
            }
            var added = 0;
            foreach (var item in items.EnumerateArray())
            {
                var id = ReadString(item, "id");
                var name = ReadString(item, "name_all");
                if (name.Length == 0)
                {
                    name = ReadString(item, "name");
                }
                if (id.Length == 0 || name.Length == 0 || !seen.Add(id))
                {
                    continue;
                }
                files.Add((id, name));
                added++;
            }
            Log("list page=" + page + " added=" + added);
            if (added == 0)
            {
                break;
            }
        }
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

    // ---------- HTTP 基础 ----------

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
        if (!TryParseJson(text, out var root))
        {
            throw new InvalidOperationException("蓝奏云返回的不是 JSON：" + Truncate(StripHtml(text), 200));
        }
        return root;
    }

    private static async Task<string?> GetTextAsync(
        Session session, string url, string referer, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Referer", referer);
            using var response = await session.Http.SendAsync(request, cancellationToken);
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            var challenge = ChallengeCookie(text);
            if (challenge is not null)
            {
                session.Cookies.Add(new Uri(new Uri(url).GetLeftPart(UriPartial.Authority)), new Cookie("acw_sc__v2", challenge));
                continue;
            }
            return text;
        }
        return null;
    }

    private static async Task<string?> PostFormAsync(
        Session session, string url, Dictionary<string, string> fields, string referer, string origin,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(fields),
        };
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Referer", referer);
        request.Headers.TryAddWithoutValidation("Origin", origin);
        request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
        using var response = await session.Http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        Log("downprocess status=" + (int)response.StatusCode + " body=" + Truncate(text, 300));
        var challenge = ChallengeCookie(text);
        if (challenge is not null)
        {
            session.Cookies.Add(new Uri(origin), new Cookie("acw_sc__v2", challenge));
            using var retry = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent(fields),
            };
            retry.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            retry.Headers.TryAddWithoutValidation("Referer", referer);
            retry.Headers.TryAddWithoutValidation("Origin", origin);
            retry.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
            using var response2 = await session.Http.SendAsync(retry, cancellationToken);
            return await response2.Content.ReadAsStringAsync(cancellationToken);
        }
        return text;
    }

    private static void AddBrowserHeaders(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Referer", MyDiskUrl);
        request.Headers.TryAddWithoutValidation("Origin", Origin);
        request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
    }

    // ---------- 工具 ----------

    /// <summary>蓝奏 acw_sc__v2 人机校验 Cookie（固定字符串变换，不执行脚本）。</summary>
    private static string? ChallengeCookie(string html)
    {
        var match = Regex.Match(html, "\\barg1\\s*=\\s*'([0-9A-Fa-f]{40})'");
        if (!match.Success)
        {
            return null;
        }
        var arg1 = match.Groups[1].Value;
        var pos = new[]
        {
            15, 35, 29, 24, 33, 16, 1, 38, 10, 9, 19, 31, 40, 27, 22, 23, 25, 13, 6, 11,
            39, 18, 20, 8, 14, 21, 32, 26, 2, 30, 7, 4, 17, 5, 3, 28, 34, 37, 12, 36,
        };
        const string mask = "3000176000856006061501533003690027800375";
        var chars = new char[arg1.Length];
        for (var x = 0; x < arg1.Length; x++)
        {
            for (var z = 0; z < pos.Length; z++)
            {
                if (pos[z] == x + 1)
                {
                    chars[z] = arg1[x];
                }
            }
        }
        var text = new string(chars);
        var builder = new StringBuilder();
        for (var i = 0; i + 2 <= text.Length && i + 2 <= mask.Length; i += 2)
        {
            var a = Convert.ToInt32(text.Substring(i, 2), 16);
            var b = Convert.ToInt32(mask.Substring(i, 2), 16);
            builder.Append((a ^ b).ToString("x2"));
        }
        return builder.ToString();
    }

    private static string? JsVar(string html, string name)
    {
        var match = Regex.Match(html, "(?:var\\s+)?" + Regex.Escape(name) + "\\s*=\\s*['\"]([^'\"]*)['\"]");
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? JsNumber(string html, string name)
    {
        var match = Regex.Match(html, "(?:var\\s+)?" + Regex.Escape(name) + "\\s*=\\s*(\\d+)");
        return match.Success ? match.Groups[1].Value : null;
    }

    private static bool TryParseJson(string text, out JsonElement root)
    {
        root = default;
        try
        {
            using var document = JsonDocument.Parse(text);
            root = document.RootElement.Clone();
            return true;
        }
        catch
        {
            return false;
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

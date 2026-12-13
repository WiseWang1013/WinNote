using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace WinNote.Services;

public sealed class LanzouResult
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public int Uploaded { get; set; }
    public string? FileId { get; set; }
}

/// <summary>
/// 蓝奏云最小适配器：把整个数据文件夹压成一个 zip 上传。
/// 上传接口来自 LanZouCloud-API 的公开实现，使用登录 Cookie（phpdisk_info）。
/// </summary>
public static class LanzouCloudClient
{
    private const string DouploadUrl = "https://pc.woozooo.com/doupload.php";
    // 注意：上传是 html5up.php；fileup.php 现在会返回 404 的 HTML 页面
    private const string FileupUrl = "https://pc.woozooo.com/html5up.php";
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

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

    public static async Task<LanzouResult> TestAsync(string cookieHeader, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(cookieHeader))
        {
            return new LanzouResult { Ok = false, Error = "没有登录 Cookie，请重新登录蓝奏云。" };
        }

        try
        {
            using var http = CreateHttp(cookieHeader);
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["task"] = "47",
                ["folder_id"] = "-1",
            });
            using var response = await http.PostAsync(DouploadUrl, form, cancellationToken);
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            Log("test task=47 status=" + (int)response.StatusCode + " body=" + Truncate(text));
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
                    Error = "蓝奏云登录检查返回的不是 JSON：" + Truncate(StripHtml(text), 160),
                };
            }
            using var parsed = document;
            var zt = ReadZt(parsed.RootElement);
            return zt == 1
                ? new LanzouResult { Ok = true }
                : new LanzouResult { Ok = false, Error = "蓝奏云返回未登录（Cookie 可能已过期）：" + Truncate(text) };
        }
        catch (Exception ex)
        {
            Log("test error " + ex.Message);
            return new LanzouResult { Ok = false, Error = ex.Message };
        }
    }

    public static async Task<LanzouResult> UploadAsync(
        string cookieHeader, string zipPath, string remoteName, CancellationToken cancellationToken)
    {
        var test = await TestAsync(cookieHeader, cancellationToken);
        if (!test.Ok)
        {
            return test;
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

        try
        {
            using var http = CreateHttp(cookieHeader);

            // 先删掉同名的旧压缩包，保持覆盖语义
            var removed = 0;
            using (var listForm = new FormUrlEncodedContent(new Dictionary<string, string>
                   {
                       ["task"] = "5",
                       ["folder_id"] = "-1",
                       ["pg"] = "1",
                   }))
            using (var listResponse = await http.PostAsync(DouploadUrl, listForm, cancellationToken))
            {
                var listJson = await listResponse.Content.ReadAsStringAsync(cancellationToken);
                Log("list status=" + (int)listResponse.StatusCode + " body=" + Truncate(listJson));
                try
                {
                    using var list = JsonDocument.Parse(listJson);
                    if (list.RootElement.TryGetProperty("text", out var items)
                        && items.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in items.EnumerateArray())
                        {
                            var name = ReadString(item, "name_all");
                            var id = ReadString(item, "id");
                            if (string.Equals(name, remoteName, StringComparison.OrdinalIgnoreCase) && id.Length > 0)
                            {
                                using var delForm = new FormUrlEncodedContent(new Dictionary<string, string>
                                {
                                    ["task"] = "6",
                                    ["file_id"] = id,
                                });
                                using var delResponse = await http.PostAsync(DouploadUrl, delForm, cancellationToken);
                                var delText = await delResponse.Content.ReadAsStringAsync(cancellationToken);
                                Log("delete " + id + " status=" + (int)delResponse.StatusCode + " body=" + Truncate(delText));
                                removed++;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    // 列目录失败不影响后面上传，同名旧文件留给下次覆盖
                    Log("list parse failed " + ex.Message);
                }
            }

            using var content = new MultipartFormDataContent();
            content.Add(new StringContent("1"), "task");
            content.Add(new StringContent("2"), "vie");
            content.Add(new StringContent("2"), "ve");
            content.Add(new StringContent("WU_FILE_0"), "id");
            content.Add(new StringContent("-1"), "folder_id_bb_n");
            content.Add(new StringContent(remoteName), "name");
            await using var fileStream = File.OpenRead(zipPath);
            var fileContent = new StreamContent(fileStream);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Add(fileContent, "upload_file", remoteName);

            using var response = await http.PostAsync(FileupUrl, content, cancellationToken);
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            Log("upload name=" + remoteName + " size=" + zipSize +
                " removed=" + removed + " status=" + (int)response.StatusCode + " body=" + Truncate(text, 600));

            JsonDocument uploadDocument;
            try
            {
                uploadDocument = JsonDocument.Parse(text);
            }
            catch
            {
                return new LanzouResult { Ok = false, Error = "蓝奏云返回的不是 JSON：" + Truncate(text) };
            }

            using var document = uploadDocument;
            var zt = ReadZt(document.RootElement);
            if (zt != 1)
            {
                return new LanzouResult
                {
                    Ok = false,
                    Error = "蓝奏云上传失败：" + Truncate(text, 300),
                };
            }

            var fileId = "";
            if (document.RootElement.TryGetProperty("text", out var files)
                && files.ValueKind == JsonValueKind.Array && files.GetArrayLength() > 0)
            {
                fileId = ReadString(files[0], "id");
            }

            // 接口说成功不代表真的进了网盘，再列一次确认文件确实在根目录
            var confirmed = false;
            using (var verifyForm = new FormUrlEncodedContent(new Dictionary<string, string>
                   {
                       ["task"] = "5",
                       ["folder_id"] = "-1",
                       ["pg"] = "1",
                   }))
            using (var verifyResponse = await http.PostAsync(DouploadUrl, verifyForm, cancellationToken))
            {
                var verifyJson = await verifyResponse.Content.ReadAsStringAsync(cancellationToken);
                Log("verify status=" + (int)verifyResponse.StatusCode + " body=" + Truncate(verifyJson));
                try
                {
                    using var verify = JsonDocument.Parse(verifyJson);
                    if (verify.RootElement.TryGetProperty("text", out var items)
                        && items.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in items.EnumerateArray())
                        {
                            if (string.Equals(ReadString(item, "name_all"), remoteName, StringComparison.OrdinalIgnoreCase))
                            {
                                confirmed = true;
                                break;
                            }
                        }
                    }
                }
                catch
                {
                    // 列表解析失败时按上传接口的结果算
                    confirmed = true;
                }
            }

            if (!confirmed)
            {
                return new LanzouResult
                {
                    Ok = false,
                    Error = "蓝奏云返回上传成功，但根目录列表里没有 " + remoteName + "，请到蓝奏云网页确认。",
                };
            }

            return new LanzouResult { Ok = true, Uploaded = 1, FileId = fileId };
        }
        catch (Exception ex)
        {
            Log("upload error " + ex);
            return new LanzouResult { Ok = false, Error = ex.Message };
        }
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

    private static HttpClient CreateHttp(string cookieHeader)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", cookieHeader);
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        http.DefaultRequestHeaders.Referrer = new Uri("https://pc.woozooo.com/mydisk.php?item=files");
        return http;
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
        var text = System.Text.RegularExpressions.Regex.Replace(value, "<[^>]+>", " ");
        text = System.Text.RegularExpressions.Regex.Replace(text, "\\s+", " ").Trim();
        return text.Length <= 160 ? text : text[..160] + "…";
    }

    private static string Truncate(string value, int max = 200)
        => value.Length <= max ? value : value[..max] + "…";
}

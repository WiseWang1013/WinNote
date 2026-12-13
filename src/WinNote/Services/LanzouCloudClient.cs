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
    private const string FileupUrl = "https://pc.woozooo.com/fileup.php";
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
            using var document = JsonDocument.Parse(text);
            var zt = document.RootElement.TryGetProperty("zt", out var z) ? z.GetInt32() : 0;
            return zt == 1
                ? new LanzouResult { Ok = true }
                : new LanzouResult { Ok = false, Error = "蓝奏云返回未登录（Cookie 可能已过期）。" };
        }
        catch (Exception ex)
        {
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
            using (var listForm = new FormUrlEncodedContent(new Dictionary<string, string>
                   {
                       ["task"] = "5",
                       ["folder_id"] = "-1",
                       ["pg"] = "1",
                   }))
            using (var listResponse = await http.PostAsync(DouploadUrl, listForm, cancellationToken))
            {
                var listJson = await listResponse.Content.ReadAsStringAsync(cancellationToken);
                using var list = JsonDocument.Parse(listJson);
                if (list.RootElement.TryGetProperty("text", out var items)
                    && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        var name = item.TryGetProperty("name_all", out var n) ? n.GetString() : null;
                        var id = item.TryGetProperty("id", out var i) ? i.GetString() : null;
                        if (string.Equals(name, remoteName, StringComparison.OrdinalIgnoreCase) && id is not null)
                        {
                            using var delForm = new FormUrlEncodedContent(new Dictionary<string, string>
                            {
                                ["task"] = "6",
                                ["file_id"] = id,
                            });
                            using var delResponse = await http.PostAsync(DouploadUrl, delForm, cancellationToken);
                            await delResponse.Content.ReadAsStringAsync(cancellationToken);
                        }
                    }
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
            using var document = JsonDocument.Parse(text);
            var zt = document.RootElement.TryGetProperty("zt", out var z) ? z.GetInt32() : 0;
            if (zt != 1)
            {
                return new LanzouResult
                {
                    Ok = false,
                    Error = "蓝奏云上传失败：" + Truncate(text),
                };
            }

            var fileId = "";
            if (document.RootElement.TryGetProperty("text", out var files)
                && files.ValueKind == JsonValueKind.Array && files.GetArrayLength() > 0)
            {
                fileId = files[0].TryGetProperty("id", out var id) ? id.GetString() ?? "" : "";
            }
            return new LanzouResult { Ok = true, Uploaded = 1, FileId = fileId };
        }
        catch (Exception ex)
        {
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

    private static string Truncate(string value)
        => value.Length <= 200 ? value : value[..200];
}

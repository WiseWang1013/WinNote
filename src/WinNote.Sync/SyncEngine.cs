using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace WinNote.Sync;

/// <summary>
/// 网盘同步组件（侧载 DLL）：一个 JSON 进、一个 JSON 出。
/// 只做单向镜像：push = 云端变成和本地一样；pull = 下载云端到 staging。
/// 不合并、不自动同步、不改本地数据文件夹（pull 只写 staging）。
/// 后端：folder（本机目录）、webdav（坚果云等）。
/// </summary>
public static class SyncEngine
{
    private const string NotesFile = "notes.json";
    private static readonly string[] ScopeDirs = { "images", "files", "appearance", "vault-media" };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>入口：请求 JSON 进，结果 JSON 出。宿主用反射调用。</summary>
    public static string Run(string requestJson)
    {
        Request request;
        try
        {
            request = ParseRequest(requestJson);
        }
        catch (Exception ex)
        {
            return Fail(0, "请求解析失败：" + ex.Message);
        }

        try
        {
            var remote = CreateRemote(request);
            return request.Cmd switch
            {
                "test" => Test(request, remote),
                "push" => Push(request, remote),
                "pull" => Pull(request, remote),
                _ => Fail(request.Id, "unknown cmd: " + request.Cmd),
            };
        }
        catch (Exception ex)
        {
            return Fail(request.Id, ex.Message);
        }
    }

    private static string Test(Request request, IRemote remote)
    {
        remote.Test();
        return JsonSerializer.Serialize(new Result { Id = request.Id, Ok = true }, JsonOptions);
    }

    private static string Push(Request request, IRemote remote)
    {
        if (string.IsNullOrWhiteSpace(request.Local))
        {
            return Fail(request.Id, "本地数据文件夹为空");
        }
        remote.Test();

        var local = ScanLocal(request.Local);
        var remoteFiles = remote.List();
        var localMap = local.ToDictionary(file => file.Rel, StringComparer.OrdinalIgnoreCase);
        var remoteMap = remoteFiles.ToDictionary(file => file.Rel, StringComparer.OrdinalIgnoreCase);

        var uploaded = 0;
        var skipped = 0;
        var deleted = 0;

        // 先传图片/附件，最后传 notes.json，避免笔记引用了还没上传的文件
        foreach (var file in local.Where(file => !string.Equals(file.Rel, NotesFile, StringComparison.OrdinalIgnoreCase)))
        {
            if (remoteMap.TryGetValue(file.Rel, out var remoteFile) && remoteFile.Size == file.Size)
            {
                skipped++;
                continue;
            }
            remote.Put(file.Rel, Path.Combine(request.Local, file.Rel.Replace('/', Path.DirectorySeparatorChar)));
            uploaded++;
        }
        if (localMap.TryGetValue(NotesFile, out var notes))
        {
            if (remoteMap.TryGetValue(NotesFile, out var remoteNotes) && remoteNotes.Size == notes.Size)
            {
                skipped++;
            }
            else
            {
                remote.Put(NotesFile, Path.Combine(request.Local, NotesFile));
                uploaded++;
            }
        }

        // 删除云端多出来的文件，保持镜像
        foreach (var file in remoteFiles.Where(file => !localMap.ContainsKey(file.Rel)))
        {
            remote.Delete(file.Rel);
            deleted++;
        }

        return JsonSerializer.Serialize(new Result
        {
            Id = request.Id,
            Ok = true,
            Uploaded = uploaded,
            Deleted = deleted,
            Skipped = skipped,
        }, JsonOptions);
    }

    private static string Pull(Request request, IRemote remote)
    {
        if (string.IsNullOrWhiteSpace(request.Staging))
        {
            return Fail(request.Id, "staging 目录为空");
        }
        remote.Test();
        var remoteFiles = remote.List();
        if (remoteFiles.Count == 0)
        {
            return Fail(request.Id, "云端为空，先上传一次");
        }
        if (!remoteFiles.Any(file => string.Equals(file.Rel, NotesFile, StringComparison.OrdinalIgnoreCase)))
        {
            return Fail(request.Id, "云端缺少 notes.json");
        }

        if (Directory.Exists(request.Staging))
        {
            Directory.Delete(request.Staging, true);
        }
        Directory.CreateDirectory(request.Staging);

        foreach (var file in remoteFiles)
        {
            var dst = Path.Combine(request.Staging, file.Rel.Replace('/', Path.DirectorySeparatorChar));
            remote.Get(file.Rel, dst);
        }

        return JsonSerializer.Serialize(new Result
        {
            Id = request.Id,
            Ok = true,
            Downloaded = remoteFiles.Count,
            Staging = request.Staging,
        }, JsonOptions);
    }

    private static IRemote CreateRemote(Request request)
    {
        switch ((request.Backend ?? "").ToLowerInvariant())
        {
            case "":
            case "webdav":
                return new WebDavRemote(request.Remote, request.Username, request.Password);
            case "folder":
                if (string.IsNullOrWhiteSpace(request.Remote))
                {
                    throw new InvalidOperationException("同步文件夹路径为空");
                }
                return new FolderRemote(request.Remote);
            default:
                throw new InvalidOperationException("不支持的后端: " + request.Backend);
        }
    }

    private static List<RemoteFile> ScanLocal(string root)
    {
        root = Path.GetFullPath(root);
        var files = new List<RemoteFile>();
        void Add(string full)
        {
            var info = new FileInfo(full);
            if (!info.Exists)
            {
                return;
            }
            var rel = Path.GetRelativePath(root, full).Replace('\\', '/');
            files.Add(new RemoteFile(rel, info.Length));
        }

        Add(Path.Combine(root, NotesFile));
        foreach (var dir in ScopeDirs)
        {
            var baseDir = Path.Combine(root, dir);
            if (!Directory.Exists(baseDir))
            {
                continue;
            }
            foreach (var path in Directory.EnumerateFiles(baseDir, "*", SearchOption.AllDirectories))
            {
                if (path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                Add(path);
            }
        }
        files.Sort((a, b) => string.CompareOrdinal(a.Rel, b.Rel));
        return files;
    }

    private static bool InScope(string rel)
    {
        rel = rel.Replace('\\', '/').TrimStart('/');
        if (string.Equals(rel, NotesFile, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return ScopeDirs.Any(dir => rel.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase));
    }

    private static Request ParseRequest(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        string Str(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
        return new Request
        {
            Id = root.TryGetProperty("id", out var id) && id.TryGetInt32(out var value) ? value : 0,
            Cmd = Str("cmd"),
            Backend = Str("backend"),
            Remote = Str("remote"),
            Username = Str("username"),
            Password = Str("password"),
            Local = Str("local"),
            Staging = Str("staging"),
        };
    }

    private static string Fail(int id, string error)
        => JsonSerializer.Serialize(new Result { Id = id, Ok = false, Error = error }, JsonOptions);

    private sealed class Request
    {
        public int Id { get; init; }
        public string Cmd { get; init; } = "";
        public string Backend { get; init; } = "";
        public string Remote { get; init; } = "";
        public string Username { get; init; } = "";
        public string Password { get; init; } = "";
        public string Local { get; init; } = "";
        public string Staging { get; init; } = "";
    }

    private sealed class Result
    {
        public int Id { get; init; }
        public bool Ok { get; init; }
        public string? Error { get; init; }
        public int Uploaded { get; init; }
        public int Downloaded { get; init; }
        public int Deleted { get; init; }
        public int Skipped { get; init; }
        public string? Staging { get; init; }
    }

    private readonly record struct RemoteFile(string Rel, long Size);

    private interface IRemote
    {
        void Test();
        List<RemoteFile> List();
        void Get(string rel, string dst);
        void Put(string rel, string src);
        void Delete(string rel);
    }

    // ---------- 本机文件夹 ----------

    private sealed class FolderRemote : IRemote
    {
        private readonly string _root;

        public FolderRemote(string root) => _root = Path.GetFullPath(root);

        public void Test() => Directory.CreateDirectory(_root);

        public List<RemoteFile> List()
        {
            var files = new List<RemoteFile>();
            foreach (var path in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(_root, path).Replace('\\', '/');
                if (!InScope(rel) || rel.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                files.Add(new RemoteFile(rel, new FileInfo(path).Length));
            }
            files.Sort((a, b) => string.CompareOrdinal(a.Rel, b.Rel));
            return files;
        }

        public void Get(string rel, string dst)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar)), dst, true);
        }

        public void Put(string rel, string src)
        {
            var dst = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            var tmp = dst + ".tmp";
            File.Copy(src, tmp, true);
            File.Move(tmp, dst, true);
        }

        public void Delete(string rel)
        {
            var path = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    // ---------- WebDAV ----------

    private sealed class WebDavRemote : IRemote
    {
        private const string PropfindBody =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind xmlns:d=\"DAV:\"><d:prop>" +
            "<d:resourcetype/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>";

        private static readonly XNamespace Dav = "DAV:";

        private readonly Uri _base;
        private readonly string _user;
        private readonly string _pass;
        private readonly HttpClient _client;

        public WebDavRemote(string raw, string user, string pass)
        {
            raw = (raw ?? "").Trim();
            if (raw.Length == 0)
            {
                throw new InvalidOperationException("远端地址为空");
            }
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Scheme.Length == 0)
            {
                throw new InvalidOperationException("远端地址不是有效的 URL");
            }
            _base = uri;
            _user = user ?? "";
            _pass = pass ?? "";
            _client = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        }

        private string UrlFor(string rel)
        {
            var basePath = _base.AbsolutePath.TrimEnd('/');
            if (rel.Length == 0)
            {
                return _base.GetLeftPart(UriPartial.Authority) + basePath;
            }
            var parts = rel.Split('/').Select(Uri.EscapeDataString);
            return _base.GetLeftPart(UriPartial.Authority) + basePath + "/" + string.Join("/", parts);
        }

        private HttpResponseMessage Send(HttpMethod method, string url, HttpContent? content, string? depth)
        {
            var request = new HttpRequestMessage(method, url) { Content = content };
            if (_user.Length > 0)
            {
                var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(_user + ":" + _pass));
                request.Headers.TryAddWithoutValidation("Authorization", "Basic " + token);
            }
            if (depth is not null)
            {
                request.Headers.TryAddWithoutValidation("Depth", depth);
            }
            return _client.Send(request, HttpCompletionOption.ResponseHeadersRead);
        }

        private (int status, XDocument? document) Propfind(string rel, string depth)
        {
            using var response = Send(
                new HttpMethod("PROPFIND"),
                UrlFor(rel),
                new StringContent(PropfindBody, Encoding.UTF8, "text/xml"),
                depth);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new InvalidOperationException("认证失败（401），检查用户名和密码");
            }
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return (404, null);
            }
            if ((int)response.StatusCode != 207)
            {
                throw new InvalidOperationException("WebDAV 返回 " + (int)response.StatusCode);
            }
            using var stream = response.Content.ReadAsStream();
            return (207, XDocument.Load(stream));
        }

        private string? RelFromHref(string href)
        {
            if (!Uri.TryCreate(href, UriKind.RelativeOrAbsolute, out var uri))
            {
                return null;
            }
            var path = uri.IsAbsoluteUri ? uri.AbsolutePath : href;
            var basePath = _base.AbsolutePath.TrimEnd('/');
            if (!path.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            var rel = path[basePath.Length..].Trim('/');
            return Uri.UnescapeDataString(rel);
        }

        private void EnsureBase()
        {
            var (status, _) = Propfind("", "0");
            if (status == 200 || status == 207)
            {
                return;
            }
            var segments = _base.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 1; i <= segments.Length; i++)
            {
                var url = _base.GetLeftPart(UriPartial.Authority) + "/" + string.Join("/", segments.Take(i));
                using var response = Send(new HttpMethod("MKCOL"), url, null, null);
                var code = (int)response.StatusCode;
                if (code >= 400 && code != 405 && code != 409)
                {
                    throw new InvalidOperationException("创建远端目录失败: " + code);
                }
            }
        }

        public void Test()
        {
            EnsureBase();
            var (status, _) = Propfind("", "0");
            if (status != 207 && status != 200)
            {
                throw new InvalidOperationException("远端目录不可用（" + status + "）");
            }
        }

        public List<RemoteFile> List()
        {
            var files = new List<RemoteFile>();
            void Walk(string rel)
            {
                var (status, document) = Propfind(rel, "1");
                if (document is null)
                {
                    if (rel.Length == 0)
                    {
                        throw new InvalidOperationException("远端目录不存在");
                    }
                    return;
                }
                foreach (var response in document.Descendants(Dav + "response"))
                {
                    var href = response.Element(Dav + "href")?.Value ?? "";
                    var child = RelFromHref(href);
                    if (child is null || child == rel || child.Length == 0 || !InScope(child))
                    {
                        continue;
                    }
                    var isDir = response.Descendants(Dav + "collection").Any();
                    var sizeText = response.Descendants(Dav + "getcontentlength").FirstOrDefault()?.Value;
                    long.TryParse(sizeText, out var size);
                    if (isDir)
                    {
                        Walk(child);
                        continue;
                    }
                    files.Add(new RemoteFile(child, size));
                }
            }

            Walk("");
            files.Sort((a, b) => string.CompareOrdinal(a.Rel, b.Rel));
            return files;
        }

        public void Get(string rel, string dst)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            using var response = Send(HttpMethod.Get, UrlFor(rel), null, null);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new InvalidOperationException("认证失败（401）");
            }
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new InvalidOperationException("下载返回 " + (int)response.StatusCode);
            }
            var tmp = dst + ".tmp";
            using (var output = File.Create(tmp))
            {
                response.Content.ReadAsStream().CopyTo(output);
            }
            File.Move(tmp, dst, true);
        }

        public void Put(string rel, string src)
        {
            using var stream = File.OpenRead(src);
            using var content = new StreamContent(stream);
            using var response = Send(HttpMethod.Put, UrlFor(rel), content, null);
            var code = (int)response.StatusCode;
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new InvalidOperationException("认证失败（401）");
            }
            if (code != 200 && code != 201 && code != 204)
            {
                throw new InvalidOperationException("上传返回 " + code);
            }
        }

        public void Delete(string rel)
        {
            using var response = Send(HttpMethod.Delete, UrlFor(rel), null, null);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return;
            }
            if ((int)response.StatusCode >= 300)
            {
                throw new InvalidOperationException("删除返回 " + (int)response.StatusCode);
            }
        }
    }
}

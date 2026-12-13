using System.IO;
using System.Reflection;

namespace WinNote.Services;

/// <summary>
/// 侧载同步组件的宿主：找 WinNote-Models\Sync\WinNote.Sync.dll，
/// 反射调用 WinNote.Sync.SyncEngine.Run(string)，JSON 进 JSON 出。
/// 组件缺失时不影响主程序，只是同步入口显示「组件缺失」。
/// </summary>
public static class SyncEngineHost
{
    private static readonly object Gate = new();
    private static MethodInfo? _run;
    private static string? _loadedFrom;

    public static string DllPath => ResolveDllPath();

    public static bool Available => _run is not null || File.Exists(ResolveDllPath());

    public static string Run(string requestJson)
    {
        var method = EnsureLoaded();
        if (method is null)
        {
            throw new InvalidOperationException(
                "同步组件缺失：" + ResolveDllPath() + "（重装整合包或运行 build.ps1）");
        }
        return (string?)method.Invoke(null, new object[] { requestJson }) ?? "";
    }

    private static MethodInfo? EnsureLoaded()
    {
        lock (Gate)
        {
            if (_run is not null)
            {
                return _run;
            }
            var path = ResolveDllPath();
            if (!File.Exists(path))
            {
                return null;
            }
            var assembly = Assembly.LoadFrom(path);
            var type = assembly.GetType("WinNote.Sync.SyncEngine");
            _run = type?.GetMethod("Run", BindingFlags.Public | BindingFlags.Static);
            _loadedFrom = path;
            return _run;
        }
    }

    private static string ResolveDllPath()
    {
        if (!string.IsNullOrEmpty(_loadedFrom))
        {
            return _loadedFrom;
        }
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "WinNote-Models", "Sync", "WinNote.Sync.dll"),
            Path.Combine(baseDir, "WinNote-Sync", "WinNote.Sync.dll"),
            Path.Combine(baseDir, "tools", "winnote-sync", "WinNote.Sync.dll"),
        };
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return candidates[0];
    }
}

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;

namespace WinNote.Services;

/// <summary>
/// 3.5 的“整合包”首次启动：
/// 1. 从当前 exe 尾部取出 sidecar，释放到 WinNote-Models\translate；
/// 2. 从当前 exe 头部取出 69 MB 精简 exe；
/// 3. 退出后由临时脚本把精简 exe 覆盖回原路径并重新启动。
/// 精简 exe 没有尾部标记，因此不会重复执行。
/// </summary>
public static class SelfDeployService
{
    private const int FooterSize = 32;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("WNNOTE35SLIM\0\0\0\0");

    public static bool TrySelfDeploy()
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length < FooterSize * 2)
            {
                return false;
            }

            stream.Seek(-FooterSize, SeekOrigin.End);
            var footer = new byte[FooterSize];
            if (stream.Read(footer, 0, FooterSize) != FooterSize)
            {
                return false;
            }

            if (!footer.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            {
                return false;
            }

            var slimLength = BitConverter.ToInt64(footer, 16);
            var sidecarLength = BitConverter.ToInt64(footer, 24);
            if (slimLength <= 0 || sidecarLength <= 0 || slimLength + sidecarLength + FooterSize > stream.Length)
            {
                return false;
            }

            var modelsDir = ResolveModelsDir();
            var translateDir = Path.Combine(modelsDir, "translate");
            Directory.CreateDirectory(translateDir);

            var message = "正在释放离线翻译引擎（约 195 MB）。\n释放完成后，主程序会缩回约 69 MB 并自动重新打开。";
            MessageBox.Show(message, "备忘录 3.5", MessageBoxButton.OK, MessageBoxImage.Information);

            var sidecarPath = Path.Combine(translateDir, "winnote-translate.exe");
            if (!File.Exists(sidecarPath))
            {
                var tempSidecar = Path.Combine(Path.GetTempPath(), $"winnote-sidecar-{Environment.ProcessId}.exe");
                CopyRange(stream, slimLength, sidecarLength, tempSidecar);
                File.Copy(tempSidecar, sidecarPath, true);
                File.Delete(tempSidecar);
            }

            var tempSlim = Path.Combine(Path.GetTempPath(), $"winnote-slim-{Environment.ProcessId}.exe");
            CopyRange(stream, 0, slimLength, tempSlim);
            if (!IsLikelyExe(tempSlim))
            {
                return false;
            }

            if (!ScheduleReplace(exePath, tempSlim))
            {
                return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void CopyRange(FileStream source, long offset, long length, string destination)
    {
        source.Seek(offset, SeekOrigin.Begin);
        using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[1024 * 1024];
        var remaining = length;
        while (remaining > 0)
        {
            var read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read <= 0)
            {
                throw new EndOfStreamException("整合包不完整。");
            }
            target.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    private static bool IsLikelyExe(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var header = new byte[2];
            return stream.Read(header, 0, 2) == 2 && header[0] == (byte)'M' && header[1] == (byte)'Z';
        }
        catch
        {
            return false;
        }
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

    private static bool ScheduleReplace(string target, string slimSource)
    {
        try
        {
            var script = Path.Combine(Path.GetTempPath(), $"winnote-replace-{Environment.ProcessId}.ps1");
            var content = string.Join(Environment.NewLine, new[]
            {
                "param([string]$Target, [string]$Source, [int]$AppPid)",
                "while (Get-Process -Id $AppPid -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 500 }",
                "Copy-Item -LiteralPath $Source -Destination $Target -Force",
                "Start-Process -FilePath $Target",
                "Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue",
            });
            File.WriteAllText(script, content, new UTF8Encoding(true));
            var arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\""
                            + " -Target \"" + target + "\""
                            + " -Source \"" + slimSource + "\""
                            + " -AppPid " + Environment.ProcessId;
            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            return true;
        }
        catch
        {
            return false;
        }
    }
}

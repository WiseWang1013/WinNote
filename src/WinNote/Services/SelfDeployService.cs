using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace WinNote.Services;

/// <summary>
/// 整合包首次启动：
/// v1（3.5）：尾部只有一个翻译 sidecar；
/// v2（4.0）：尾部是 components.zip，里面按 manifest 释放多个组件，
/// 然后主程序缩回 slim exe 并自动重启。
/// </summary>
public static class SelfDeployService
{
    private const int FooterSize = 32;
    private const int FooterSizeV2 = 40;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("WNNOTE35SLIM\0\0\0\0");
    private static readonly byte[] MagicV2 = Encoding.ASCII.GetBytes("WNNOTE40CMP\0\0\0\0\0");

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
            if (stream.Length < FooterSizeV2 * 2)
            {
                return false;
            }

            var footerV2 = new byte[FooterSizeV2];
            stream.Seek(-FooterSizeV2, SeekOrigin.End);
            if (stream.Read(footerV2, 0, FooterSizeV2) == FooterSizeV2
                && footerV2.AsSpan(0, MagicV2.Length).SequenceEqual(MagicV2))
            {
                return TryDeployV2(stream, footerV2);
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
        catch (Exception ex)
        {
            Log("TrySelfDeploy failed: " + ex);
            return false;
        }
    }

    private static void Log(string message)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(AppContext.BaseDirectory, "selfdeploy.log"),
                DateTime.Now.ToString("o") + " " + message + Environment.NewLine,
                new UTF8Encoding(false));
        }
        catch
        {
            // ignored
        }
    }

    private static bool TryDeployV2(FileStream stream, byte[] footer)
    {
        var slimLength = BitConverter.ToInt64(footer, 16);
        var bundleLength = BitConverter.ToInt64(footer, 24);
        if (slimLength <= 0 || bundleLength <= 0
            || slimLength + bundleLength + FooterSizeV2 > stream.Length)
        {
            return false;
        }

        var baseDir = AppContext.BaseDirectory;
        var stamp = Environment.ProcessId;
        var tempZip = Path.Combine(Path.GetTempPath(), $"winnote-components-{stamp}.zip");
        var tempDir = Path.Combine(Path.GetTempPath(), $"winnote-components-{stamp}");
        var tempSlim = Path.Combine(Path.GetTempPath(), $"winnote-slim-{stamp}.exe");
        Log($"v2 deploy start: slim={slimLength} bundle={bundleLength} base={baseDir}");
        try
        {
            if (!string.Equals(
                    Environment.GetEnvironmentVariable("WINNOTE_SELFDEPLOY_SILENT"), "1",
                    StringComparison.Ordinal))
            {
                MessageBox.Show(
                    "正在释放组件（离线翻译 / 网盘同步）。\n完成后主程序会缩回约 69 MB 并自动重新打开。",
                    "备忘录 4.0",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }

            CopyRange(stream, slimLength, bundleLength, tempZip);
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
            ZipFile.ExtractToDirectory(tempZip, tempDir);

            var manifestPath = Path.Combine(tempDir, "manifest.json");
            if (!File.Exists(manifestPath))
            {
                Log("v2 deploy: manifest missing");
                return false;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
            if (!document.RootElement.TryGetProperty("components", out var components))
            {
                return false;
            }

            var installed = new Dictionary<string, string>();
            foreach (var component in components.EnumerateArray())
            {
                var name = component.TryGetProperty("name", out var nameValue)
                    ? nameValue.GetString() ?? ""
                    : "";
                var file = component.TryGetProperty("file", out var fileValue)
                    ? fileValue.GetString() ?? ""
                    : "";
                var target = component.TryGetProperty("target", out var targetValue)
                    ? targetValue.GetString() ?? ""
                    : "";
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(file)
                    || string.IsNullOrWhiteSpace(target))
                {
                    continue;
                }

                var source = Path.Combine(tempDir, file.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(source))
                {
                    return false;
                }

                var destination = Path.Combine(baseDir, target.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(source, destination, true);
                installed[name] = target;
            }

            var marker = JsonSerializer.Serialize(
                new
                {
                    version = 1,
                    installedAt = DateTimeOffset.Now.ToString("o"),
                    components = installed,
                },
                new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                });
            File.WriteAllText(Path.Combine(baseDir, "components.json"), marker, new UTF8Encoding(false));
            Log("v2 deploy: components installed: " + string.Join(",", installed.Keys));

            CopyRange(stream, 0, slimLength, tempSlim);
            if (!IsLikelyExe(tempSlim))
            {
                Log("v2 deploy: slim exe invalid");
                return false;
            }

            var scheduled = ScheduleReplace(Environment.ProcessPath!, tempSlim);
            Log("v2 deploy: replace scheduled=" + scheduled);
            return scheduled;
        }
        finally
        {
            TryDelete(tempZip);
            TryDelete(tempDir);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // ignored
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
                "while (Get-Process -Id $AppPid -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 300 }",
                "Start-Sleep -Milliseconds 500",
                "$ok = $false",
                "for ($i = 0; $i -lt 120; $i++) {",
                "  try { Copy-Item -LiteralPath $Source -Destination $Target -Force -ErrorAction Stop; $ok = $true; break }",
                "  catch { Start-Sleep -Milliseconds 500 }",
                "}",
                "if ($ok) { Start-Process -FilePath $Target }",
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

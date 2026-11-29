using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace WinNote.Services;

public static class WebAssets
{
    public static string Extract()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "data", "web");
        Directory.CreateDirectory(dir);

        var assembly = Assembly.GetExecutingAssembly();
        const string marker = ".wwwroot.";
        var resources = assembly.GetManifestResourceNames()
            .Where(name => name.Contains(marker, StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        var fingerprintBuilder = new StringBuilder();
        foreach (var resourceName in resources)
        {
            using var resource = assembly.GetManifestResourceStream(resourceName);
            fingerprintBuilder.Append(resourceName).Append(':').Append(resource?.Length ?? -1).Append('\n');
        }
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintBuilder.ToString())));

        var stamp = Path.Combine(dir, ".version");
        var indexFile = Path.Combine(dir, "index.html");
        if (File.Exists(stamp) && File.Exists(indexFile) &&
            string.Equals(File.ReadAllText(stamp).Trim(), fingerprint, StringComparison.Ordinal))
        {
            return dir;
        }

        foreach (var resourceName in resources)
        {
            var index = resourceName.IndexOf(marker, StringComparison.Ordinal);
            var relative = resourceName[(index + marker.Length)..];
            var destination = Path.Combine(dir, relative);
            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            using var input = assembly.GetManifestResourceStream(resourceName);
            if (input is null)
            {
                continue;
            }

            using var output = File.Create(destination);
            input.CopyTo(output);
        }

        File.WriteAllText(stamp, fingerprint);
        return dir;
    }
}

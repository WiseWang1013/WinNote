using System.IO;
using System.Text;
using System.Text.Json;
using WinNote.Models;

namespace WinNote.Services;

/// <summary>
/// 3.5 只做非破坏性升级：保留旧 notes.json 结构，额外写入一个元数据文件。
/// 旧版 WinNote 会忽略这个文件和 .pre-3.5.bak，因此普通数据文件夹仍可被旧版读取。
/// 私密文件夹保持 3.2 的 vault 格式，不在这里解密或改写。
/// </summary>
public static class DataMigration
{
    public const string Version = "3.5.0";

    public static void Ensure(string dataDir)
    {
        try
        {
            var notesPath = Path.Combine(dataDir, "notes.json");
            if (!File.Exists(notesPath))
            {
                return;
            }

            var metaPath = Path.Combine(dataDir, "winnote-meta.json");
            if (File.Exists(metaPath))
            {
                return;
            }

            var backupPath = notesPath + ".pre-3.5.bak";
            if (!File.Exists(backupPath))
            {
                File.Copy(notesPath, backupPath, false);
            }

            var meta = new
            {
                dataVersion = Version,
                migratedAt = DateTimeOffset.Now.ToString("o"),
                note = "WinNote 3.5 非破坏性升级；旧版可继续读取 notes.json。",
            };
            var json = JsonSerializer.Serialize(meta, JsonDefaults.Options);
            var temp = metaPath + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, metaPath, true);
        }
        catch
        {
            // 数据迁移失败不能阻止用户打开笔记。
        }
    }
}

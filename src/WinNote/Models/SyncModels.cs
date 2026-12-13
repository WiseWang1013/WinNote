namespace WinNote.Models;

public sealed class SyncProfileConfig
{
    public string ProfileId { get; set; } = "";
    public string SyncId { get; set; } = "";
    public bool Enabled { get; set; }
    public string Backend { get; set; } = "webdav";
    public string Remote { get; set; } = "";
    public string Username { get; set; } = "";
}

public sealed class SyncConfigDocument
{
    public int Version { get; set; } = 1;
    public List<SyncProfileConfig> Profiles { get; set; } = new();
}

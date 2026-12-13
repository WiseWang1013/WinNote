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

public sealed class SyncAccount
{
    public string Id { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Kind { get; set; } = "cloud";
    public string DisplayName { get; set; } = "";
    public string Backend { get; set; } = "webdav";
    public string Remote { get; set; } = "";
    public string Username { get; set; } = "";
    public bool Bound { get; set; }
    public string CreatedAt { get; set; } = "";
}

public sealed class SyncConfigDocument
{
    public int Version { get; set; } = 1;
    public List<SyncProfileConfig> Profiles { get; set; } = new();
    public List<SyncAccount> Accounts { get; set; } = new();
}

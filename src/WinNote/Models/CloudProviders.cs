namespace WinNote.Models;

public sealed record CloudProvider(
    string Id,
    string Name,
    string LoginUrl,
    string[] CookieUrls,
    string Accent,
    string Note);

public static class CloudProviders
{
    public static readonly CloudProvider[] All =
    {
        new("lanzou", "蓝奏云", "https://pc.woozooo.com/account.php?action=login",
            new[] { "https://pc.woozooo.com", "https://accounts.woozooo.com", "https://www.lanzou.com", "https://lanzou.com" }, "#2F6BFF", "账号登录"),
        new("pan123", "123 云盘", "https://www.123pan.com/login",
            new[] { "https://www.123pan.com", "https://123pan.com" }, "#3B82F6", "网页登录"),
        new("quark", "夸克网盘", "https://pan.quark.cn/",
            new[] { "https://pan.quark.cn" }, "#00A0FF", "网页登录"),
    };

    public static CloudProvider? Find(string id)
        => All.FirstOrDefault(provider => provider.Id == id);
}

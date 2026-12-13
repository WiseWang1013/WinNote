using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using WinNote.Models;

namespace WinNote;

public sealed class CloudLoginResult
{
    public string CookiesJson { get; set; } = "";
    public string LocalStorageJson { get; set; } = "";
    public string CapturedAt { get; set; } = "";
}

public partial class CloudLoginWindow : Window
{
    private static Task<CoreWebView2Environment>? _environmentTask;
    private static readonly object EnvironmentLock = new();

    private readonly CloudProvider _provider;

    public CloudLoginResult? Result { get; private set; }

    public CloudLoginWindow(CloudProvider provider)
    {
        InitializeComponent();
        _provider = provider;
        Title = "登录 " + provider.Name;
        ProviderName.Text = "登录 " + provider.Name;
        ProviderHint.Text = "登录成功后点「完成登录」，凭据只保存在本机，不会上传。";
        ShowInTaskbar = true;
        Loaded += OnLoaded;
        Closed += (_, _) => Log("closed");
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            Log("loaded");
            Activate();
            Status.Text = "正在启动内置浏览器…";
            var environment = await GetEnvironmentAsync();
            Log("env ready");
            await Browser.EnsureCoreWebView2Async(environment);
            Log("core ready");
            Browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
            Browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
            Browser.CoreWebView2.NavigationCompleted += (_, args) =>
            {
                Log($"nav success={args.IsSuccess} error={args.WebErrorStatus} url={Browser.CoreWebView2.Source}");
                if (!args.IsSuccess)
                {
                    Status.Text = "页面加载失败（" + args.WebErrorStatus + "），检查网络后再试。";
                }
            };
            Browser.CoreWebView2.Navigate(_provider.LoginUrl);
            Log("navigate " + _provider.LoginUrl);
            Status.Text = "请在上方页面登录；登录完成后再点「完成登录」。";
        }
        catch (Exception ex)
        {
            Log("error " + ex);
            Status.Text = "内置浏览器启动失败：" + ex.Message;
        }
    }

    private static Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        lock (EnvironmentLock)
        {
            if (_environmentTask is null || _environmentTask.IsFaulted)
            {
                var dataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WinNote", "LoginBrowser");
                Directory.CreateDirectory(dataDir);
                var options = new CoreWebView2EnvironmentOptions
                {
                    AdditionalBrowserArguments = "--no-first-run",
                };
                if (string.Equals(
                        Environment.GetEnvironmentVariable("WINNOTE_LOGIN_DEBUG"), "1",
                        StringComparison.Ordinal))
                {
                    options.AdditionalBrowserArguments = "--no-first-run --remote-debugging-port=9232";
                }
                _environmentTask = CoreWebView2Environment.CreateAsync(null, dataDir, options);
            }
            return _environmentTask;
        }
    }

    private async void Capture_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Status.Text = "正在读取登录凭据…";
            var cookies = new List<object>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var url in _provider.CookieUrls)
            {
                var list = await Browser.CoreWebView2.CookieManager.GetCookiesAsync(url);
                foreach (var cookie in list)
                {
                    var key = cookie.Name + "|" + cookie.Domain + "|" + cookie.Path;
                    if (!seen.Add(key))
                    {
                        continue;
                    }
                    cookies.Add(new
                    {
                        name = cookie.Name,
                        value = cookie.Value,
                        domain = cookie.Domain,
                        path = cookie.Path,
                        secure = cookie.IsSecure,
                        httpOnly = cookie.IsHttpOnly,
                    });
                }
            }

            if (cookies.Count == 0)
            {
                Status.Text = "还没拿到登录 Cookie，请先在页面里完成登录。";
                return;
            }

            var localStorage = await Browser.CoreWebView2.ExecuteScriptAsync(
                "JSON.stringify(Object.fromEntries(Object.entries(localStorage)))");

            Result = new CloudLoginResult
            {
                CookiesJson = JsonSerializer.Serialize(cookies),
                LocalStorageJson = localStorage,
                CapturedAt = DateTimeOffset.Now.ToString("o"),
            };
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            Status.Text = "抓取失败：" + ex.Message;
        }
    }

    private static void Log(string message)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(AppContext.BaseDirectory, "login.log"),
                DateTime.Now.ToString("HH:mm:ss") + " " + message + Environment.NewLine);
        }
        catch
        {
            // ignored
        }
    }
}

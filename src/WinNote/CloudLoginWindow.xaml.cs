using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using WinNote.Models;
using WinNote.Services;

namespace WinNote;

public sealed class CloudLoginResult
{
    public string CookiesJson { get; set; } = "";
    public string LocalStorageJson { get; set; } = "";
    public string CapturedAt { get; set; } = "";
}

/// <summary>
/// 内置登录窗口（对齐 YunX）：登录成功后自动检测并绑定，底部提供
/// 「自动导入浏览器 Cookie」「手动粘贴」两个兜底入口，右上角是登录说明。
/// </summary>
public partial class CloudLoginWindow : Window
{
    private readonly CloudProvider _provider;
    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _finishHintTimer;
    private string? _dataDir;

    private bool _polling;
    private bool _finished;
    private DateTime _navigationCompletedAt = DateTime.MinValue;

    public CloudLoginResult? Result { get; private set; }

    public CloudLoginWindow(CloudProvider provider)
    {
        InitializeComponent();
        _provider = provider;
        Title = "登录 " + provider.Name;
        ProviderName.Text = provider.Name + "登录";
        ApplyAccent(provider.Accent);
        HelpStep1.Text = "1. 在下方网页里用你的 " + provider.Name + " 账号登录，扫码或账号密码都可以；登录页跳转也会留在这个窗口里。";
        HelpStep2.Text = "2. 登录成功后窗口会自动检测并绑定，不需要再点任何按钮。";
        HelpStep3.Text = "3. 自动检测没反应时：先在 Edge / Chrome 里登录这个网盘并完全关闭浏览器，再点底部「自动导入浏览器 Cookie」；或者点「手动粘贴」把 Cookie 贴进来。";
        HelpStep4.Text = "4. 登录凭据只保存在本机（Windows DPAPI 加密），不会上传到任何服务器。";

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _pollTimer.Tick += async (_, _) => await PollAsync();
        _finishHintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _finishHintTimer.Tick += (_, _) =>
        {
            _finishHintTimer.Stop();
            ManualFinishButton.Visibility = Visibility.Visible;
        };

        Loaded += OnLoaded;
        Closed += (_, _) =>
        {
            _pollTimer.Stop();
            _finishHintTimer.Stop();
            try
            {
                Browser.Dispose();
            }
            catch
            {
                // ignored
            }
            CleanupProfile();
        };
        PreviewKeyDown += OnPreviewKeyDown;
        Log("window created provider=" + provider.Id);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            Log("loaded");
            BringToFront();
            Log("front done");
            SetBanner("正在启动内置浏览器…", false);
            LoadingBar.Visibility = Visibility.Visible;
            Log("ui ready");

            // 先把窗口和提示画出来，再初始化 WebView2；否则控件初始化会占住 UI 线程，
            // 用户看到的就是「窗口半天不出来」。
            Log("paint wait start");
            await Task.Delay(50);
            Log("paint wait done");

            var started = await StartBrowserAsync();
            if (!started)
            {
                return;
            }
            LoadingBar.Visibility = Visibility.Collapsed;
            Log("core ready " + watch.ElapsedMilliseconds + "ms");

            var core = Browser.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NavigationCompleted += OnNavigationCompleted;
            core.SourceChanged += (_, _) => UpdateBackState();
            core.NewWindowRequested += OnNewWindowRequested;

            core.Navigate(_provider.LoginUrl);
            Log("navigate " + _provider.LoginUrl);
            SetBanner("请在下方网页中登录，登录成功后自动检测", false);
            _pollTimer.Start();
            _finishHintTimer.Start();
        }
        catch (Exception ex)
        {
            Log("error " + ex);
            LoadingBar.Visibility = Visibility.Collapsed;
            SetBanner("内置浏览器启动失败：" + ex.Message, true);
        }
    }

    /// <summary>
    /// 启动 WebView2。每个登录窗口都用全新的临时 profile + 新环境：
    /// 上一个窗口关闭后浏览器进程还在收尾，复用旧环境会让 EnsureCoreWebView2Async 卡十几秒。
    /// </summary>
    private async Task<bool> StartBrowserAsync()
    {
        try
        {
            var environment = await CreateEnvironmentAsync();
            Log("env ready");
            var ensure = Browser.EnsureCoreWebView2Async(environment);
            var completed = await Task.WhenAny(ensure, Task.Delay(20000));
            if (completed != ensure)
            {
                Log("ensure timeout");
                LoadingBar.Visibility = Visibility.Collapsed;
                SetBanner("内置浏览器启动超时：关掉窗口再点一次「添加网盘」，或直接用「手动粘贴」导入 Cookie。", true);
                return false;
            }
            await ensure;
            Log("ensure done");
            return true;
        }
        catch (Exception ex)
        {
            Log("browser start error " + ex);
            LoadingBar.Visibility = Visibility.Collapsed;
            SetBanner("内置浏览器启动失败：" + ex.Message, true);
            return false;
        }
    }

    private async Task<CoreWebView2Environment> CreateEnvironmentAsync()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinNote", "LoginBrowser");
        Directory.CreateDirectory(root);
        CleanupOldProfiles(root);
        _dataDir = Path.Combine(root, "p" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(_dataDir);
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
        return await CoreWebView2Environment.CreateAsync(null, _dataDir, options);
    }

    private static void CleanupOldProfiles(string root)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                if ((DateTime.Now - Directory.GetCreationTime(dir)).TotalHours < 24)
                {
                    continue;
                }
                try
                {
                    Directory.Delete(dir, true);
                }
                catch
                {
                    // 被占用就留着下次删
                }
            }
        }
        catch
        {
            // ignored
        }
    }

    private void CleanupProfile()
    {
        var dir = _dataDir;
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            for (var attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    if (!Directory.Exists(dir))
                    {
                        return;
                    }
                    Directory.Delete(dir, true);
                    return;
                }
                catch
                {
                    await Task.Delay(500);
                }
            }
        });
    }

    /// <summary>
    /// 有些网盘的「登录」是 target=_blank 打开新窗口，默认会弹出一个系统窗口，
    /// Cookie 虽然在同一个 profile 里，但用户会以为登录跳出去了；这里统一改在主窗口内打开。
    /// </summary>
    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        Log("new window " + args.Uri);
        try
        {
            Browser.CoreWebView2?.Navigate(args.Uri);
        }
        catch
        {
            // ignored
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        _navigationCompletedAt = DateTime.Now;
        UpdateBackState();
        Log($"nav success={args.IsSuccess} error={args.WebErrorStatus} url={Browser.CoreWebView2?.Source}");
        if (!args.IsSuccess)
        {
            SetBanner("页面加载失败（" + args.WebErrorStatus + "），检查网络后再试。", true);
            return;
        }
        SetBanner("请在下方网页中登录，登录成功后自动检测", false);
    }

    private async Task PollAsync()
    {
        if (_polling || _finished || OverlayVisible || Browser.CoreWebView2 is null)
        {
            return;
        }
        if (_navigationCompletedAt == DateTime.MinValue ||
            (DateTime.Now - _navigationCompletedAt).TotalMilliseconds < 1500)
        {
            return;
        }

        _polling = true;
        try
        {
            var cookies = await ReadCookiesAsync();
            if (cookies.Count == 0)
            {
                return;
            }
            var localStorage = await ReadLocalStorageAsync();
            if (!IsLoggedIn(cookies, localStorage))
            {
                return;
            }

            _finished = true;
            _pollTimer.Stop();
            _finishHintTimer.Stop();
            SetBanner("已检测到登录状态，正在保存凭据…", false);
            Log("login detected cookies=" + cookies.Count);
            await Task.Delay(450);
            await BindAndCloseAsync(cookies, localStorage);
        }
        catch (Exception ex)
        {
            Log("poll error " + ex.Message);
        }
        finally
        {
            _polling = false;
        }
    }

    private async Task<List<CookieRecord>> ReadCookiesAsync()
    {
        var list = new List<CookieRecord>();
        var core = Browser.CoreWebView2;
        if (core is null)
        {
            return list;
        }

        // 登录页经常跳转到 accounts.* / passport.* 之类的新域名，
        // 所以先取这个 profile 下的全部 Cookie，再按网盘域名过滤，避免换域名后就检测不到。
        var items = new List<CoreWebView2Cookie>();
        try
        {
            items = await core.CookieManager.GetCookiesAsync("");
        }
        catch (Exception ex)
        {
            Log("get all cookies failed " + ex.Message);
        }

        if (items.Count == 0)
        {
            // 某些 WebView2 版本传空 uri 取不到全部 Cookie，退回按登录网址逐个取。
            foreach (var url in _provider.CookieUrls)
            {
                try
                {
                    items.AddRange(await core.CookieManager.GetCookiesAsync(url));
                }
                catch (Exception ex)
                {
                    Log("get cookies failed " + url + " " + ex.Message);
                }
            }
        }

        Log("cookies read total=" + items.Count);

        var suffixes = BrowserCookies.Domains(_provider.Id);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cookie in items)
        {
            if (string.IsNullOrEmpty(cookie.Value) || !DomainMatches(cookie.Domain, suffixes))
            {
                continue;
            }
            var key = cookie.Name + "|" + cookie.Domain + "|" + cookie.Path;
            if (!seen.Add(key))
            {
                continue;
            }
            list.Add(new CookieRecord
            {
                Name = cookie.Name,
                Value = cookie.Value,
                Domain = cookie.Domain,
                Path = cookie.Path,
                Secure = cookie.IsSecure,
                HttpOnly = cookie.IsHttpOnly,
            });
        }
        return list;
    }

    private static bool DomainMatches(string cookieDomain, string[] suffixes)
    {
        if (suffixes.Length == 0)
        {
            return true;
        }
        var domain = cookieDomain.TrimStart('.');
        foreach (var suffix in suffixes)
        {
            if (domain.Equals(suffix, StringComparison.OrdinalIgnoreCase) ||
                domain.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private async Task<string> ReadLocalStorageAsync()
    {
        try
        {
            var raw = await Browser.CoreWebView2.ExecuteScriptAsync(
                "JSON.stringify(Object.fromEntries(Object.entries(localStorage)))");
            return raw ?? "";
        }
        catch
        {
            return "";
        }
    }

    private bool IsLoggedIn(List<CookieRecord> cookies, string localStorage)
    {
        var names = BrowserCookies.LoginCookieNames(_provider.Id);
        if (names.Length > 0)
        {
            // 必需键要全部出现（蓝奏云是 ylogin + phpdisk_info，
            // 只出现一个时服务端拿不到 uid/vei，等于没登录）
            return names.All(name => cookies.Any(cookie =>
                cookie.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
        }

        var lowered = localStorage.ToLowerInvariant();
        var hasToken = lowered.Contains("\"token\"") ||
                       lowered.Contains("access_token") ||
                       lowered.Contains("refresh_token") ||
                       lowered.Contains("\"userinfo\"");
        return cookies.Count >= 3 && hasToken;
    }

    private async void ImportBrowserCookies_Click(object sender, RoutedEventArgs e)
    {
        if (_finished)
        {
            return;
        }

        var browserId = BrowserCookies.DefaultBrowserId();
        var browserName = BrowserCookies.DefaultBrowserName(browserId);
        ImportButton.IsEnabled = false;
        SetBanner("正在读取 " + browserName + " 的登录 Cookie…", false);
        try
        {
            var found = await Task.Run(() => BrowserCookies.Read(browserId, BrowserCookies.Domains(_provider.Id)));
            var names = BrowserCookies.LoginCookieNames(_provider.Id);
            var usable = found
                .Where(cookie => !string.IsNullOrWhiteSpace(cookie.Value))
                .Where(cookie => names.Length == 0 ||
                                 names.Contains(cookie.Name, StringComparer.OrdinalIgnoreCase))
                .Select(cookie => new CookieRecord
                {
                    Name = cookie.Name,
                    Value = cookie.Value,
                    Domain = cookie.Domain,
                    Path = cookie.Path,
                    Secure = cookie.Secure,
                    HttpOnly = cookie.HttpOnly,
                })
                .ToList();

            Log("browser import browser=" + browserId + " cookies=" + found.Count + " usable=" + usable.Count);
            var missing = names
                .Where(name => !usable.Any(cookie => cookie.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            if (missing.Length > 0)
            {
                SetBanner("读到的 Cookie 里缺少 " + string.Join("、", missing) +
                          "：先在 " + browserName + " 里登录并完全关闭浏览器，或改用「手动粘贴」。", true);
                return;
            }

            _finished = true;
            _pollTimer.Stop();
            _finishHintTimer.Stop();
            Log("bind from browser cookies=" + usable.Count);
            await BindAndCloseAsync(usable, "");
        }
        catch (Exception ex)
        {
            Log("browser import error " + ex);
            SetBanner("读取浏览器 Cookie 失败：" + ex.Message, true);
        }
        finally
        {
            ImportButton.IsEnabled = true;
        }
    }

    private void OpenManual_Click(object sender, RoutedEventArgs e)
    {
        Log("manual click");
        HelpOverlay.Visibility = Visibility.Collapsed;
        ManualError.Visibility = Visibility.Collapsed;
        ManualOverlay.Visibility = Visibility.Visible;
        Browser.Visibility = Visibility.Collapsed;
        ManualBox.Focus();
        ManualBox.SelectAll();
    }

    private void CloseManual_Click(object sender, RoutedEventArgs e)
    {
        HideManualOverlay();
    }

    private void HideManualOverlay()
    {
        ManualOverlay.Visibility = Visibility.Collapsed;
        SyncBrowserVisibility();
    }

    private void SyncBrowserVisibility()
    {
        Browser.Visibility = OverlayVisible ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ManualBind_Click(object sender, RoutedEventArgs e)
    {
        if (_finished)
        {
            return;
        }

        var parsed = ParseCookies(ManualBox.Text ?? "");
        if (parsed.Count == 0)
        {
            ShowManualError("没有解析到 Cookie，格式应为 name=value; name2=value2，也可以直接粘贴 Cookie 请求头。");
            return;
        }

        var names = BrowserCookies.LoginCookieNames(_provider.Id);
        var missing = names
            .Where(name => !parsed.Any(cookie => cookie.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (missing.Length > 0)
        {
            ShowManualError("这段 Cookie 里缺少 " + string.Join(" / ", missing) + "，不是完整的登录 Cookie。");
            return;
        }

        _finished = true;
        _pollTimer.Stop();
        _finishHintTimer.Stop();
        Log("bind from manual cookies=" + parsed.Count);
        await BindAndCloseAsync(parsed, "");
    }

    private void ShowManualError(string message)
    {
        ManualError.Text = message;
        ManualError.Visibility = Visibility.Visible;
    }

    private async void ManualFinish_Click(object sender, RoutedEventArgs e)
    {
        if (_finished)
        {
            return;
        }
        var cookies = await ReadCookiesAsync();
        Log("manual finish cookies=" + cookies.Count + " url=" + (Browser.CoreWebView2?.Source ?? ""));
        if (cookies.Count == 0)
        {
            SetBanner("还没读到任何 Cookie。确认网页里已经登录成功，再点「已登录？手动完成」。", true);
            return;
        }
        _finished = true;
        _pollTimer.Stop();
        _finishHintTimer.Stop();
        await BindAndCloseAsync(cookies, await ReadLocalStorageAsync());
    }

    private void Help_Click(object sender, RoutedEventArgs e)
    {
        Log("help click");
        ManualOverlay.Visibility = Visibility.Collapsed;
        HelpOverlay.Visibility = Visibility.Visible;
        Browser.Visibility = Visibility.Collapsed;
        Log("help shown overlay=" + HelpOverlay.Visibility + " browser=" + Browser.Visibility);
    }

    private void CloseHelp_Click(object sender, RoutedEventArgs e)
    {
        HelpOverlay.Visibility = Visibility.Collapsed;
        SyncBrowserVisibility();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Browser.CoreWebView2?.CanGoBack == true)
            {
                Browser.CoreWebView2.GoBack();
            }
        }
        catch
        {
            // ignored
        }
    }

    private void UpdateBackState()
    {
        var canGoBack = Browser.CoreWebView2?.CanGoBack == true;
        BackButton.IsEnabled = canGoBack;
    }

    private bool OverlayVisible =>
        HelpOverlay.Visibility == Visibility.Visible || ManualOverlay.Visibility == Visibility.Visible;

    private bool _validating;
    private DateTime _nextValidationAt = DateTime.MinValue;

    /// <summary>
    /// 绑定并关窗。蓝奏云先按 YunX 的做法校验一次登录态（能不能拿到 uid/vei），
    /// 校验不过就不保存，避免把过期 Cookie 存进去之后上传才发现。
    /// </summary>
    private async Task BindAndCloseAsync(List<CookieRecord> cookies, string localStorageJson)
    {
        if (_provider.Id == "lanzou")
        {
            if (_validating || DateTime.Now < _nextValidationAt)
            {
                ResumeAfterValidationFailure();
                return;
            }
            _validating = true;
            try
            {
                SetBanner("正在校验蓝奏云登录态…", false);
                var probe = JsonSerializer.Serialize(cookies.Select(cookie => new
                {
                    name = cookie.Name,
                    value = cookie.Value,
                    domain = cookie.Domain,
                    path = cookie.Path,
                }));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var test = await LanzouCloudClient.TestAsync(
                    LanzouCloudClient.CookieHeader(probe), timeout.Token);
                if (!test.Ok)
                {
                    Log("validate failed " + test.Error);
                    _nextValidationAt = DateTime.Now.AddSeconds(10);
                    SetBanner("蓝奏云登录态校验失败：" + (test.Error ?? "请确认已在网页里登录成功。"), true);
                    ResumeAfterValidationFailure();
                    return;
                }
                Log("validate ok");
            }
            finally
            {
                _validating = false;
            }
        }

        var payload = cookies.Select(cookie => new
        {
            name = cookie.Name,
            value = cookie.Value,
            domain = cookie.Domain,
            path = cookie.Path,
            secure = cookie.Secure,
            httpOnly = cookie.HttpOnly,
        }).ToList();

        Result = new CloudLoginResult
        {
            CookiesJson = JsonSerializer.Serialize(payload),
            LocalStorageJson = localStorageJson,
            CapturedAt = DateTimeOffset.Now.ToString("o"),
        };

        try
        {
            DialogResult = true;
        }
        catch
        {
            // 非 ShowDialog 打开时没有 DialogResult
        }
        Close();
    }

    private void ResumeAfterValidationFailure()
    {
        _finished = false;
        if (!_pollTimer.IsEnabled)
        {
            _pollTimer.Start();
        }
        if (!_finishHintTimer.IsEnabled)
        {
            _finishHintTimer.Start();
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        if (ManualOverlay.Visibility == Visibility.Visible)
        {
            HideManualOverlay();
            e.Handled = true;
            return;
        }
        if (HelpOverlay.Visibility == Visibility.Visible)
        {
            HelpOverlay.Visibility = Visibility.Collapsed;
            SyncBrowserVisibility();
            e.Handled = true;
            return;
        }
        if (!_finished)
        {
            Close();
            e.Handled = true;
        }
    }

    private void SetBanner(string text, bool warn)
    {
        BannerText.Text = text;
        BannerIcon.Foreground = warn
            ? new SolidColorBrush(Color.FromRgb(0xC2, 0x41, 0x0C))
            : (Brush)Resources["AccentBrush"];
        Banner.Background = warn
            ? new SolidColorBrush(Color.FromRgb(0xFF, 0xF4, 0xEA))
            : new SolidColorBrush(Color.FromRgb(0xF1, 0xF4, 0xF9));
    }

    private void ApplyAccent(string hex)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color color)
            {
                Resources["AccentBrush"] = new SolidColorBrush(color);
            }
        }
        catch
        {
            // ignored
        }
    }

    private static List<CookieRecord> ParseCookies(string text)
    {
        var result = new List<CookieRecord>();
        text = (text ?? "").Trim();
        if (text.Length == 0)
        {
            return result;
        }

        if (text.StartsWith("[", StringComparison.Ordinal))
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                foreach (var element in document.RootElement.EnumerateArray())
                {
                    var name = ReadJsonString(element, "name");
                    var value = ReadJsonString(element, "value");
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(value))
                    {
                        continue;
                    }
                    result.Add(new CookieRecord
                    {
                        Name = name.Trim(),
                        Value = value.Trim(),
                        Domain = ReadJsonString(element, "domain").Trim(),
                        Path = string.IsNullOrWhiteSpace(ReadJsonString(element, "path"))
                            ? "/"
                            : ReadJsonString(element, "path"),
                    });
                }
                if (result.Count > 0)
                {
                    return result;
                }
            }
            catch
            {
                // 不是 JSON，按请求头解析
            }
        }

        if (text.StartsWith("cookie", StringComparison.OrdinalIgnoreCase))
        {
            var colon = text.IndexOf(':');
            if (colon >= 0)
            {
                text = text[(colon + 1)..];
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in text.Split(new[] { ';', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var index = part.IndexOf('=');
            if (index <= 0)
            {
                continue;
            }
            var name = part[..index].Trim().Trim('"');
            var value = part[(index + 1)..].Trim().Trim('"');
            if (name.Length == 0 || value.Length == 0)
            {
                continue;
            }
            if (name.Equals("path", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("domain", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("expires", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("max-age", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("samesite", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("secure", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("httponly", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!seen.Add(name))
            {
                continue;
            }
            result.Add(new CookieRecord { Name = name, Value = value, Domain = "", Path = "/" });
        }
        return result;
    }

    private static string ReadJsonString(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            return property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString() ?? ""
                : "";
        }
        return "";
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>
    /// 登录窗口是主窗口的模态子窗口，偶尔会被主窗口压在后面；
    /// 这里强制顶到最前面，避免用户以为「窗口没打开」。
    /// </summary>
    private void BringToFront()
    {
        try
        {
            Activate();
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero)
            {
                SetForegroundWindow(handle);
            }
        }
        catch
        {
            // ignored
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
                // ignored
            }
        }
    }

    private void BtnMin_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private sealed class CookieRecord
    {
        public string Name { get; init; } = "";
        public string Value { get; init; } = "";
        public string Domain { get; init; } = "";
        public string Path { get; init; } = "/";
        public bool Secure { get; init; }
        public bool HttpOnly { get; init; }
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


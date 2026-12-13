using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using WinNote.Models;
using WinNote.Services;

namespace WinNote;

public partial class BrowserLoginWindow : Window
{
    private readonly CloudProvider _provider;
    private readonly DispatcherTimer _timer;
    private readonly DateTime _deadline = DateTime.Now.AddMinutes(5);
    private bool _busy;

    public CloudLoginResult? Result { get; private set; }

    public BrowserLoginWindow(CloudProvider provider)
    {
        InitializeComponent();
        _provider = provider;
        var browserId = BrowserCookies.DefaultBrowserId();
        var browserName = BrowserCookies.DefaultBrowserName(browserId);
        Title = "登录 " + provider.Name;
        TitleText.Text = "在 " + browserName + " 里登录 " + provider.Name;
        HintText.Text = "已用系统默认浏览器（" + browserName + "）打开官网。登录完成后请完全关闭浏览器，WinNote 会自动读取登录状态。";
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _timer.Tick += (_, _) => Poll();
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private void Poll()
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        try
        {
            if (DateTime.Now > _deadline)
            {
                StatusText.Text = "等待超时。可以关掉窗口重新点「添加网盘」。";
                _timer.Stop();
                return;
            }

            var domains = BrowserCookies.Domains(_provider.Id);
            var cookies = BrowserCookies.Read(BrowserCookies.DefaultBrowserId(), domains);
            var required = BrowserCookies.RequiredCookie(_provider.Id);
            var hit = required.Length > 0
                ? cookies.Any(cookie => cookie.Name == required)
                : cookies.Count > 0;
            Log("poll provider=" + _provider.Id + " cookies=" + cookies.Count + " required=" + required + " hit=" + hit);
            if (!hit)
            {
                var browserId = BrowserCookies.DefaultBrowserId();
                var browserName = BrowserCookies.DefaultBrowserName(browserId);
                StatusText.Text = BrowserCookies.IsLocked(browserId)
                    ? "已经登录的话，请先完全关闭 " + browserName + "；关闭后 WinNote 会自动读取，不用重新登录。"
                    : "等待登录…已读取 " + cookies.Count + " 个相关 Cookie，登录完成后会自动绑定。";
                return;
            }

            var payload = cookies.Select(cookie => new
            {
                name = cookie.Name,
                value = cookie.Value,
                domain = cookie.Domain,
                path = cookie.Path,
            });
            Result = new CloudLoginResult
            {
                CookiesJson = JsonSerializer.Serialize(payload),
                LocalStorageJson = "",
                CapturedAt = DateTimeOffset.Now.ToString("o"),
            };
            _timer.Stop();
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            StatusText.Text = "读取浏览器 Cookie 失败：" + ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        DialogResult = false;
        Close();
    }

    private void Manual_Click(object sender, RoutedEventArgs e)
    {
        ManualPanel.Visibility = Visibility.Visible;
        _timer.Stop();
        StatusText.Text = "已暂停自动读取。粘贴 Cookie 后点「用这段 Cookie 绑定」。";
        ManualBox.Focus();
    }

    private void ConfirmManual_Click(object sender, RoutedEventArgs e)
    {
        var text = ManualBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            StatusText.Text = "先粘贴 Cookie。";
            return;
        }
        var cookies = new List<BrowserCookie>();
        foreach (var part in text.Split(';'))
        {
            var index = part.IndexOf('=');
            if (index <= 0)
            {
                continue;
            }
            var name = part[..index].Trim();
            var value = part[(index + 1)..].Trim();
            if (name.Length == 0)
            {
                continue;
            }
            cookies.Add(new BrowserCookie { Name = name, Value = value, Domain = "" });
        }
        if (cookies.Count == 0)
        {
            StatusText.Text = "没解析到 Cookie，格式应该是 name=value; name2=value2。";
            return;
        }
        var required = BrowserCookies.RequiredCookie(_provider.Id);
        if (required.Length > 0 && cookies.All(cookie => cookie.Name != required))
        {
            StatusText.Text = "这段 Cookie 里没有 " + required + "，可能不是登录后的 Cookie。";
            return;
        }

        var payload = cookies.Select(cookie => new
        {
            name = cookie.Name,
            value = cookie.Value,
            domain = cookie.Domain,
            path = "/",
        });
        Result = new CloudLoginResult
        {
            CookiesJson = JsonSerializer.Serialize(payload),
            LocalStorageJson = "",
            CapturedAt = DateTimeOffset.Now.ToString("o"),
        };
        DialogResult = true;
        Close();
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

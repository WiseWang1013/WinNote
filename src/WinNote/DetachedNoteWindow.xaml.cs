using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using WinNote.Models;

namespace WinNote;

public partial class DetachedNoteWindow : Window
{
    private readonly MainWindow _owner;
    private readonly string _noteId;
    private readonly CoreWebView2Environment _environment;
    private readonly string _webDir;

    public DetachedNoteWindow(MainWindow owner, string noteId, CoreWebView2Environment environment, string webDir)
    {
        InitializeComponent();
        _owner = owner;
        _noteId = noteId;
        _environment = environment;
        _webDir = webDir;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    public string NoteId => _noteId;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await Web.EnsureCoreWebView2Async(_environment);
            var core = Web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("app.local", _webDir, CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping("media.local", _owner.StoreImagesDir, CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping("files.local", _owner.StoreFilesDir, CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping("appearance.local", _owner.StoreAppearanceDir, CoreWebView2HostResourceAccessKind.Allow);

            var settings = core.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsPinchZoomEnabled = false;
            settings.IsSwipeNavigationEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsBuiltInErrorPageEnabled = false;

            core.WebMessageReceived += OnWebMessageReceived;
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.NavigationCompleted += (_, _) => Dispatcher.BeginInvoke(() => Web.Focus());
            var theme = _owner.CurrentTheme;
            var style = _owner.CurrentStyle;
            core.Navigate($"https://app.local/detached.html?noteId={Uri.EscapeDataString(_noteId)}&theme={Uri.EscapeDataString(theme)}&style={Uri.EscapeDataString(style)}");
        }
        catch (Exception ex)
        {
            MessageBox.Show("独立便签窗口初始化失败：" + ex.Message, "WinNote", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var message = JsonSerializer.Deserialize<MainWindow.BridgeMessage>(e.WebMessageAsJson, JsonDefaults.Options);
            if (message is null || string.IsNullOrWhiteSpace(message.Cmd))
            {
                return;
            }

            switch (message.Cmd)
            {
                case "getNote":
                {
                    var data = _owner.GetDetachedNote(_noteId);
                    Reply(message.Id, data is not null, data, "找不到这条笔记");
                    break;
                }
                case "saveDetachedNote":
                {
                    var note = message.Payload.Deserialize<Note>(JsonDefaults.Options);
                    if (note is null)
                    {
                        Reply(message.Id, false, null, "笔记内容无效");
                        break;
                    }
                    var data = _owner.SaveDetachedNote(_noteId, note);
                    Reply(message.Id, data is not null, data, "保存失败");
                    break;
                }
                case "returnToMain":
                    _owner.ReturnFromDetached(_noteId, this);
                    Reply(message.Id, true, null, null);
                    break;
                case "openSync":
                    _owner.OpenSyncSheetFromDetached();
                    Reply(message.Id, true, null, null);
                    break;
                case "closeDetached":
                    Close();
                    break;
                default:
                    Reply(message.Id, false, null, "未知命令");
                    break;
            }
        }
        catch (Exception ex)
        {
            Reply(0, false, null, ex.Message);
        }
    }

    private void Reply(long id, bool ok, object? data, string? error)
    {
        if (Web.CoreWebView2 is null)
        {
            return;
        }

        var payload = JsonSerializer.Serialize(new
        {
            id,
            ok,
            data,
            error,
        }, JsonDefaults.Options);
        Web.CoreWebView2.PostWebMessageAsJson(payload);
    }

    public void NotifyNoteChanged(object note)
    {
        if (Web.CoreWebView2 is null)
        {
            return;
        }
        Web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            @event = "noteChanged",
            note,
        }, JsonDefaults.Options));
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _owner.DetachedWindowClosed(this);
    }
}

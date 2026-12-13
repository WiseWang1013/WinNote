using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace WinNote;

public partial class App : Application
{
    private static Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        _singleInstance = new Mutex(true, "WinNote.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            MessageBox.Show(
                "备忘录已经在运行中，请从任务栏切换到已打开的窗口。",
                "备忘录",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                try
                {
                    MessageBox.Show(ex.ToString(), "备忘录", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                catch
                {
                    // ignored
                }
            }
        };

        if (Services.SelfDeployService.TrySelfDeploy())
        {
            Shutdown();
            return;
        }

        if (Environment.GetEnvironmentVariable("WINNOTE_AUTO_LOGIN") == "1")
        {
            var count = 1;
            _ = int.TryParse(Environment.GetEnvironmentVariable("WINNOTE_AUTO_LOGIN_COUNT"), out count);
            if (count < 1)
            {
                count = 1;
            }
            ScheduleTestLogin(3, count);
        }
    }

    /// <summary>
    /// 仅测试用：WINNOTE_AUTO_LOGIN=1 时自动打开内置登录窗口；
    /// WINNOTE_AUTO_LOGIN_COUNT 大于 1 时会连续开关多次，方便测启动耗时。
    /// </summary>
    private void ScheduleTestLogin(int delaySeconds, int remaining)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(delaySeconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (MainWindow is MainWindow window)
            {
                window.OpenTestLogin();
            }
            if (remaining > 1)
            {
                ScheduleTestLogin(2, remaining - 1);
            }
        };
        timer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _singleInstance?.ReleaseMutex();
        }
        catch
        {
            // ignored
        }

        _singleInstance?.Dispose();
        _singleInstance = null;
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "备忘录", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}

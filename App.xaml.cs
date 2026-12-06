using NiceDockCad.Core.Helpers;
using NiceDockCad.Core.Services;
using System.IO;
using System.IO.Pipes;
using System.Windows;
using System.Windows.Threading;

namespace NiceDockCad
{
    /// <summary>
    /// 应用入口：全局异常兜底 + 单实例。
    /// </summary>
    public partial class App : Application
    {
        private const string MutexName = "NiceDockCad.SingleInstance.Mutex";
        private const string PipeName = "NiceDockCad.ShowWindow.Pipe";

        private static Mutex? _singleInstanceMutex;
        private static CancellationTokenSource? _pipeCts;
        private static LoggerService? _bootstrapLogger;

        /// <summary>启动期唯一的日志实例；MainWindow 复用它，避免两个 StreamWriter 写同一文件。</summary>
        public static LoggerService BootstrapLogger
            => _bootstrapLogger ??= new LoggerService(Path.Combine(PathHelper.AppDataDir, "Logs"));

        protected override void OnStartup(StartupEventArgs e)
        {
            // 1. 最早阶段绑定日志门面：MainWindow 构造前的任何异常也要能落盘
            try
            {
                _bootstrapLogger = new LoggerService(Path.Combine(PathHelper.AppDataDir, "Logs"));
                AppLog.Initialize(_bootstrapLogger);
            }
            catch { /* 日志目录不可用时退化为无日志，不能阻断启动 */ }

            // 2. 三层异常兜底（Dispatcher / AppDomain / 未观察 Task）
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

            // 3. 单实例：多进程会争抢全局热键、托盘图标，并并发写同一份配置
            _singleInstanceMutex = new Mutex(true, MutexName, out bool createdNew);
            if (!createdNew)
            {
                NotifyExistingInstance();
                Shutdown();
                return;
            }
            StartShowPipeServer();
            AppLog.Info(LogCategory.System, $"应用启动｜版本={AppInfo.Version}｜单实例互斥已获取");
            // #20：亚克力判定此前无任何启动日志，版本误判（OSVersion 被兼容层压到 build 9200）
            // 只能靠猜。这里把「OSVersion 报告值 / 注册表探测值 / 阈值 / 结论」一次写全。
            AppLog.Info(LogCategory.System,
                $"亚克力支持检测｜OSVersion.Build={Environment.OSVersion.Version.Build}" +
                $"｜注册表探测={AcrylicService.DetectedBuild}｜阈值={AcrylicService.MinSupportedBuild}" +
                $"｜结论={(AcrylicService.IsSupported ? "支持" : "不支持，已退回实色底")}");

            base.OnStartup(e);

            // StartupUri 已从 App.xaml 移除：第二个实例在 Shutdown 后不得再创建主窗口，
            // 因此由这里在确认「本进程是唯一实例」后显式创建。
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _pipeCts?.Cancel();
            _pipeCts?.Dispose();
            _bootstrapLogger?.Dispose();
            try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
            _singleInstanceMutex?.Dispose();
            base.OnExit(e);
        }

        #region 异常兜底
        private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            AppLog.Error(LogCategory.System, "UI 线程未处理异常", e.Exception);
            // 记录后尽力继续运行：停靠栏常驻，直接退出会让用户未保存的布局/配置丢失。
            // 日志保留完整堆栈，便于事后定位；严重状态不一致仍可通过托盘「退出」重启。
            e.Handled = true;
        }

        private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            var ex = e.ExceptionObject as Exception
                     ?? new Exception(e.ExceptionObject?.ToString() ?? "未知异常对象");
            AppLog.Error(LogCategory.System, "非 UI 线程未处理异常", ex);
        }

        private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            AppLog.Error(LogCategory.System, "未观察的 Task 异常", e.Exception);
            e.SetObserved();
        }
        #endregion

        #region 单实例唤醒
        private static void NotifyExistingInstance()
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                client.Connect(1000);
                using var writer = new StreamWriter(client) { AutoFlush = true };
                writer.WriteLine("show");
            }
            catch { /* 已有实例无响应时静默退出 */ }
        }

        private static void StartShowPipeServer()
        {
            _pipeCts = new CancellationTokenSource();
            var token = _pipeCts.Token;
            _ = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                        await server.WaitForConnectionAsync(token);
                        using var reader = new StreamReader(server);
                        await reader.ReadLineAsync();
                        await Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            var window = Application.Current.MainWindow;
                            if (window == null) return;
                            if (!window.IsVisible) window.Show();
                            window.WindowState = WindowState.Normal;
                            window.Activate();
                        });
                    }
                    catch (OperationCanceledException) { break; }
                    catch { /* 单次管道异常不影响后续监听 */ }
                }
            }, token);
        }
        #endregion
    }
}

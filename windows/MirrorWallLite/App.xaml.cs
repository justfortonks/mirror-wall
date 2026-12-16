using System.Windows;

namespace MirrorWall;

public partial class App : Application
{
    private readonly Mutex instance = new(false, Instance.AppMutex);
    private readonly EventWaitHandle show = new(false, EventResetMode.AutoReset, Instance.ShowEvent);
    private RegisteredWaitHandle? listener;
    private LiteWindow? viewer;
    private bool selfTest;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        selfTest = e.Args.Contains("--self-test");
        if (selfTest)
        {
            TestLog.Write("Starting Lite viewer.");
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception error)
                    TestLog.Write($"Unhandled {error.GetBaseException().GetType().Name}: {error.GetBaseException().Message}");
            };
        }
        if (!Instance.Take(instance))
        {
            if (selfTest) TestLog.Write("Another viewer is running.");
            Instance.Activate();
            Shutdown(selfTest ? 1 : 0);
            return;
        }

        Native.KeepAwake(true);
        viewer = new LiteWindow(selfTest);
        MainWindow = viewer;
        viewer.Closed += (_, _) => viewer.Stop();
        listener = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (viewer.WindowState == WindowState.Minimized) viewer.WindowState = WindowState.Normal;
            viewer.Activate();
        }), null, Timeout.Infinite, false);
        viewer.Show();
        viewer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        listener?.Unregister(null);
        if (viewer != null)
        {
            viewer.Stop();
            Native.KeepAwake(false);
            if (selfTest) e.ApplicationExitCode = viewer.Passed ? 0 : 1;
        }
        show.Dispose();
        instance.Dispose();
        base.OnExit(e);
    }
}

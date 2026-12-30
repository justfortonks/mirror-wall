using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xunit.Abstractions;

namespace MirrorWall.WpfTests;

public class ThemeChangeGuardTests(ITestOutputHelper output)
{
    private const uint WmSettingChange = 0x001A;
    // Distinguishes our nested send from the first send and any real settings broadcasts.
    private const uint NestedSetting = 0x7FFE;

    [Fact]
    public async Task ReplaysNestedSettingsChangeAfterWpfFinishesUpdatingStyles()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sta = new Thread(() =>
        {
            try
            {
                // WPF allows only one Application, so use a fresh window for each run.
                var app = new Application { ThemeMode = ThemeMode.System, ShutdownMode = ShutdownMode.OnExplicitShutdown };
                try
                {
                    var baseline = SendNestedChange(app, useGuard: false);
                    output.WriteLine($"Without the guard, the style callback fired: {baseline.StyleChanged}; "
                        + $"nested messages before the first send returned: {baseline.NestedBeforeReturn}; "
                        + $"by dispatcher idle: {baseline.NestedAfterIdle.Count}; "
                        + $"dispatcher exceptions: {baseline.Errors.Count}.");
                    foreach (var error in baseline.Errors) output.WriteLine(error.ToString());

                    var guarded = SendNestedChange(app, useGuard: true);
                    Assert.True(guarded.StyleChanged, "WPF never invoked the ScrollViewer's style change callback.");
                    Assert.Empty(guarded.Errors);
                    Assert.Equal(0, guarded.NestedBeforeReturn);
                    Assert.Equal(nint.Zero, Assert.Single(guarded.NestedAfterIdle));
                }
                finally
                {
                    app.Shutdown();
                    PumpUntilIdle();
                    app.Dispatcher.InvokeShutdown();
                }
                completion.SetResult();
            }
            catch (Exception error)
            {
                completion.SetException(error);
            }
        }) { IsBackground = true };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        // Also bounds the test if WPF gets stuck inside a same-thread SendMessage.
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static Outcome SendNestedChange(Application app, bool useGuard)
    {
        var errors = new List<Exception>();
        DispatcherUnhandledExceptionEventHandler recordError = (_, e) =>
        {
            errors.Add(e.Exception);
            e.Handled = true;
        };
        app.DispatcherUnhandledException += recordError;
        var scrollViewer = new ScrollViewer { Content = "Theme change test" };
        var window = new Window { ThemeMode = ThemeMode.Dark, Content = scrollViewer, Width = 300, Height = 200 };
        try
        {
            window.Show();
            PumpUntilIdle();
            var notifyWindow = FindNotifyWindow();
            Assert.NotEqual(nint.Zero, notifyWindow);

            // Install this first so it only sees messages the guard lets through to WPF.
            var nestedMessages = new List<nint>();
            SubclassProc observe = (hwnd, message, wParam, lParam, _, _) =>
            {
                if (message == WmSettingChange && wParam == NestedSetting) nestedMessages.Add(lParam);
                return DefSubclassProc(hwnd, message, wParam, lParam);
            };
            Assert.True(SetWindowSubclass(notifyWindow, observe, 0, 0));
            try
            {
                if (useGuard)
                {
                    ThemeChangeGuard.Install();
                    ThemeChangeGuard.Install();
                }

                bool styleChanged = false;
                var style = DependencyPropertyDescriptor.FromProperty(FrameworkElement.StyleProperty, typeof(ScrollViewer));
                EventHandler sendNested = (_, _) =>
                {
                    if (styleChanged) return;
                    styleChanged = true;
                    var section = Marshal.StringToHGlobalUni("Mirror Wall WPF test");
                    try { SendMessage(notifyWindow, WmSettingChange, NestedSetting, section); }
                    finally { Marshal.FreeHGlobal(section); }
                };
                style.AddValueChanged(scrollViewer, sendNested);
                try
                {
                    SendMessage(notifyWindow, WmSettingChange, 0, 0);
                    int nestedBeforeReturn = nestedMessages.Count;
                    PumpUntilIdle();
                    return new Outcome(styleChanged, nestedBeforeReturn, nestedMessages, errors);
                }
                finally
                {
                    style.RemoveValueChanged(scrollViewer, sendNested);
                }
            }
            finally
            {
                RemoveWindowSubclass(notifyWindow, observe, 0);
            }
        }
        finally
        {
            window.Close();
            app.DispatcherUnhandledException -= recordError;
        }
    }

    private static void PumpUntilIdle()
    {
        var idle = Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(DispatcherOperationStatus.Completed, idle.Wait(TimeSpan.FromSeconds(5)));
    }

    private static nint FindNotifyWindow()
    {
        nint notifyWindow = 0;
        var title = new StringBuilder(64);
        EnumThreadWindows(GetCurrentThreadId(), (hwnd, _) =>
        {
            GetWindowText(hwnd, title, title.Capacity);
            if (title.ToString() != "SystemResourceNotifyWindow") return true;
            notifyWindow = hwnd;
            return false;
        }, 0);
        return notifyWindow;
    }

    private sealed record Outcome(bool StyleChanged, int NestedBeforeReturn, IReadOnlyList<nint> NestedAfterIdle,
        IReadOnlyList<Exception> Errors);

    private delegate bool EnumWindowProc(nint window, nint lParam);
    private delegate nint SubclassProc(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint threadId, EnumWindowProc callback, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessage(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MirrorWall.Core;

namespace MirrorWall.Tests;

public sealed class PresenterViewTests
{
    [Fact]
    public async Task OpensPresenterViewAndBetaNotesOnTheSameDispatcher()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sta = new Thread(() =>
        {
            try
            {
                RunWindows();
                completion.SetResult();
            }
            catch (Exception error)
            {
                completion.SetException(error);
            }
        }) { IsBackground = true };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    private static void RunWindows()
    {
        var data = Directory.CreateTempSubdirectory("mirror-wall-wpf-");
        AppPaths.DataDirectoryOverride = data.FullName;
        try
        {
            var app = new App(startServices: false);
            var dispatcherErrors = new List<Exception>();
            app.DispatcherUnhandledException += (_, e) =>
            {
                dispatcherErrors.Add(e.Exception);
                e.Handled = true;
            };
            app.InitializeComponent();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var windows = app.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    Assert.IsType<FontFamily>(app.Resources["Icons"]);
                    Assert.IsType<Style>(app.Resources["IconButton"]);
                    await ShowPresenterViews();
                    await ShowBetaNotes();
                    await AtIdle();
                }
                finally
                {
                    app.Shutdown();
                }
            }).Task.Unwrap();
            app.Run();
            windows.GetAwaiter().GetResult();
            Assert.Empty(dispatcherErrors);
        }
        finally
        {
            AppPaths.DataDirectoryOverride = null;
            data.Delete(recursive: true);
        }
    }

    private static async Task ShowPresenterViews()
    {
        var settings = Settings.Current;
        settings.Slots = [];
        // The real readiness watcher can find a screen without starting a capture or a receiver.
        var screen = WindowCatalog.Screens().FirstOrDefault();
        Assert.NotNull(screen);
        const string screenKey = "test-screen";
        settings.StageWindows = new() { [screenKey] = screen.ToRemembered() };
        var current = new SavedStageLayout(Guid.NewGuid(), "Current scene", new());
        var locked = new SavedStageLayout(Guid.NewGuid(), "Locked scene", new(), Locked: true);
        var ready = new SavedStageLayout(Guid.NewGuid(), "Screen scene", new()
        {
            Items = [StageItem.Create(StageSourceKind.Window, screenKey, "Runner screen")],
        });
        var empty = new SavedStageLayout(Guid.NewGuid(), "Blank scene", new());
        var missing = new SavedStageLayout(Guid.NewGuid(), "Missing sources", new()
        {
            Items =
            [
                StageItem.Create(StageSourceKind.Phone, "99", "Waiting phone"),
                StageItem.Create(StageSourceKind.Window, "missing-window", "Waiting window"),
            ],
        });
        SavedStageLayout[] scenes = [current, locked, ready, empty, missing];
        settings.StageScenes = scenes.ToList();
        settings.StageArrangement = current.Arrangement;
        settings.StageCurrentScene = current.Id;

        // The Presenter uses the Stage's position. A capture window is unnecessary for these scenes.
        var stage = new Window { Left = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 100, Top = 0 };
        var store = new SlotStore();
        try
        {
            var presenter = new StagePresenterWindow(stage, store);
            await ShowAndCheck(presenter, async () =>
            {
                using var readyDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (store.Stage.Readiness(ready).Kind != StageReadinessKind.Ready)
                    await Task.Delay(25, readyDeadline.Token);
                presenter.Rebuild();
                await AtIdle();
                CheckScenes(presenter, scenes, "NOW", "Standby");

                store.Stage.Model.SetStandby(true);
                presenter.Rebuild();
                await AtIdle();
                CheckScenes(presenter, scenes, "STANDBY", "End Standby");
            });

            store.Stage.Model.SetStandby(false);
            foreach (var scene in scenes) store.Stage.Model.DeleteScene(scene.Id);
            var emptyPresenter = new StagePresenterWindow(stage, store);
            await ShowAndCheck(emptyPresenter, () =>
            {
                Assert.Empty(Descendants<ScrollViewer>(emptyPresenter));
                Assert.Contains(Descendants<TextBlock>(emptyPresenter), text => text.Text == "None");
                return Task.CompletedTask;
            });
        }
        finally
        {
            store.Network.Dispose();
            stage.Close();
        }
    }

    private static void CheckScenes(StagePresenterWindow window, IReadOnlyList<SavedStageLayout> scenes, string card, string standbyButton)
    {
        var scroll = Assert.Single(Descendants<ScrollViewer>(window));
        var rows = Assert.IsType<StackPanel>(scroll.Content).Children.Cast<Button>().ToArray();
        Assert.Equal(scenes.Count, rows.Length);
        for (int index = 0; index < rows.Length; index++)
            Assert.Contains(Descendants<TextBlock>(rows[index]), text => text.Text == scenes[index].Name);
        Assert.Contains(Descendants<TextBlock>(window), text => text.Text == card);
        Assert.Contains(Descendants<Button>(window), button => Equals(button.Content, standbyButton));
        Assert.Contains(Descendants<TextBlock>(rows[1]), text => text.Text == Glyphs.Lock);
        Assert.Contains(Descendants<Ellipse>(rows[2]), dot => AutomationProperties.GetName(dot) == "Ready");
        Assert.Contains(Descendants<TextBlock>(rows[3]), text => text.Text == "Empty");
        Assert.Contains(Descendants<TextBlock>(rows[4]), text => text.Text == "Waiting phone, Waiting window");
    }

    private static async Task ShowBetaNotes()
    {
        string[] items = ["Switch between scenes.", "Return from standby."];
        var notes = new BetaNotesWindow(new BuildNumber(100, Beta: 1), items)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 100,
            Top = 0,
            ShowActivated = false,
            ShowInTaskbar = false,
        };
        await ShowAndCheck(notes, () =>
        {
            var text = Descendants<TextBlock>(notes).Select(block => block.Text).ToArray();
            foreach (string item in items) Assert.Contains(item, text);
            return Task.CompletedTask;
        });
    }

    private static async Task ShowAndCheck(Window window, Func<Task> check)
    {
        try
        {
            window.Show();
            await AtIdle();
            Assert.True(window.IsLoaded && window.IsVisible);
            Assert.NotEqual(nint.Zero, new WindowInteropHelper(window).Handle);
            await check();
        }
        finally
        {
            window.Close();
        }
    }

    private static Task AtIdle() => Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}

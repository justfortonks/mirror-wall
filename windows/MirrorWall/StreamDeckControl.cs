using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>Connects the Stream Deck listener to the Stage and wall on the UI thread.</summary>
internal sealed class StreamDeckControl
{
    private readonly SlotStore store;
    private readonly Action statusChanged;
    private readonly HashSet<Slot> watchedSlots = [];
    private StreamDeckServer? server;
    private DispatcherOperation? slotUpdate;
    private int generation;

    public StreamDeckControl(SlotStore store, Action statusChanged)
    {
        this.store = store;
        this.statusChanged = statusChanged;
        store.Stage.Model.StateChanged += Update;
    }

    public bool Failed { get; private set; }

    public void Start()
    {
        if (server != null) return;
        var dispatcher = Application.Current.Dispatcher;
        int starting = ++generation;
        server = new StreamDeckServer(Path.Combine(AppPaths.Data, "stream-deck.json"),
            command => dispatcher.InvokeAsync(() => starting == generation
                ? Run(command) : Task.FromResult<string?>("failed")).Task.Unwrap(),
            error => dispatcher.BeginInvoke(() =>
            {
                if (starting == generation) SetFailed(error != null);
            }));
        store.Slots.CollectionChanged += SlotsChanged;
        WatchSlots();
        Update();
        server.Start();
    }

    public void Stop()
    {
        generation++;
        var stopping = server;
        server = null;
        stopping?.Stop();
        store.Slots.CollectionChanged -= SlotsChanged;
        foreach (var slot in watchedSlots) slot.PropertyChanged -= SlotChanged;
        watchedSlots.Clear();
        slotUpdate?.Abort();
        slotUpdate = null;
        SetFailed(false);
    }

    public void Update()
    {
        if (server == null) return;
        slotUpdate?.Abort();
        slotUpdate = null;
        var model = store.Stage.Model;
        server.Update(new(model.Scenes.Select(scene => new StreamDeckScene(scene.Id, scene.Name)).ToArray(),
            model.CurrentSceneId, store.StageIsOpen,
            store.Slots.Select(slot => new StreamDeckSlot(slot.Id, slot.Name, slot.ShowsPicture,
                slot.RecordingSince != null, slot.RecordingSince != null && slot.RecordingError != null)).ToArray(),
            model.IsOnStandby));
    }

    private void WatchSlots()
    {
        foreach (var slot in watchedSlots.Except(store.Slots).ToArray())
        {
            slot.PropertyChanged -= SlotChanged;
            watchedSlots.Remove(slot);
        }
        foreach (var slot in store.Slots)
        {
            if (watchedSlots.Add(slot)) slot.PropertyChanged += SlotChanged;
        }
    }

    private void SlotsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        WatchSlots();
        QueueSlotUpdate();
    }

    private void SlotChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Slot.Name) or nameof(Slot.ShowsPicture) or
            nameof(Slot.RecordingSince) or nameof(Slot.RecordingError)) QueueSlotUpdate();
    }

    private void QueueSlotUpdate()
    {
        slotUpdate ??= Application.Current.Dispatcher.BeginInvoke(() =>
        {
            slotUpdate = null;
            Update();
        });
    }

    private Task<string?> Run(StreamDeckCommand command) => command switch
    {
        StreamDeckCommand.Switch change => Task.FromResult(Switch(change.Scene) ? null : "unknown-scene"),
        StreamDeckCommand.Standby standby => Task.FromResult(Standby(standby.On)),
        StreamDeckCommand.Record record => Task.FromResult(Record(record.Slot, record.On)),
        StreamDeckCommand.Screenshot screenshot => Screenshot(screenshot.Slot),
        _ => Task.FromResult<string?>("failed"),
    };

    private string? Standby(bool on)
    {
        store.SetStageStandby(on);
        return null;
    }

    private string? Record(int? id, bool on)
    {
        if (id == null)
        {
            if (on) store.StartAllRecordings();
            else store.StopAllRecordings();
        }
        else
        {
            if (store.Slots.FirstOrDefault(slot => slot.Id == id) is not { } slot) return "unknown-slot";
            if (on) slot.StartRecording();
            else slot.StopRecording();
        }
        Update();
        return null;
    }

    private Task<string?> Screenshot(int? id)
    {
        Slot[] targets;
        if (id == null) targets = store.Slots.Where(slot => slot.ShowsPicture).ToArray();
        else
        {
            if (store.Slots.FirstOrDefault(slot => slot.Id == id) is not { } slot)
                return Task.FromResult<string?>("unknown-slot");
            targets = [slot];
        }
        if (targets.Length == 0) return Task.FromResult<string?>("no-picture");

        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int remaining = targets.Length;
        int saved = 0;
        bool failed = false;
        foreach (var slot in targets) slot.TakeScreenshot(Finished);
        return result.Task;

        void Finished(Slot.ScreenshotOutcome outcome)
        {
            if (outcome == Slot.ScreenshotOutcome.Saved) saved++;
            if (outcome == Slot.ScreenshotOutcome.Failed) failed = true;
            if (--remaining != 0) return;
            if (failed) result.SetResult("failed");
            else if (saved == 0) result.SetResult("no-picture");
            else result.SetResult(saved == targets.Length ? null : "failed");
        }
    }

    private bool Switch(Guid id)
    {
        var model = store.Stage.Model;
        if (model.Scenes.FirstOrDefault(scene => scene.Id == id) is not { } scene) return false;
        model.Apply(scene);
        store.ShowStageForStreamDeck();
        return true;
    }

    private void SetFailed(bool failed)
    {
        if (Failed == failed) return;
        Failed = failed;
        statusChanged();
    }
}

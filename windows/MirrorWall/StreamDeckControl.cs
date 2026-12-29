using System.Windows;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>Connects the Stream Deck listener to the Stage on the UI thread.</summary>
internal sealed class StreamDeckControl
{
    private readonly SlotStore store;
    private readonly Action statusChanged;
    private StreamDeckServer? server;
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
            id => dispatcher.InvokeAsync(() => starting == generation && Switch(id)).Task,
            error => dispatcher.BeginInvoke(() =>
            {
                if (starting == generation) SetFailed(error != null);
            }));
        Update();
        server.Start();
    }

    public void Stop()
    {
        generation++;
        var stopping = server;
        server = null;
        stopping?.Stop();
        SetFailed(false);
    }

    public void Update()
    {
        if (server == null) return;
        var model = store.Stage.Model;
        server.Update(new(model.Scenes.Select(scene => new StreamDeckScene(scene.Id, scene.Name)).ToArray(),
            model.CurrentSceneId, store.StageIsOpen));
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

using MirrorWall.Core;

namespace MirrorWall;

// Lite creates one recorder per connection, including when recording stays armed.
internal sealed partial class SlotRecorder
{
    private void Start(int side)
    {
        string? path = null;
        try
        {
            // FFmpeg opens by name. Reserve a new, empty file for it first.
            using (var file = LiteFiles.Create(folder, BaseName, DateTime.Now, LiteSaveKind.Recording))
                path = file.Name;
            writer = new Mp4Writer(path, side);
        }
        catch (Exception error)
        {
            if (path != null)
            {
                try { File.Delete(path); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            }
            Report(error.Message);
        }
    }

    public void Close()
    {
        EndFile();
        work.CompleteAdding();
        thread.Join(); // Don't exit in the middle of a slow encoder's trailer.
    }
}

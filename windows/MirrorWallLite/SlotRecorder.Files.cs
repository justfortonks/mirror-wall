using MirrorWall.Core;

namespace MirrorWall;

// Lite creates one recorder per connection, including when recording stays armed.
internal sealed partial class SlotRecorder
{
    public SlotRecorder(string folder, string baseName) : this(folder, new RecordingSource(baseName, "", 0))
    {
    }

    private void Start(int side, RecordingSource source)
    {
        parts.BeginFile(source);
        string? path = null;
        try
        {
            // FFmpeg opens by name. Reserve a new, empty file for it first.
            using (var file = LiteFiles.Create(folder, source.Name, DateTime.Now, LiteSaveKind.Recording))
                path = file.Name;
            writer = new Mp4Writer(path, side, failedEncoders);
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

    // Don't exit in the middle of a slow encoder's trailer.
    public void Close() => Close(waitForFinish: true);
}

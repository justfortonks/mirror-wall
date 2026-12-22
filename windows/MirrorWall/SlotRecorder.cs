using System.Collections.Concurrent;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// Writes one slot's pictures to MP4 files, compressing them with the PC's H.264 encoder.
///
/// It records the pictures already decoded for the tile rather than copying the phone's video,
/// because a copied stream can only start on a keyframe, and an iPhone sends one only when
/// mirroring starts, the screen wakes or it rotates. Re-compressing lets a recording start the
/// moment it's asked for.
///
/// The video is a square, sized when the file starts to hold the phone's picture either way up,
/// so turning the phone doesn't start a new file: each picture is scaled to fit it, upright with
/// black bars at the sides, sideways with bars above and below. (Turning can change the picture's
/// longer side, not just swap its width and height: an iPhone sends 498×1080 upright but
/// 1920×884 sideways.) A new file starts when a new connection begins. Frames are timed from the stream's own timestamps where it has them
/// (<see cref="RecordingClock"/>), not their bursty arrival. Encoding happens on a thread of its
/// own, so the slot's stream never waits for it.
/// </summary>
internal sealed class SlotRecorder
{
    private readonly string folder;
    private readonly BlockingCollection<Action> work = new();
    private readonly RecordingBacklog backlog = new();
    private readonly Thread thread;
    private const int DrainWaitMs = 10_000;
    private const int FinishWaitMs = 5_000;
    private volatile bool hurry;

    // Touched only on the recorder's thread.
    private int skippedOnStop;
    private Mp4Writer? writer;
    private readonly RecordingParts parts = new();
    /// <summary>The recording's name without its part number, e.g. "iPhone 2026-10-11 21.05.33",
    /// picked when its first file starts so no other recording has it.</summary>
    private string stem = "";
    /// <summary>After a failure, no new file starts before this arrival time, so a failure that
    /// repeats doesn't try (and log) once per picture.</summary>
    private double retryAfter = double.MinValue;
    private const double RetryDelay = 2;
    private RecordingClock clock = new();
    private Picture? last;
    private readonly HashSet<Mp4Writer.EncoderCandidate> failedEncoders = new();
    private const double DropNoticeInterval = 10;
    private double lastDropNotice = double.NegativeInfinity;

    /// <summary>Set and read under the slot's recorder lock, before queueing work.</summary>
    public RecordingSource Source { get; set; }
    /// <summary>Called (on any thread) with a message when writing fails.</summary>
    public Action<string>? OnError { get; set; }
    /// <summary>Called on the recorder's thread with encoder and dropped-picture notices.</summary>
    public Action<string>? OnNotice { get; set; }
    /// <summary>Called (on the recorder's thread) when a picture is written again after a failure.</summary>
    public Action? OnRecovered { get; set; }
    /// <summary>Whether something failed since the last picture written. Recorder's thread only.</summary>
    private bool failing;
    /// <summary>File ends requested at <see cref="Clock.Now"/> times, under <see cref="endGate"/>.</summary>
    private readonly Queue<(long Number, double At)> ends = new();
    private readonly object endGate = new();
    // Slot serializes Append and EndFile. Number the ends so pictures are ordered even if times tie.
    private long endNumber;

    public SlotRecorder(string folder, RecordingSource source)
    {
        this.folder = folder;
        Source = source;
        thread = new Thread(() =>
        {
            foreach (var job in work.GetConsumingEnumerable())
            {
                job();
                EndIfAsked(long.MaxValue, onlyWhenIdle: true);
                ReportDrops();
            }
            ReportDrops(force: true);
            if (skippedOnStop > 0)
                OnNotice?.Invoke($"stopping; left out {skippedOnStop} pictures to finish the file");
        })
        {
            Name = "Mirror Wall recorder",
            IsBackground = true,
        };
        thread.Start();
    }

    /// <summary>Adds a decoded picture stamped <paramref name="rtp"/> (null if unknown) that arrived at
    /// <paramref name="arrival"/> (<see cref="Clock.Now"/>). The picture is only lent for the call.</summary>
    public void Append(Picture picture, uint? rtp, double arrival)
    {
        // Count the whole pooled buffer, including any extra capacity it holds.
        long bytes = picture.Pixels.LongLength;
        // Dropped if the encoder has fallen far behind, rather than holding up the stream.
        if (!backlog.TryKeep(bytes)) return;
        var held = picture.Retain();
        // A queued picture must keep the identity it had when it arrived.
        var source = Source;
        long throughEnd = endNumber;
        // Slot detaches this recorder under its lock before Close can complete the queue.
        work.Add(() => Write(held, rtp, arrival, source, bytes, throughEnd));
    }

    /// <summary>Finishes the current file but keeps recording: the next picture starts a new one.
    /// Never waits: it's called on the UI thread, and the queue may be full behind a slow encoder.
    /// The recorder's thread ends the file before the first picture that arrived after this call,
    /// or as soon as it's idle.</summary>
    public void EndFile()
    {
        lock (endGate)
        {
            ends.Enqueue((++endNumber, Clock.Now));
            // A busy thread checks the request before its next picture and when the queue empties.
            // Wake an idle thread without taking one of the pictures' places.
            if (work.Count == 0) work.Add(static () => { });
        }
    }

    /// <summary>Recorder's thread: finishes files up to the end this picture arrived after,
    /// or all requested ends once the pictures have been written.</summary>
    private void EndIfAsked(long throughEnd, bool onlyWhenIdle = false)
    {
        while (true)
        {
            double at;
            lock (endGate)
            {
                // Check for idle under the same lock as EndFile. Older pictures are already
                // queued before a request is visible, and a later request can still wake us.
                if (!ends.TryPeek(out var end) || end.Number > throughEnd || (onlyWhenIdle && work.Count != 0)) return;
                at = ends.Dequeue().At;
            }
            Finish(at);
        }
    }

    /// <summary>Stops for good and waits up to 15 seconds to finish the file. If an encoder or disk
    /// call stalls past the deadline, the fragmented MP4 still plays up to its last complete fragment.</summary>
    public void Close()
    {
        EndFile();
        work.CompleteAdding();
        if (thread.Join(DrainWaitMs)) return;
        hurry = true;
        thread.Join(FinishWaitMs);
    }

    private void Write(Picture picture, uint? rtp, double arrival, RecordingSource source, long bytes, long throughEnd)
    {
        try
        {
            EndIfAsked(throughEnd);
            if (writer != null && parts.NeedsNewFile(source)) Finish(arrival);
            // Keep file boundaries even for skipped pictures. Once Close asks us to hurry,
            // nothing can be added and this picture still counts toward the backlog.
            bool hurrying = hurry;
            if (hurrying && backlog.Count > 1)
            {
                skippedOnStop++;
                return;
            }
            if (writer == null)
            {
                if (!hurrying && arrival < retryAfter) return;
                clock = new RecordingClock();
                Start(Mp4Writer.SideFor(picture.Width, picture.Height), source);
                if (writer == null)
                {
                    retryAfter = arrival + RetryDelay;
                    return;
                }
            }
            writer.Write(picture, clock.Time(rtp, arrival));
            last?.Release();
            last = picture.Retain();
            if (failing)
            {
                failing = false;
                OnRecovered?.Invoke();
            }
        }
        catch (InvalidOperationException error)
        {
            ReportFailure(error, arrival);
            Finish(arrival, flushEncoder: false);
        }
        finally
        {
            picture.Release();
            backlog.Release(bytes);
        }
    }

    private void Start(int side, RecordingSource source)
    {
        int part = parts.BeginFile(source);
        if (part == 1)
        {
            stem = FileNames.Claim(Stem(source.Name, DateTime.Now), folder, ".mp4");
        }
        string path = Path.Combine(folder, FileName(stem, part));
        try
        {
            Directory.CreateDirectory(folder);
            writer = new Mp4Writer(path, side, failedEncoders);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or DllNotFoundException or NotSupportedException)
        {
            Report($"couldn't record to {Path.GetFileName(path)}: {error.Message}");
            writer = null;
        }
        if (writer != null) OnNotice?.Invoke(writer.EncoderDescription);
    }

    private void Finish(double arrival, bool flushEncoder = true)
    {
        if (writer == null) return;
        try
        {
            // Keep the last picture on screen until now, e.g. through a still screen that sent no frames.
            if (flushEncoder && last != null)
            {
                try
                {
                    writer.Write(last, clock.TimeAtArrival(arrival));
                }
                catch (InvalidOperationException error)
                {
                    ReportFailure(error, arrival);
                    flushEncoder = false;
                }
            }
            writer.Finish(flushEncoder);
        }
        catch (InvalidOperationException error)
        {
            ReportFailure(error, arrival);
        }
        finally
        {
            writer.Dispose();
            writer = null;
            last?.Release();
            last = null;
            ReportDrops(force: true);
        }
    }

    private void ReportFailure(InvalidOperationException error, double arrival)
    {
        if (error is Mp4Writer.EncoderFailure && writer != null) failedEncoders.Add(writer.Candidate);
        Report($"recording failed: {error.Message}");
        retryAfter = arrival + RetryDelay;
    }

    private void ReportDrops(bool force = false)
    {
        double now = Clock.Now;
        if (!force && now - lastDropNotice < DropNoticeInterval) return;
        long dropped = backlog.TakeDropped();
        if (dropped == 0) return;
        lastDropNotice = now;
        OnNotice?.Invoke($"the encoder can't keep up; left out {dropped} pictures");
    }

    /// <summary>Reports a failure, which the slot shows until a picture is written again.</summary>
    private void Report(string message)
    {
        failing = true;
        OnError?.Invoke(message);
    }

    /// <summary>"iPhone 2026-10-11 21.05.33": the phone's name and when the recording started.</summary>
    public static string Stem(string baseName, DateTime startedAt) =>
        $"{FileNames.Safe(baseName)} {startedAt.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>"iPhone 2026-10-11 21.05.33.mp4", then "… part 2.mp4" and so on.</summary>
    public static string FileName(string stem, int part) => $"{stem}{(part > 1 ? $" part {part}" : "")}.mp4";
}

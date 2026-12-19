using System.Collections.Concurrent;
using FFmpeg.AutoGen;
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
    private readonly BlockingCollection<Action> work = new(boundedCapacity: 30);
    private readonly Thread thread;

    // Touched only on the recorder's thread.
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

    /// <summary>Set and read under the slot's recorder lock, before queueing work.</summary>
    public RecordingSource Source { get; set; }
    /// <summary>Called (on any thread) with a message when writing fails.</summary>
    public Action<string>? OnError { get; set; }
    /// <summary>Called (on the recorder's thread) when a picture is written again after a failure.</summary>
    public Action? OnRecovered { get; set; }
    /// <summary>Whether something failed since the last picture written. Recorder's thread only.</summary>
    private bool failing;
    /// <summary>When <see cref="EndFile"/> asked for the current file to end (a <see cref="Clock.Now"/>
    /// time), until the recorder's thread has ended it. Under <see cref="endGate"/>.</summary>
    private double? endAt;
    private readonly object endGate = new();

    public SlotRecorder(string folder, RecordingSource source)
    {
        this.folder = folder;
        Source = source;
        thread = new Thread(() =>
        {
            foreach (var job in work.GetConsumingEnumerable()) job();
            EndIfAsked(double.MaxValue);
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
        var held = picture.Retain();
        // A queued picture must keep the identity it had when it arrived.
        var source = Source;
        // Dropped if the encoder has fallen far behind, rather than holding up the stream.
        if (!work.TryAdd(() => Write(held, rtp, arrival, source))) held.Release();
    }

    /// <summary>Finishes the current file but keeps recording: the next picture starts a new one.
    /// Never waits: it's called on the UI thread, and the queue may be full behind a slow encoder.
    /// The recorder's thread ends the file before the first picture that arrived after this call,
    /// or as soon as it's idle.</summary>
    public void EndFile()
    {
        lock (endGate) endAt ??= Clock.Now;
        // Wakes the thread if it's idle. If the queue is full it's busy, and the next picture ends the file.
        work.TryAdd(() => EndIfAsked(double.MaxValue));
    }

    /// <summary>Recorder's thread: ends the current file if <see cref="EndFile"/> asked for it at or
    /// before <paramref name="arrival"/>.</summary>
    private void EndIfAsked(double arrival)
    {
        double at;
        lock (endGate)
        {
            if (endAt is not double asked || arrival < asked) return;
            at = asked;
            endAt = null;
        }
        Finish(at);
    }

    /// <summary>Finishes the current file and stops for good, waiting until the file is complete.</summary>
    public void Close()
    {
        EndFile();
        work.CompleteAdding();
        thread.Join(5000);
    }

    private void Write(Picture picture, uint? rtp, double arrival, RecordingSource source)
    {
        try
        {
            EndIfAsked(arrival);
            if (writer != null && parts.NeedsNewFile(source)) Finish(arrival);
            if (writer == null)
            {
                if (arrival < retryAfter) return;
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
            Report($"recording failed: {error.Message}");
            Abandon();
            retryAfter = arrival + RetryDelay;
        }
        finally
        {
            picture.Release();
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
            writer = new Mp4Writer(path, side);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or DllNotFoundException or NotSupportedException)
        {
            Report($"couldn't record to {Path.GetFileName(path)}: {error.Message}");
            writer = null;
        }
    }

    private void Finish(double arrival)
    {
        if (writer == null) return;
        try
        {
            // Keep the last picture on screen until now, e.g. through a still screen that sent no frames.
            if (last != null) writer.Write(last, clock.TimeAtArrival(arrival));
            writer.Finish();
        }
        catch (InvalidOperationException error)
        {
            Report($"recording failed: {error.Message}");
        }
        Abandon();
    }

    /// <summary>Reports a failure, which the slot shows until a picture is written again.</summary>
    private void Report(string message)
    {
        failing = true;
        OnError?.Invoke(message);
    }

    private void Abandon()
    {
        writer?.Dispose();
        writer = null;
        last?.Release();
        last = null;
    }

    /// <summary>"iPhone 2026-10-11 21.05.33": the phone's name and when the recording started.</summary>
    public static string Stem(string baseName, DateTime startedAt) =>
        $"{FileNames.Safe(baseName)} {startedAt.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>"iPhone 2026-10-11 21.05.33.mp4", then "… part 2.mp4" and so on.</summary>
    public static string FileName(string stem, int part) => $"{stem}{(part > 1 ? $" part {part}" : "")}.mp4";
}

/// <summary>One MP4 file being written: FFmpeg's H.264 encoder and MP4 muxer. The video is a square;
/// each picture is fitted into it, centred, with black around it.</summary>
internal sealed unsafe class Mp4Writer : IDisposable
{
    /// <summary>Fine enough that frames a few milliseconds apart never share a time.</summary>
    private const int Timescale = 90_000;

    /// <summary>Encoders to try, best first: Windows' own (Media Foundation, which uses the graphics
    /// card where it can), then the graphics makers' own, then software ones if present.</summary>
    private static readonly string[] Encoders = { "h264_mf", "h264_qsv", "h264_nvenc", "h264_amf", "libopenh264", "libx264" };

    /// <summary>The square's side in pixels (see <see cref="SideFor"/>).</summary>
    public int Side { get; }
    private AVFormatContext* format;
    private AVCodecContext* encoder;
    private AVStream* stream;
    private AVFrame* frame;
    private AVPacket* packet;
    private SwsContext* converter;
    /// <summary>The picture size <see cref="converter"/> takes, and where it puts it in the square.</summary>
    private (int Width, int Height) converterFrom;
    private (int X, int Y, int Width, int Height) placed;
    private long lastPts = -1;
    private bool headerWritten;

    /// <summary>The square's side for a recording whose first picture is this size: long enough for
    /// the phone turned the other way too. The stream fits a 16:9 box, so an upright picture's height
    /// is the box's height and a sideways one may be up to 16/9 of that wide (1080 → 1920). Capped at
    /// 2304, the tallest picture Windows' own H.264 decoder plays, so Sharper Picture's 2160-tall
    /// upright and 3840-wide sideways pictures are scaled down a little. Even, as H.264 in NV12
    /// needs.</summary>
    /// <summary>Windows' H.264 decoder plays pictures up to 4096×2304; a square can't be taller.</summary>
    private const int MaxSide = 2304;

    public static int SideFor(int width, int height)
    {
        int longSide = Math.Max(width, height);
        int roomy = height > width ? Math.Max(longSide, longSide * 16 / 9) : longSide;
        return Math.Min(roomy, MaxSide) & ~1;
    }

    public Mp4Writer(string path, int side)
    {
        FFmpegLibraries.Load();
        Side = side;
        try
        {
            Open(path);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Open(string path)
    {
        AVFormatContext* newFormat = null;
        Check(ffmpeg.avformat_alloc_output_context2(&newFormat, null, "mp4", path), "couldn't create the file");
        format = newFormat;

        encoder = OpenEncoder(needsGlobalHeader: (format->oformat->flags & ffmpeg.AVFMT_GLOBALHEADER) != 0);

        stream = ffmpeg.avformat_new_stream(format, null);
        if (stream == null) throw new InvalidOperationException("couldn't add the video track");
        stream->time_base = new AVRational { num = 1, den = Timescale };
        Check(ffmpeg.avcodec_parameters_from_context(stream->codecpar, encoder), "couldn't set up the video track");

        Check(ffmpeg.avio_open(&format->pb, path, ffmpeg.AVIO_FLAG_WRITE), "couldn't create the file");
        // Written in fragments every couple of seconds (and at each keyframe), as the Mac does, so
        // a file cut short (the app or the PC stops unexpectedly) still plays up to its last
        // fragment. A plain MP4 keeps its index for the very end, and without it nothing plays.
        // The index waits for the first fragment (delay_moov), so it can take the H.264 settings
        // from the first pictures, as the plain file did.
        AVDictionary* options = null;
        ffmpeg.av_dict_set(&options, "movflags", "frag_keyframe+empty_moov+delay_moov+default_base_moof", 0);
        ffmpeg.av_dict_set(&options, "frag_duration", "2000000", 0);
        int header = ffmpeg.avformat_write_header(format, &options);
        ffmpeg.av_dict_free(&options);
        Check(header, "couldn't start the file");
        headerWritten = true;

        frame = ffmpeg.av_frame_alloc();
        frame->format = (int)encoder->pix_fmt;
        frame->width = Side;
        frame->height = Side;
        Check(ffmpeg.av_frame_get_buffer(frame, 0), "out of memory");
        packet = ffmpeg.av_packet_alloc();
    }

    /// <summary>Sets up the converter for pictures of this size, fitted into the square and centred.
    /// Positions and sizes are even, so NV12's half-size colour plane lines up.</summary>
    private void Convert(int width, int height)
    {
        if (converter != null && converterFrom == (width, height)) return;
        if (converter != null) ffmpeg.sws_freeContext(converter);
        // Scaled to fill the square's side either way, as the Mac's letterboxing does.
        double scale = Side / (double)Math.Max(width, height);
        int fitWidth = Math.Max(2, (int)(width * scale) & ~1);
        int fitHeight = Math.Max(2, (int)(height * scale) & ~1);
        placed = (((Side - fitWidth) / 2) & ~1, ((Side - fitHeight) / 2) & ~1, fitWidth, fitHeight);
        converterFrom = (width, height);
        converter = ffmpeg.sws_getContext(width, height, AVPixelFormat.AV_PIX_FMT_BGRA, fitWidth, fitHeight, encoder->pix_fmt,
            (int)SwsFlags.SWS_BILINEAR, null, null, null);
        if (converter == null) throw new InvalidOperationException("couldn't convert the picture for the encoder");
        // Tag the colours as the phone sent them: BT.709, limited range.
        var table = new int_array4();
        int* coefficients = ffmpeg.sws_getCoefficients(ffmpeg.SWS_CS_ITU709);
        for (uint i = 0; i < 4; i++) table[i] = coefficients[i];
        ffmpeg.sws_setColorspaceDetails(converter, table, 1, table, 0, 0, 1 << 16, 1 << 16);
    }

    /// <summary>Paints the whole square black (limited-range NV12: Y 16, U and V 128).</summary>
    private void FillBlack()
    {
        for (int y = 0; y < Side; y++) new Span<byte>(frame->data[0] + (long)y * frame->linesize[0], Side).Fill(16);
        for (int y = 0; y < Side / 2; y++) new Span<byte>(frame->data[1] + (long)y * frame->linesize[1], Side).Fill(128);
    }

    /// <summary>The first encoder on this PC that opens for this picture size.</summary>
    private AVCodecContext* OpenEncoder(bool needsGlobalHeader)
    {
        var failures = new List<string>();
        foreach (string name in Encoders)
        {
            AVCodec* codec = ffmpeg.avcodec_find_encoder_by_name(name);
            if (codec == null) continue;
            AVCodecContext* context = ffmpeg.avcodec_alloc_context3(codec);
            context->width = Side;
            context->height = Side;
            context->time_base = new AVRational { num = 1, den = Timescale };
            context->framerate = new AVRational { num = 60, den = 1 };
            context->pix_fmt = AVPixelFormat.AV_PIX_FMT_NV12;
            // Enough for a 16:9 picture as wide as the square to look like what the phone sent (the
            // black bars cost almost nothing; a phone's screen is mostly still): about 9 Mbps for a
            // 1920 square. H.264 rather than the Mac's HEVC, which many PCs can't play without a
            // paid extension.
            context->bit_rate = (long)Math.Max(3_000_000, Side * (Side * 9 / 16) * 60 * 0.07);
            // A keyframe every 2 seconds so players can jump around the file, and no reordering.
            context->gop_size = 120;
            context->max_b_frames = 0;
            context->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
            context->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
            context->colorspace = AVColorSpace.AVCOL_SPC_BT709;
            context->color_range = AVColorRange.AVCOL_RANGE_MPEG;
            if (needsGlobalHeader) context->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
            int status = ffmpeg.avcodec_open2(context, codec, null);
            if (status >= 0) return context;
            failures.Add($"{name}: {FFmpegLibraries.Describe(status)}");
            ffmpeg.avcodec_free_context(&context);
        }
        throw new InvalidOperationException(failures.Count == 0
            ? "no H.264 encoder found"
            : $"no H.264 encoder would record a {Side}×{Side} video ({string.Join("; ", failures)})");
    }

    /// <summary>Adds a picture shown <paramref name="seconds"/> into the recording.</summary>
    public void Write(Picture picture, double seconds)
    {
        long pts = (long)Math.Round(seconds * Timescale);
        if (pts <= lastPts) pts = lastPts + 1;
        lastPts = pts;
        Check(ffmpeg.av_frame_make_writable(frame), "out of memory");
        Convert(picture.Width, picture.Height);
        // The encoder may still hold the last buffer, so this one may be new: black it every time.
        FillBlack();
        fixed (byte* pixels = picture.Pixels)
        {
            var source = new byte_ptrArray4();
            source[0] = pixels;
            var strides = new int_array4();
            strides[0] = picture.Stride;
            var target = new byte_ptrArray4();
            target[0] = frame->data[0] + (long)placed.Y * frame->linesize[0] + placed.X;
            target[1] = frame->data[1] + (long)(placed.Y / 2) * frame->linesize[1] + placed.X;
            var targetStrides = new int_array4();
            targetStrides[0] = frame->linesize[0];
            targetStrides[1] = frame->linesize[1];
            ffmpeg.sws_scale(converter, source, strides, 0, picture.Height, target, targetStrides);
        }
        frame->pts = pts;
        Check(ffmpeg.avcodec_send_frame(encoder, frame), "the encoder refused a picture");
        Drain();
    }

    /// <summary>Writes out what the encoder still holds and completes the file.</summary>
    public void Finish()
    {
        ffmpeg.avcodec_send_frame(encoder, null);
        Drain();
        Check(ffmpeg.av_write_trailer(format), "couldn't complete the file");
        headerWritten = false;
    }

    private void Drain()
    {
        while (ffmpeg.avcodec_receive_packet(encoder, packet) >= 0)
        {
            ffmpeg.av_packet_rescale_ts(packet, encoder->time_base, stream->time_base);
            packet->stream_index = stream->index;
            int status = ffmpeg.av_interleaved_write_frame(format, packet);
            ffmpeg.av_packet_unref(packet);
            Check(status, "couldn't write to the file");
        }
    }

    private static void Check(int status, string what)
    {
        if (status < 0) throw new InvalidOperationException($"{what} ({FFmpegLibraries.Describe(status)})");
    }

    public void Dispose()
    {
        if (converter != null) ffmpeg.sws_freeContext(converter);
        converter = null;
        var frameToFree = frame;
        if (frameToFree != null) ffmpeg.av_frame_free(&frameToFree);
        frame = null;
        var packetToFree = packet;
        if (packetToFree != null) ffmpeg.av_packet_free(&packetToFree);
        packet = null;
        var encoderToFree = encoder;
        if (encoderToFree != null) ffmpeg.avcodec_free_context(&encoderToFree);
        encoder = null;
        if (format != null)
        {
            if (headerWritten) ffmpeg.av_write_trailer(format);
            if (format->pb != null) ffmpeg.avio_closep(&format->pb);
            ffmpeg.avformat_free_context(format);
            format = null;
        }
    }
}

using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>One MP4 file being written: FFmpeg's H.264 encoder and MP4 muxer. The video is a square;
/// each picture is fitted into it, centred, with black around it.</summary>
internal sealed unsafe class Mp4Writer : IDisposable
{
    /// <summary>Fine enough that frames a few milliseconds apart never share a time.</summary>
    private const int Timescale = (int)RecordingClock.RtpRate;
    private const int KeyframeInterval = Timescale * 199 / 100;
    // FFmpeg.AutoGen's EAGAIN is 11, but the same errno is 35 on macOS.
    private static readonly int TryAgain = ffmpeg.AVERROR(RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? 35 : ffmpeg.EAGAIN);

    internal sealed record EncoderCandidate(string Name, string Method, string Option, string Value, bool Hardware = true);
    internal sealed class EncoderFailure(string message, Exception? inner = null) : InvalidOperationException(message, inner);

    /// <summary>Encoders to try, best first: Windows' own Media Foundation on the graphics card,
    /// then the graphics makers' own, then software ones if present.</summary>
    private static readonly EncoderCandidate[] Encoders =
    {
        new("h264_mf", "with the graphics card", "hw_encoding", "1"),
        new("h264_qsv", "with Intel Quick Sync", "forced_idr", "1"),
        new("h264_nvenc", "with NVIDIA NVENC", "forced-idr", "1"),
        new("h264_amf", "with AMD AMF", "forced_idr", "1"),
        new("h264_mf", "on the processor", "hw_encoding", "0", Hardware: false),
        new("libx264", "on the processor", "forced-idr", "1", Hardware: false),
    };

    public EncoderCandidate Candidate { get; private set; } = null!;
    public string EncoderDescription { get; private set; } = "";

    /// <summary>The square's side in pixels (see <see cref="SideFor"/>).</summary>
    public int Side { get; }
    private readonly string path;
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
    private long? lastKeyframePts;
    private bool headerWritten;
    private bool wrotePacket;
    private bool encoderFailed;

    /// <summary>Windows' H.264 decoder plays pictures up to 4096×2304; a square can't be taller.</summary>
    private const int MaxSide = 2304;

    /// <summary>The square's side for a recording whose first picture is this size: long enough for
    /// the phone turned the other way too. The stream fits a 16:9 box, so an upright picture's height
    /// is the box's height and a sideways one may be up to 16/9 of that wide (1080 → 1920). Capped at
    /// 2304, the tallest picture Windows' own H.264 decoder plays, so Sharper Picture's 2160-tall
    /// upright and 3840-wide sideways pictures are scaled down a little. Even, as H.264 in NV12
    /// needs.</summary>
    public static int SideFor(int width, int height)
    {
        int longSide = Math.Max(width, height);
        int roomy = height > width ? Math.Max(longSide, longSide * 16 / 9) : longSide;
        return Math.Min(roomy, MaxSide) & ~1;
    }

    public Mp4Writer(string path, int side, HashSet<EncoderCandidate>? failedEncoders = null)
    {
        FFmpegLibraries.Load();
        this.path = path;
        Side = side;
        try
        {
            Open(failedEncoders);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Open(HashSet<EncoderCandidate>? failedEncoders)
    {
        AVFormatContext* newFormat = null;
        Check(ffmpeg.avformat_alloc_output_context2(&newFormat, null, "mp4", path), "couldn't create the file");
        format = newFormat;

        OpenEncoder((format->oformat->flags & ffmpeg.AVFMT_GLOBALHEADER) != 0, failedEncoders);
        frame = AllocateFrame();
        packet = AllocatePacket();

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
        try
        {
            Check(ffmpeg.av_dict_set(&options, "movflags", "frag_keyframe+empty_moov+delay_moov+default_base_moof", 0),
                "couldn't set the MP4 flags");
            Check(ffmpeg.av_dict_set(&options, "frag_duration", "2000000", 0), "couldn't set the MP4 fragment duration");
            Check(ffmpeg.avformat_write_header(format, &options), "couldn't start the file");
            headerWritten = true;
        }
        finally
        {
            ffmpeg.av_dict_free(&options);
        }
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
        Check(ffmpeg.sws_setColorspaceDetails(converter, table, 1, table, 0, 0, 1 << 16, 1 << 16),
            "couldn't set the picture's colours");
    }

    /// <summary>Paints the whole square black (limited-range NV12: Y 16, U and V 128).</summary>
    private void FillBlack(AVFrame* target)
    {
        for (int y = 0; y < Side; y++) new Span<byte>(target->data[0] + (long)y * target->linesize[0], Side).Fill(16);
        for (int y = 0; y < Side / 2; y++) new Span<byte>(target->data[1] + (long)y * target->linesize[1], Side).Fill(128);
    }

    /// <summary>The first encoder on this PC that can actually encode a picture of this size.</summary>
    private void OpenEncoder(bool needsGlobalHeader, HashSet<EncoderCandidate>? failedEncoders)
    {
        var failures = new List<(EncoderCandidate Candidate, string Reason)>();
        if (TryOpenEncoder(needsGlobalHeader, failedEncoders, failures)) return;
        if (failedEncoders is { Count: > 0 })
        {
            // Start over once there is no working alternative. A device may have come back.
            failedEncoders.Clear();
            failures.Clear();
            if (TryOpenEncoder(needsGlobalHeader, failedEncoders, failures)) return;
        }
        throw new InvalidOperationException($"no H.264 encoder would record a {Side}×{Side} video ({DescribeFailures(failures)})");
    }

    private bool TryOpenEncoder(bool needsGlobalHeader, HashSet<EncoderCandidate>? failedEncoders,
        List<(EncoderCandidate Candidate, string Reason)> failures)
    {
        foreach (var candidate in Encoders)
        {
            if (failedEncoders?.Contains(candidate) == true)
            {
                failures.Add((candidate, "failed while recording"));
                continue;
            }
            try
            {
                Probe(candidate, needsGlobalHeader);
                // A flushed encoder can't be used again.
                encoder = OpenCandidate(candidate, needsGlobalHeader);
            }
            catch (InvalidOperationException error)
            {
                failures.Add((candidate, error.Message));
                continue;
            }
            Candidate = candidate;
            EncoderDescription = $"encoding {candidate.Method} ({candidate.Name})";
            if (!candidate.Hardware)
                EncoderDescription += $"; graphics encoders passed over: {DescribeFailures(failures.Where(f => f.Candidate.Hardware))}";
            return true;
        }
        return false;
    }

    private static string DescribeFailures(IEnumerable<(EncoderCandidate Candidate, string Reason)> failures) =>
        string.Join("; ", failures.Select(f => $"{f.Candidate.Name}{(f.Candidate is { Name: "h264_mf", Hardware: false } ? " (processor)" : "")}: {f.Reason}"));

    private AVCodecContext* OpenCandidate(EncoderCandidate candidate, bool needsGlobalHeader)
    {
        AVCodec* codec = ffmpeg.avcodec_find_encoder_by_name(candidate.Name);
        if (codec == null) throw new InvalidOperationException("not available");
        AVCodecContext* context = ffmpeg.avcodec_alloc_context3(codec);
        if (context == null) throw new InvalidOperationException("out of memory");
        AVDictionary* options = null;
        try
        {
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
            // Force keyframes by time when writing, with this frame count as a backstop. No reordering.
            context->gop_size = 120;
            context->max_b_frames = 0;
            context->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
            context->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
            context->colorspace = AVColorSpace.AVCOL_SPC_BT709;
            context->color_range = AVColorRange.AVCOL_RANGE_MPEG;
            if (needsGlobalHeader) context->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
            Check(ffmpeg.av_dict_set(&options, candidate.Option, candidate.Value, 0), "couldn't set up the encoder");
            Check(ffmpeg.avcodec_open2(context, codec, &options), "couldn't open the encoder");
            if (options != null) throw new InvalidOperationException($"the encoder didn't accept {candidate.Option}");
            return context;
        }
        catch
        {
            ffmpeg.avcodec_free_context(&context);
            throw;
        }
        finally
        {
            ffmpeg.av_dict_free(&options);
        }
    }

    private AVFrame* AllocateFrame()
    {
        AVFrame* result = ffmpeg.av_frame_alloc();
        if (result == null) throw new InvalidOperationException("out of memory");
        result->format = (int)AVPixelFormat.AV_PIX_FMT_NV12;
        result->width = Side;
        result->height = Side;
        int status = ffmpeg.av_frame_get_buffer(result, 0);
        if (status < 0) ffmpeg.av_frame_free(&result);
        Check(status, "out of memory");
        return result;
    }

    private static AVPacket* AllocatePacket()
    {
        AVPacket* result = ffmpeg.av_packet_alloc();
        if (result == null) throw new InvalidOperationException("out of memory");
        return result;
    }

    private void Probe(EncoderCandidate candidate, bool needsGlobalHeader)
    {
        AVCodecContext* context = OpenCandidate(candidate, needsGlobalHeader);
        AVFrame* probeFrame = null;
        AVPacket* probePacket = null;
        try
        {
            probeFrame = AllocateFrame();
            probePacket = AllocatePacket();
            FillBlack(probeFrame);
            probeFrame->pts = 0;
            probeFrame->pict_type = AVPictureType.AV_PICTURE_TYPE_I;
            int packets = Encode(context, probeFrame, probePacket, write: false);
            packets += Encode(context, null, probePacket, write: false);
            if (packets == 0) throw new InvalidOperationException("produced no video in a test picture");
        }
        finally
        {
            ffmpeg.av_packet_free(&probePacket);
            ffmpeg.av_frame_free(&probeFrame);
            ffmpeg.avcodec_free_context(&context);
        }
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
        FillBlack(frame);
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
            Check(ffmpeg.sws_scale(converter, source, strides, 0, picture.Height, target, targetStrides),
                "couldn't convert the picture for the encoder");
        }
        frame->pts = pts;
        // The frame is reused. Ask for an IDR by time even if the phone sends fewer than 60 fps.
        bool keyframe = lastKeyframePts is not long previous || pts - previous >= KeyframeInterval;
        frame->pict_type = keyframe ? AVPictureType.AV_PICTURE_TYPE_I : AVPictureType.AV_PICTURE_TYPE_NONE;
        if (keyframe) lastKeyframePts = pts;
        try
        {
            Encode(encoder, frame, packet, write: true);
        }
        catch (EncoderFailure)
        {
            encoderFailed = true;
            throw;
        }
    }

    /// <summary>Writes out what the encoder still holds and completes the file.</summary>
    public void Finish(bool flushEncoder = true)
    {
        if (!headerWritten) return;
        InvalidOperationException? failure = null;
        (int Trailer, int File) status;
        try
        {
            if (flushEncoder) Encode(encoder, null, packet, write: true);
        }
        catch (InvalidOperationException error)
        {
            // Save the video already muxed even if the encoder stops while flushing.
            failure = error;
        }
        finally
        {
            status = CloseFile();
        }

        var errors = new List<string>();
        if (status.Trailer < 0) errors.Add(ErrorMessage(status.Trailer, "couldn't complete the file"));
        if (status.File < 0) errors.Add(ErrorMessage(status.File, "couldn't close the file"));
        if (!wrotePacket && (encoderFailed || failure is EncoderFailure))
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                errors.Add($"couldn't remove the empty file ({error.Message})");
            }
        }
        if (errors.Count != 0)
        {
            if (failure != null) errors.Insert(0, failure.Message);
            string message = string.Join("; ", errors);
            if (failure is EncoderFailure) throw new EncoderFailure(message, failure);
            throw new InvalidOperationException(message, failure);
        }
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private int Encode(AVCodecContext* context, AVFrame* input, AVPacket* output, bool write)
    {
        int status = ffmpeg.avcodec_send_frame(context, input);
        int packets = 0;
        if (status == TryAgain)
        {
            packets = Drain(context, output, write);
            status = ffmpeg.avcodec_send_frame(context, input);
        }
        if (status < 0)
            throw new EncoderFailure(ErrorMessage(status, input == null ? "couldn't flush the encoder" : "the encoder refused a picture"));
        return packets + Drain(context, output, write);
    }

    private int Drain(AVCodecContext* context, AVPacket* output, bool write)
    {
        int packets = 0;
        while (true)
        {
            int status = ffmpeg.avcodec_receive_packet(context, output);
            if (status == TryAgain || status == ffmpeg.AVERROR_EOF) return packets;
            if (status < 0) throw new EncoderFailure(ErrorMessage(status, "couldn't get video from the encoder"));
            bool hasVideo = output->size > 0;
            if (write)
            {
                ffmpeg.av_packet_rescale_ts(output, context->time_base, stream->time_base);
                output->stream_index = stream->index;
                Check(ffmpeg.av_interleaved_write_frame(format, output), "couldn't write to the file");
                wrotePacket |= hasVideo;
            }
            ffmpeg.av_packet_unref(output);
            if (hasVideo) packets++;
        }
    }

    private (int Trailer, int File) CloseFile()
    {
        int trailer = 0;
        if (headerWritten)
        {
            // FFmpeg frees the muxer's private data even when writing the trailer fails.
            headerWritten = false;
            trailer = ffmpeg.av_write_trailer(format);
        }
        int file = format->pb == null ? 0 : ffmpeg.avio_closep(&format->pb);
        return (trailer, file);
    }

    private static string ErrorMessage(int status, string what) => $"{what} ({FFmpegLibraries.Describe(status)})";

    private static void Check(int status, string what)
    {
        if (status < 0) throw new InvalidOperationException(ErrorMessage(status, what));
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
            CloseFile();
            ffmpeg.avformat_free_context(format);
            format = null;
        }
    }
}

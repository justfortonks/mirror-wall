using System.Buffers;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// A decoded picture in BGRA, shared by everything that shows or saves it (the tile, the slot's
/// own window, the OBS feed, screenshots, recordings). Its pixels come from a pool and go back
/// when the last holder releases it.
/// </summary>
public sealed class Picture
{
    public int Width { get; }
    public int Height { get; }
    /// <summary>Bytes per row: rounded up to 64, because swscale's fast conversion leaves the last
    /// few pixels of each row unwritten when rows aren't aligned, which showed as a faint line
    /// down the right edge of a 994-pixel-wide picture.</summary>
    public int Stride { get; }
    public byte[] Pixels { get; }
    /// <summary>The frame's RTP timestamp, or null for a still (a standby picture).</summary>
    public uint? RtpTimestamp { get; }
    private int references = 1;

    public Picture(int width, int height, uint? rtpTimestamp)
    {
        Width = width;
        Height = height;
        RtpTimestamp = rtpTimestamp;
        Stride = (width * 4 + 63) & ~63;
        Pixels = ArrayPool<byte>.Shared.Rent(Stride * height);
    }

    public int Length => Stride * Height;

    /// <summary>Another holder; each must <see cref="Release"/>.</summary>
    public Picture Retain()
    {
        Interlocked.Increment(ref references);
        return this;
    }

    public void Release()
    {
        if (Interlocked.Decrement(ref references) == 0) ArrayPool<byte>.Shared.Return(Pixels);
    }
}

/// <summary>What a test makes the decoder act as if the PC had, since the tests' machines may have no graphics card.</summary>
internal enum GpuPretence
{
    /// <summary>The real thing: a Direct3D 11 device if there is one.</summary>
    None,
    /// <summary>A card that decodes: the processor's pictures count as the card's.</summary>
    Works,
    /// <summary>A card with no decoder for this video: the context has a card, but FFmpeg decodes on the processor.</summary>
    Declined,
}

/// <summary>
/// Decodes one slot's H.264 or H.265 frames with FFmpeg and converts each picture to BGRA, on the
/// graphics card where Windows lets it (Direct3D 11 video decoding) and on the processor where it
/// doesn't. Created per codec: the slot makes a new one when the stream switches.
///
/// Frames are decoded the moment they arrive, one at a time, with no reordering delay (iPhones
/// don't use B-frames), which keeps the picture as current as the Mac's.
///
/// The graphics card does the decoding itself, which is the heavy part; the picture is then copied
/// back to the computer's memory (everything else in the app, from the tile to the OBS feed and the
/// recording, takes BGRA pixels from there) and turned into BGRA by the processor, as before.
///
/// When the card has no decoder for the video, FFmpeg decodes it on the processor. When the card's
/// decoder fails (see <see cref="HardwareDecodeWatch"/>), a new processor decoder takes over. It
/// replays the frames since the last keyframe if they were kept (<see cref="FrameReplay"/>).
/// </summary>
internal sealed unsafe class VideoDecoder : IDisposable
{
    public VideoCodec Codec { get; }
    /// <summary>Whether this decoder was asked to use the GPU. Stays the same if it falls back to the CPU.</summary>
    public bool RequestedHardwareDecoding { get; }
    /// <summary>Whether the pictures are coming from the graphics card now.</summary>
    public bool OnGpu { get; private set; }
    /// <summary>Whether fallback left the picture stuck waiting for the phone's next keyframe.</summary>
    public bool IsPictureStuck { get; private set; }
    /// <summary>"GPU (D3D11)" or "CPU": where the pictures are decoded, for Stats for Nerds.</summary>
    public string Description => OnGpu ? "GPU (D3D11)" : "CPU";

    private AVCodecContext* context;
    private AVFrame* frame;
    /// <summary>The picture copied back from the graphics card, kept to reuse its memory.</summary>
    private AVFrame* downloaded;
    private AVPacket* packet;
    private SwsContext* scaler;
    private (int Width, int Height, AVPixelFormat Format, AVColorSpace Space, AVColorRange Range) scalerInput;
    private bool waitingForKeyframe = true;

    private readonly Action<string>? notice;
    /// <summary>For tests, which have no graphics card (see <see cref="GpuPretence"/>).</summary>
    private GpuPretence pretence;
    /// <summary>For tests: makes the pretend card produce nothing, as a failed one would.</summary>
    internal bool PretendGpuBroken { get; set; }
    /// <summary>For tests: makes opening the processor decoder fail.</summary>
    internal bool PretendCpuOpenFails { get; set; }
    /// <summary>Only while the context has a graphics card to decode on (it may still end up decoding on
    /// the processor, if the card has no decoder for this video: see <see cref="NoteDecoder"/>).</summary>
    private HardwareDecodeWatch? watch;
    private FrameReplay? replay;
    private bool announced;

    /// <param name="useGpu">Try the graphics card first.</param>
    /// <param name="notice">Told in a sentence, on the decoding thread, which decoder is in use and when it changes.</param>
    /// <param name="pretence">Only for tests.</param>
    internal VideoDecoder(VideoCodec codec, bool useGpu, Action<string>? notice = null, GpuPretence pretence = GpuPretence.None)
    {
        Codec = codec;
        RequestedHardwareDecoding = useGpu;
        this.notice = notice;
        this.pretence = useGpu ? pretence : GpuPretence.None;
        frame = ffmpeg.av_frame_alloc();
        downloaded = ffmpeg.av_frame_alloc();
        packet = ffmpeg.av_packet_alloc();
        try
        {
            context = Open(useGpu, out string? gpuProblem, out bool hasDevice);
            if (hasDevice)
            {
                watch = new HardwareDecodeWatch();
                replay = new FrameReplay();
            }
            else
            {
                notice?.Invoke(useGpu ? $"Can't decode on the GPU ({gpuProblem}); decoding on the CPU instead."
                                      : "Decoding on the CPU because GPU decoding is off.");
                announced = true;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens a decoder: with a Direct3D 11 device if asked and one can be made, else without. A failure
    /// to open with the device is not an error: it is tried again without.
    /// </summary>
    private AVCodecContext* Open(bool useGpu, out string? gpuProblem, out bool hasDevice)
    {
        gpuProblem = null;
        hasDevice = false;
        AVCodec* decoder = ffmpeg.avcodec_find_decoder(Codec == VideoCodec.Hevc ? AVCodecID.AV_CODEC_ID_HEVC : AVCodecID.AV_CODEC_ID_H264);
        if (decoder == null) throw new InvalidOperationException($"FFmpeg has no {Codec} decoder");
        for (bool withDevice = useGpu; ; withDevice = false)
        {
            AVCodecContext* opened = ffmpeg.avcodec_alloc_context3(decoder);
            opened->flags |= ffmpeg.AV_CODEC_FLAG_LOW_DELAY;
            // One thread: frame threading would hold each picture back a frame per extra thread.
            opened->thread_count = 1;
            if (withDevice)
            {
                if (pretence == GpuPretence.None)
                {
                    AVBufferRef* device = null;
                    int deviceStatus = ffmpeg.av_hwdevice_ctx_create(&device, AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA, null, null, 0);
                    if (deviceStatus < 0)
                    {
                        gpuProblem = FFmpegLibraries.Describe(deviceStatus);
                        ffmpeg.avcodec_free_context(&opened);
                        continue;
                    }
                    // The context takes the device (and frees it with itself).
                    opened->hw_device_ctx = device;
                }
                // FFmpeg offers its choice of picture format to ChooseFormat, which takes Direct3D 11 when
                // the card can decode this video.
                opened->get_format = new AVCodecContext_get_format_func { Pointer = ChooseFormatPointer };
            }
            int status = !withDevice && PretendCpuOpenFails ? ffmpeg.AVERROR(ffmpeg.EINVAL) : ffmpeg.avcodec_open2(opened, decoder, null);
            if (status < 0)
            {
                ffmpeg.avcodec_free_context(&opened);
                if (!withDevice) throw new InvalidOperationException($"couldn't open the {Codec} decoder ({FFmpegLibraries.Describe(status)})");
                gpuProblem = FFmpegLibraries.Describe(status);
                continue;
            }
            hasDevice = withDevice;
            return opened;
        }
    }

    private static readonly AVCodecContext_get_format ChooseFormatCallback = ChooseFormat;
    private static readonly IntPtr ChooseFormatPointer = Marshal.GetFunctionPointerForDelegate(ChooseFormatCallback);

    /// <summary>
    /// FFmpeg asks which picture format to decode to, offering the ones this video can use, best first.
    /// Direct3D 11 means the graphics card; if it isn't offered (or was offered and then couldn't be
    /// set up, which FFmpeg answers by asking again without it), the first ordinary format is taken,
    /// which makes FFmpeg decode on the processor, as without a card.
    /// </summary>
    internal static AVPixelFormat ChooseFormat(AVCodecContext* context, AVPixelFormat* formats)
    {
        var firstOrdinary = AVPixelFormat.AV_PIX_FMT_NONE;
        try
        {
            for (var format = formats; *format != AVPixelFormat.AV_PIX_FMT_NONE; format++)
            {
                if (*format == AVPixelFormat.AV_PIX_FMT_D3D11) return *format;
                var description = ffmpeg.av_pix_fmt_desc_get(*format);
                if (firstOrdinary == AVPixelFormat.AV_PIX_FMT_NONE && description != null && (description->flags & ffmpeg.AV_PIX_FMT_FLAG_HWACCEL) == 0)
                    firstOrdinary = *format;
            }
        }
        catch
        {
            // An exception can't cross back into FFmpeg; none is expected.
        }
        return firstOrdinary;
    }

    /// <summary>
    /// Decodes a frame and returns its picture, or null if there's none to show yet (waiting for a
    /// keyframe, or a decoding error, after which it waits for the next keyframe).
    /// </summary>
    public Picture? Decode(VideoFrame videoFrame)
    {
        if (context == null) throw new InvalidOperationException($"The {Codec} decoder is not open");
        bool isKeyframe = videoFrame.IsKeyframe;
        if (waitingForKeyframe)
        {
            if (!isKeyframe) return null;
            waitingForKeyframe = false;
        }
        // Access unit delimiters carry nothing the decoder needs.
        byte[] data = videoFrame.ToAnnexB(nal => !IsDelimiter(nal));
        if (data.Length == 0) return null;

        replay?.Add(data, videoFrame.Timestamp, isKeyframe);
        var picture = DecodeBytes(data, videoFrame.Timestamp, out bool failed);
        if (watch != null)
        {
            watch.Record(picture != null, failed);
            if (watch.Verdict is { } verdict)
            {
                picture?.Release();
                return FallBackToCpu(verdict);
            }
        }
        if (picture != null) IsPictureStuck = false;
        return picture;
    }

    private Picture? DecodeBytes(byte[] data, uint timestamp, out bool failed)
    {
        failed = false;
        if (pretence == GpuPretence.Works && PretendGpuBroken)
        {
            failed = true;
            return null;
        }
        Picture? picture = null;
        fixed (byte* bytes = data)
        {
            packet->data = bytes;
            packet->size = data.Length;
            packet->pts = timestamp;
            int status = ffmpeg.avcodec_send_packet(context, packet);
            packet->data = null;
            packet->size = 0;
            // A damaged frame is dropped and decoding carries on: an iPhone may not send another
            // keyframe for a long time, so waiting for one could freeze a still screen.
            if (status < 0 && status != ffmpeg.AVERROR(ffmpeg.EAGAIN))
            {
                failed = true;
                return null;
            }
        }
        while (true)
        {
            int status = ffmpeg.avcodec_receive_frame(context, frame);
            if (status < 0)
            {
                // EAGAIN: it needs more data. Anything else is an error.
                if (status != ffmpeg.AVERROR(ffmpeg.EAGAIN)) failed = true;
                break;
            }
            picture?.Release();
            picture = ConvertDecoded(frame, timestamp, ref failed);
            ffmpeg.av_frame_unref(frame);
        }
        return picture;
    }

    /// <summary>Takes a decoded frame, from the card or the processor, to a picture.</summary>
    private Picture? ConvertDecoded(AVFrame* decoded, uint timestamp, ref bool failed)
    {
        bool onGpu = decoded->format == (int)AVPixelFormat.AV_PIX_FMT_D3D11;
        if (pretence == GpuPretence.Works)
        {
            NoteDecoder(true);
            return Convert(decoded, timestamp);
        }
        if (!onGpu)
        {
            NoteDecoder(false);
            return Convert(decoded, timestamp);
        }
        // Copy the picture back from the card (an NV12 picture, usually). The destination is kept
        // from one frame to the next while the size stays the same, so its memory is reused.
        if (downloaded->buf[0] != null && (downloaded->width != decoded->width || downloaded->height != decoded->height))
            ffmpeg.av_frame_unref(downloaded);
        if (ffmpeg.av_hwframe_transfer_data(downloaded, decoded, 0) < 0)
        {
            ffmpeg.av_frame_unref(downloaded);
            failed = true;
            return null;
        }
        // The transfer carries the pixels only: the colour tags come from the decoded frame.
        downloaded->colorspace = decoded->colorspace;
        downloaded->color_range = decoded->color_range;
        NoteDecoder(true);
        return Convert(downloaded, timestamp);
    }

    /// <summary>Says which decoder the pictures are coming from, the first time and whenever it changes.</summary>
    private void NoteDecoder(bool onGpu)
    {
        if (announced && onGpu == OnGpu) return;
        bool wasAnnounced = announced;
        announced = true;
        OnGpu = onGpu;
        if (onGpu)
        {
            string adapter = GpuAdapter.DefaultName() is { } name ? $" ({name})" : "";
            notice?.Invoke($"Decoding on the GPU{adapter}.");
        }
        else if (watch != null)
        {
            // The context has a card but FFmpeg is decoding on the processor: the card has no decoder for
            // this video. Nothing to watch then.
            notice?.Invoke(wasAnnounced ? "The GPU can't decode this video any more; decoding on the CPU instead."
                                        : "The GPU can't decode this video; decoding on the CPU instead.");
            watch = null;
            replay = null;
        }
    }

    /// <summary>
    /// The graphics card's decoder isn't working: opens a decoder without it and catches it up on the
    /// frames since the last keyframe, if they were all kept, and returns the picture they end on.
    /// Otherwise it waits for the next keyframe.
    /// </summary>
    private Picture? FallBackToCpu(string reason)
    {
        notice?.Invoke($"The GPU stopped decoding this video ({reason}); decoding on the CPU instead.");
        var kept = replay;
        watch = null;
        replay = null;
        var old = context;
        ffmpeg.avcodec_free_context(&old);
        context = null;
        pretence = GpuPretence.None;
        OnGpu = false;
        context = Open(false, out _, out _);
        announced = true;
        Picture? last = null;
        if (kept is { CanReplay: true })
        {
            foreach (var replayed in kept.Frames)
            {
                var picture = DecodeBytes(replayed.Data, replayed.Timestamp, out _);
                if (picture == null) continue;
                last?.Release();
                last = picture;
            }
        }
        if (last == null)
        {
            waitingForKeyframe = true;
            IsPictureStuck = true;
            notice?.Invoke("Waiting for the phone's next keyframe.");
        }
        return last;
    }

    private bool IsDelimiter(byte[] nal) => Codec == VideoCodec.Hevc
        ? HevcNalType.Of(nal) == HevcNalType.AccessUnitDelimiter
        : H264NalType.Of(nal) == H264NalType.AccessUnitDelimiter;

    /// <summary>The decoded picture as BGRA, with the colours the phone tagged it with.</summary>
    private Picture? Convert(AVFrame* decoded, uint timestamp)
    {
        int width = decoded->width, height = decoded->height;
        if (width <= 0 || height <= 0) return null;
        var format = (AVPixelFormat)decoded->format;
        var input = (width, height, format, decoded->colorspace, decoded->color_range);
        if (scaler == null || input != scalerInput)
        {
            scaler = ffmpeg.sws_getCachedContext(scaler, width, height, format, width, height, AVPixelFormat.AV_PIX_FMT_BGRA,
                (int)SwsFlags.SWS_POINT, null, null, null);
            if (scaler == null) return null;
            // iPhones send BT.709, usually limited range; swscale assumes BT.601 unless told.
            int space = decoded->colorspace == AVColorSpace.AVCOL_SPC_BT470BG || decoded->colorspace == AVColorSpace.AVCOL_SPC_SMPTE170M
                ? ffmpeg.SWS_CS_ITU601 : ffmpeg.SWS_CS_ITU709;
            int* coefficients = ffmpeg.sws_getCoefficients(space);
            var table = new int_array4();
            for (uint i = 0; i < 4; i++) table[i] = coefficients[i];
            int fullRange = decoded->color_range == AVColorRange.AVCOL_RANGE_JPEG ? 1 : 0;
            ffmpeg.sws_setColorspaceDetails(scaler, table, fullRange, table, 1, 0, 1 << 16, 1 << 16);
            scalerInput = input;
        }
        var picture = new Picture(width, height, timestamp);
        fixed (byte* pixels = picture.Pixels)
        {
            var destination = new byte_ptrArray4();
            destination[0] = pixels;
            var strides = new int_array4();
            strides[0] = picture.Stride;
            ffmpeg.sws_scale(scaler, decoded->data, decoded->linesize, 0, height, destination, strides);
        }
        return picture;
    }

    public void Dispose()
    {
        if (scaler != null) ffmpeg.sws_freeContext(scaler);
        scaler = null;
        var frameToFree = frame;
        ffmpeg.av_frame_free(&frameToFree);
        frame = null;
        var downloadedToFree = downloaded;
        ffmpeg.av_frame_free(&downloadedToFree);
        downloaded = null;
        var packetToFree = packet;
        ffmpeg.av_packet_free(&packetToFree);
        packet = null;
        var contextToFree = context;
        ffmpeg.avcodec_free_context(&contextToFree);
        context = null;
    }
}

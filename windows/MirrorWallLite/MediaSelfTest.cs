using System.Runtime.InteropServices;
using System.Text;
using FFmpeg.AutoGen;
using MirrorWall.Core;

namespace MirrorWall;

internal static class MediaSelfTest
{
    // One red 32x32 baseline frame (SPS, PPS, IDR), generated with libx264,
    // no SEI. The fallback also uses this access unit as already encoded input.
    private static readonly VideoFrame Red = new(new[]
    {
        Convert.FromBase64String("Z0LACtkJbARAAAADAEAAAAyDxImS"),
        Convert.FromBase64String("aMuDyyA="),
        Convert.FromBase64String("ZYiECvEYoAAkAxwABDrjgACXxJ114A=="),
    }, 0);

    public static void Decode(SlotRenderer renderer)
    {
        if (!renderer.Render(Red, Clock.Now))
            throw new InvalidDataException("No picture from H.264 decoder.");
    }

    // Run after SlotRenderer's dispatcher update. This checks the actual WPF bitmap.
    public static void CheckPicture(SlotRenderer renderer)
    {
        var bitmap = renderer.Bitmap;
        if (bitmap == null || bitmap.PixelWidth != 32 || bitmap.PixelHeight != 32)
            throw new InvalidDataException("Expected a 32×32 bitmap.");
        byte[] pixels = new byte[32 * 32 * 4];
        bitmap.CopyPixels(pixels, 32 * 4, 0);
        if (pixels[2] < 200 || pixels[1] > 60 || pixels[0] > 60)
            throw new InvalidDataException("Expected a red H.264 picture.");
    }

    public static unsafe void Record(string folder, Action<string> log)
    {
        if (ffmpeg.avcodec_find_encoder_by_name("h264_mf") == null)
            throw new InvalidOperationException("The packaged FFmpeg lacks h264_mf.");

        string? failure = null;
        var recorder = new SlotRecorder(folder, "Test");
        recorder.OnError = reason => failure = reason;
        try
        {
            double start = Clock.Now - 1;
            for (int i = 0; i < 25; i++)
            {
                uint rtp = (uint)i * 3600;
                var frame = new Picture(640, 480, rtp);
                try
                {
                    frame.Pixels.AsSpan(0, frame.Length).Fill((byte)(10 * i));
                    recorder.Append(frame, rtp, start + i / 25.0);
                }
                finally { frame.Release(); }
            }
        }
        finally { recorder.Close(); }

        if (failure != null)
        {
            // Only allow the specific avcodec_open2 failure on hosted CI. Missing
            // encoders, bad DLLs, write errors and trailer failures must still fail.
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
                !failure.StartsWith("no H.264 encoder would record", StringComparison.Ordinal) ||
                !failure.Contains("(h264_mf:")) throw new InvalidOperationException(failure);
            log($"FALLBACK: {failure}. Testing MP4 muxing only. Media Foundation encoding unverified.");
            MuxSample(Path.Combine(folder, "fallback.mp4"));
        }
        string path = Directory.GetFiles(folder, "*.mp4").Single();
        try { CheckMp4(path); }
        finally { File.Delete(path); }
        log(failure == null ? "SlotRecorder encoded and finalized MP4." : "MP4 muxer fallback finalized MP4.");
    }

    private static unsafe void MuxSample(string path)
    {
        static void Check(int status)
        {
            if (status < 0) throw new InvalidOperationException("MP4 fallback: " + FFmpegLibraries.Describe(status));
        }

        AVFormatContext* output = null;
        AVPacket* packet = null;
        AVDictionary* options = null;
        try
        {
            Check(ffmpeg.avformat_alloc_output_context2(&output, null, "mp4", path));
            AVStream* stream = ffmpeg.avformat_new_stream(output, null);
            if (stream == null) throw new OutOfMemoryException();
            stream->time_base = new AVRational { num = 1, den = 90000 };
            var codec = stream->codecpar;
            codec->codec_type = AVMediaType.AVMEDIA_TYPE_VIDEO;
            codec->codec_id = AVCodecID.AV_CODEC_ID_H264;
            codec->width = codec->height = 32;
            byte[] headers = Red.ToAnnexB(nal => H264NalType.Of(nal) != H264NalType.Idr);
            codec->extradata = (byte*)ffmpeg.av_mallocz((ulong)(headers.Length + ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE));
            if (codec->extradata == null) throw new OutOfMemoryException();
            codec->extradata_size = headers.Length;
            Marshal.Copy(headers, 0, (IntPtr)codec->extradata, headers.Length);
            Check(ffmpeg.avio_open(&output->pb, path, ffmpeg.AVIO_FLAG_WRITE));
            Check(ffmpeg.av_dict_set(&options, "movflags", "frag_keyframe+empty_moov+delay_moov+default_base_moof", 0));
            Check(ffmpeg.avformat_write_header(output, &options));

            byte[] data = Red.ToAnnexB();
            packet = ffmpeg.av_packet_alloc();
            if (packet == null) throw new OutOfMemoryException();
            Check(ffmpeg.av_new_packet(packet, data.Length));
            Marshal.Copy(data, 0, (IntPtr)packet->data, data.Length);
            packet->stream_index = stream->index;
            packet->pts = packet->dts = 0;
            packet->duration = 90000;
            packet->flags = ffmpeg.AV_PKT_FLAG_KEY;
            Check(ffmpeg.av_interleaved_write_frame(output, packet));
            Check(ffmpeg.av_write_trailer(output));
            Check(ffmpeg.avio_closep(&output->pb));
        }
        finally
        {
            ffmpeg.av_dict_free(&options);
            ffmpeg.av_packet_free(&packet);
            if (output != null)
            {
                if (output->pb != null) ffmpeg.avio_closep(&output->pb);
                ffmpeg.avformat_free_context(output);
            }
        }
    }

    // Both paths write small fragmented MP4s. Check top-level box boundaries
    // and the final random-access index written by av_write_trailer.
    private static void CheckMp4(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        var file = reader.BaseStream;
        var boxes = new List<string>();
        while (file.Position < file.Length)
        {
            long start = file.Position;
            int size = System.Net.IPAddress.NetworkToHostOrder(reader.ReadInt32());
            if (size <= 8 || start + size > file.Length) throw new InvalidDataException("Empty or truncated MP4 box.");
            boxes.Add(Encoding.ASCII.GetString(reader.ReadBytes(4)));
            file.Position = start + size;
        }
        if (boxes.FirstOrDefault() != "ftyp" || !boxes.Contains("moov") || !boxes.Contains("moof") ||
            !boxes.Contains("mdat") || boxes.LastOrDefault() != "mfra")
            throw new InvalidDataException("Incomplete fragmented MP4: " + string.Join(", ", boxes));
    }
}

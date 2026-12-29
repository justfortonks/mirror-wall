using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FFmpeg.AutoGen;
using MirrorWall.Core;
using Xunit.Abstractions;

namespace MirrorWall.Tests;

public sealed unsafe class DecoderTests
{
    private readonly ITestOutputHelper output;

    public DecoderTests(ITestOutputHelper output)
    {
        this.output = output;
        FFmpegLibraries.Load();
    }

    // MARK: Streams

    /// <summary>A stream from the streams folder, cut into frames as the app's depacketizer would.</summary>
    private static List<VideoFrame> Load(string name, VideoCodec codec)
    {
        var frames = new List<VideoFrame>();
        var current = new List<byte[]>();
        bool hasPictureData = false;
        uint timestamp = 0;
        foreach (var nal in SplitNalUnits(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "streams", name))))
        {
            int type = codec == VideoCodec.H264 ? nal[0] & 0x1F : (nal[0] >> 1) & 0x3F;
            bool isPictureData = codec == VideoCodec.H264 ? type is >= 1 and <= 5 : type < 32;
            if (hasPictureData)
            {
                // Anything after a picture's slice starts the next frame.
                frames.Add(new VideoFrame(current, timestamp, codec));
                timestamp += 3000;
                current = new List<byte[]>();
                hasPictureData = false;
            }
            current.Add(nal);
            if (isPictureData) hasPictureData = true;
        }
        if (current.Count > 0) frames.Add(new VideoFrame(current, timestamp, codec));
        return frames;
    }

    private static List<byte[]> SplitNalUnits(byte[] data)
    {
        var codes = new List<(int Start, int Length)>();
        for (int i = 0; i + 3 < data.Length; i++)
        {
            if (data[i] != 0 || data[i + 1] != 0) continue;
            int length = data[i + 2] == 1 ? 3 : data[i + 2] == 0 && data[i + 3] == 1 ? 4 : 0;
            if (length == 0) continue;
            codes.Add((i, length));
            i += length - 1;
        }
        var units = new List<byte[]>();
        for (int n = 0; n < codes.Count; n++)
        {
            int begin = codes[n].Start + codes[n].Length;
            int end = n + 1 < codes.Count ? codes[n + 1].Start : data.Length;
            units.Add(data[begin..end]);
        }
        return units;
    }

    // MARK: Running a decoder

    /// <summary>The pictures one run gave, as their pixels (null where a frame gave none).</summary>
    private sealed record Run(List<byte[]?> Pictures, List<bool> Stuck, List<string> Notices, string Description, bool RequestedHardwareDecoding)
    {
        public int Count => Pictures.Count(picture => picture != null);
    }

    private static Run Decode(List<VideoFrame> frames, bool useGpu, GpuPretence pretence = GpuPretence.None, Action<int, VideoDecoder>? beforeFrame = null)
    {
        var notices = new List<string>();
        using var decoder = new Disposable(new VideoDecoder(frames[0].Codec, useGpu, notices.Add, pretence));
        var pictures = new List<byte[]?>();
        var stuck = new List<bool>();
        for (int i = 0; i < frames.Count; i++)
        {
            beforeFrame?.Invoke(i, decoder.Value);
            var picture = decoder.Value.Decode(frames[i]);
            pictures.Add(picture == null ? null : Pixels(picture));
            stuck.Add(decoder.Value.IsPictureStuck);
            picture?.Release();
        }
        return new Run(pictures, stuck, notices, decoder.Value.Description, decoder.Value.RequestedHardwareDecoding);
    }

    private sealed class Disposable(VideoDecoder value) : IDisposable
    {
        public VideoDecoder Value { get; } = value;
        public void Dispose() => Value.Dispose();
    }

    /// <summary>The picture's visible pixels, without the row padding.</summary>
    private static byte[] Pixels(Picture picture)
    {
        var pixels = new byte[picture.Width * 4 * picture.Height];
        for (int row = 0; row < picture.Height; row++)
            Buffer.BlockCopy(picture.Pixels, row * picture.Stride, pixels, row * picture.Width * 4, picture.Width * 4);
        return pixels;
    }

    private static string Hash(byte[]? pixels) => pixels == null ? "-" : Convert.ToHexString(SHA256.HashData(pixels))[..12];

    private static IEnumerable<string> Hashes(Run run) => run.Pictures.Select(Hash);

    /// <summary>The average difference per byte between two pictures.</summary>
    private static double Difference(byte[] a, byte[] b)
    {
        Assert.Equal(a.Length, b.Length);
        long total = 0;
        for (int i = 0; i < a.Length; i++) total += Math.Abs(a[i] - b[i]);
        return (double)total / a.Length;
    }

    public static IEnumerable<object[]> Streams() => new[]
    {
        new object[] { "h264-short.h264", VideoCodec.H264 },
        new object[] { "hevc-short.hevc", VideoCodec.Hevc },
    };

    // MARK: Tests

    [Theory]
    [MemberData(nameof(Streams))]
    public void TheProcessorDecodesEveryFrame(string name, VideoCodec codec)
    {
        var frames = Load(name, codec);
        var run = Decode(frames, useGpu: false);
        Assert.Equal(frames.Count, run.Count);
        Assert.True(run.Pictures.Select(Hash).Distinct().Count() > frames.Count / 2, "the pictures should differ from each other");
        Assert.Equal("Decoding on the CPU because GPU decoding is off.", Assert.Single(run.Notices));
        Assert.Equal("CPU", run.Description);
        Assert.False(run.RequestedHardwareDecoding);
    }

    /// <summary>The machine running this may or may not have a graphics card that can decode; either way the
    /// picture must come through, and be the same picture.</summary>
    [Theory]
    [MemberData(nameof(Streams))]
    public void AskingForTheGpuAlwaysGivesThePicture(string name, VideoCodec codec)
    {
        var frames = Load(name, codec);
        var processor = Decode(frames, useGpu: false);
        var asked = Decode(frames, useGpu: true);
        output.WriteLine($"{name}: {asked.Description}; " + string.Join(" | ", asked.Notices));
        Assert.Equal(frames.Count, asked.Count);
        Assert.NotEmpty(asked.Notices);
        Assert.Contains(asked.Notices, notice => notice.Contains("GPU"));
        for (int i = 0; i < frames.Count; i++)
        {
            if (asked.Description == "CPU")
                Assert.Equal(Hash(processor.Pictures[i]), Hash(asked.Pictures[i]));
            else
                Assert.True(Difference(processor.Pictures[i]!, asked.Pictures[i]!) < 2.0, $"frame {i} from the card differs from the processor's");
        }
    }

    [Theory]
    [MemberData(nameof(Streams))]
    public void ACardThatWorksIsLeftAlone(string name, VideoCodec codec)
    {
        var frames = Load(name, codec);
        var processor = Decode(frames, useGpu: false);
        var run = Decode(frames, useGpu: true, GpuPretence.Works);
        Assert.Equal(Hashes(processor), Hashes(run));
        // The adapter's name comes after it on Windows ("Decoding on the GPU (Intel(R) UHD Graphics)."), and not elsewhere.
        var notice = Assert.Single(run.Notices);
        Assert.StartsWith("Decoding on the GPU", notice);
        Assert.Equal("GPU (D3D11)", run.Description);
    }

    [Theory]
    [MemberData(nameof(Streams))]
    public void ACardWithNoDecoderForTheVideoLeavesItToTheProcessor(string name, VideoCodec codec)
    {
        var frames = Load(name, codec);
        var processor = Decode(frames, useGpu: false);
        var run = Decode(frames, useGpu: true, GpuPretence.Declined);
        Assert.Equal(Hashes(processor), Hashes(run));
        Assert.Equal(new[] { "The GPU can't decode this video; decoding on the CPU instead." }, run.Notices);
        Assert.Equal("CPU", run.Description);
    }

    [Fact]
    public void ACardThatStopsMidStreamHandsOverWithoutLosingThePicture()
    {
        var frames = Load("h264-short.h264", VideoCodec.H264); // one keyframe, at the start
        var processor = Decode(frames, useGpu: false);
        const int dies = 20;
        var run = Decode(frames, useGpu: true, GpuPretence.Works, (i, decoder) => { if (i == dies) decoder.PretendGpuBroken = true; });

        int refused = HardwareDecodeWatch.FailedFramesAllowed;
        // Frames before it stopped are normal; the ones it refused give nothing, until the eighth, when the
        // processor catches up on everything since the keyframe and shows the right picture for that frame.
        Assert.Equal(Hashes(processor).Take(dies), Hashes(run).Take(dies));
        Assert.All(run.Pictures.Skip(dies).Take(refused - 1), picture => Assert.Null(picture));
        Assert.Equal(Hash(processor.Pictures[dies + refused - 1]), Hash(run.Pictures[dies + refused - 1]));
        // After that it carries on, with no keyframe needed.
        Assert.Equal(Hashes(processor).Skip(dies + refused), Hashes(run).Skip(dies + refused));
        Assert.DoesNotContain(true, run.Stuck);
        Assert.Equal(2, run.Notices.Count);
        Assert.Contains("stopped decoding", run.Notices[1]);
        Assert.Equal("CPU", run.Description);
        Assert.True(run.RequestedHardwareDecoding);
    }

    [Fact]
    public void AFailedCpuOpenLeavesTheDecoderClosed()
    {
        var frames = Load("h264-short.h264", VideoCodec.H264);
        using var decoder = new VideoDecoder(VideoCodec.H264, useGpu: true, pretence: GpuPretence.Works);
        var picture = decoder.Decode(frames[0]);
        Assert.NotNull(picture);
        picture.Release();
        decoder.PretendGpuBroken = true;
        decoder.PretendCpuOpenFails = true;
        int fallback = HardwareDecodeWatch.FailedFramesAllowed;
        for (int i = 1; i < fallback; i++) Assert.Null(decoder.Decode(frames[i]));

        var openError = Assert.Throws<InvalidOperationException>(() => decoder.Decode(frames[fallback]));
        Assert.Contains("couldn't open", openError.Message);
        Assert.Throws<InvalidOperationException>(() => decoder.Decode(frames[fallback + 1]));
        decoder.Dispose();
        decoder.Dispose();
    }

    [Fact]
    public void ACardThatStopsAfterALongStretchWaitsForTheNextKeyframe()
    {
        var frames = Load("h264-long.h264", VideoCodec.H264);
        const int nextKeyframe = 350;
        Assert.Equal(new[] { 0, nextKeyframe }, frames.Select((frame, i) => (frame, i)).Where(pair => pair.frame.IsKeyframe).Select(pair => pair.i));
        var processor = Decode(frames, useGpu: false);
        const int dies = 310; // more than a replay keeps
        var run = Decode(frames, useGpu: true, GpuPretence.Works, (i, decoder) => { if (i == dies) decoder.PretendGpuBroken = true; });

        Assert.Equal(Hashes(processor).Take(dies), Hashes(run).Take(dies));
        Assert.All(run.Pictures.Skip(dies).Take(nextKeyframe - dies), picture => Assert.Null(picture));
        Assert.Equal(Hashes(processor).Skip(nextKeyframe), Hashes(run).Skip(nextKeyframe));
        Assert.NotNull(run.Pictures[nextKeyframe]);
        int stuckAt = dies + HardwareDecodeWatch.FailedFramesAllowed - 1;
        Assert.Equal(Enumerable.Range(0, frames.Count).Select(i => i >= stuckAt && i < nextKeyframe), run.Stuck);
        Assert.Contains("Waiting for the phone's next keyframe.", run.Notices);
    }

    [Fact]
    public void FormatChoiceTakesDirect3D11OtherwiseTheFirstOrdinaryFormat()
    {
        var withD3D11 = new[] { AVPixelFormat.AV_PIX_FMT_CUDA, AVPixelFormat.AV_PIX_FMT_D3D11, AVPixelFormat.AV_PIX_FMT_YUV420P, AVPixelFormat.AV_PIX_FMT_NONE };
        var without = new[] { AVPixelFormat.AV_PIX_FMT_CUDA, AVPixelFormat.AV_PIX_FMT_QSV, AVPixelFormat.AV_PIX_FMT_YUVJ420P, AVPixelFormat.AV_PIX_FMT_YUV420P, AVPixelFormat.AV_PIX_FMT_NONE };
        var onlyCard = new[] { AVPixelFormat.AV_PIX_FMT_CUDA, AVPixelFormat.AV_PIX_FMT_NONE };
        var native = (delegate* unmanaged[Cdecl]<AVCodecContext*, AVPixelFormat*, AVPixelFormat>)
            Marshal.GetFunctionPointerForDelegate<AVCodecContext_get_format>(VideoDecoder.ChooseFormat);
        fixed (AVPixelFormat* a = withD3D11)
        fixed (AVPixelFormat* b = without)
        fixed (AVPixelFormat* c = onlyCard)
        {
            Assert.Equal(AVPixelFormat.AV_PIX_FMT_D3D11, VideoDecoder.ChooseFormat(null, a));
            Assert.Equal(AVPixelFormat.AV_PIX_FMT_YUVJ420P, VideoDecoder.ChooseFormat(null, b));
            Assert.Equal(AVPixelFormat.AV_PIX_FMT_NONE, VideoDecoder.ChooseFormat(null, c));
            Assert.Equal(AVPixelFormat.AV_PIX_FMT_D3D11, native(null, a)); // the way FFmpeg calls it
        }
    }
}

using FFmpeg.AutoGen;

namespace MirrorWall.Tests;

public sealed unsafe class Mp4WriterTests
{
    private const int Side = 320;

    [Fact]
    public void FinishedRecordingHasEveryPictureAndKeyframesTwoSecondsApart()
    {
        const int frameCount = 166;
        const int fps = 30;
        string path = NewPath();
        var picture = new Picture(Side, Side, null);
        try
        {
            using (var writer = OpenWriter(path, Side))
            {
                Assert.False(string.IsNullOrWhiteSpace(writer.EncoderDescription));
                for (int i = 0; i < frameCount; i++)
                {
                    // A changing picture without the cuts that can trigger extra keyframes.
                    picture.Pixels.AsSpan(0, picture.Length).Fill((byte)(40 + i / 2));
                    writer.Write(picture, i / (double)fps);
                }
                writer.Finish();
                writer.Finish();
                AssertPackets(path, frameCount);
            }
            AssertPackets(path, frameCount);
        }
        finally
        {
            picture.Release();
            File.Delete(path);
        }
    }

    [Fact]
    public void SkippingTheFirstEncoderUsesAnotherWhenOneWorks()
    {
        string firstPath = NewPath();
        string nextPath = NewPath();
        var picture = new Picture(Side, Side, null);
        try
        {
            picture.Pixels.AsSpan(0, picture.Length).Clear();
            Mp4Writer.EncoderCandidate first;
            using (var writer = OpenWriter(firstPath, Side))
            {
                first = writer.Candidate;
                writer.Write(picture, 0);
                writer.Finish();
            }

            var skipped = new HashSet<Mp4Writer.EncoderCandidate> { first };
            using var next = OpenWriter(nextPath, Side, skipped);
            // If none of the alternatives could encode, the writer clears the list and tries all again.
            if (skipped.Count != 0) Assert.NotEqual(first, next.Candidate);
            next.Write(picture, 0);
            next.Finish();
            AssertPackets(nextPath, 1);
        }
        finally
        {
            picture.Release();
            File.Delete(firstPath);
            File.Delete(nextPath);
        }
    }

    [Fact]
    public void FailedEncoderSelectionDoesNotCreateTheFile()
    {
        string path = NewPath();
        try
        {
            Assert.Throws<InvalidOperationException>(() => OpenWriter(path, side: 0));
            Assert.False(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static Mp4Writer OpenWriter(string path, int side, HashSet<Mp4Writer.EncoderCandidate>? failedEncoders = null)
    {
        FFmpegFolder.Load();
        return new Mp4Writer(path, side, failedEncoders);
    }

    private static string NewPath() => Path.Combine(Path.GetTempPath(), $"mirror-wall-{Guid.NewGuid():N}.mp4");

    private static void AssertPackets(string path, int frameCount)
    {
        AVFormatContext* input = null;
        AVPacket* packet = null;
        try
        {
            Assert.Equal(0, ffmpeg.avformat_open_input(&input, path, null, null));
            Assert.Equal(0, ffmpeg.avformat_find_stream_info(input, null));
            Assert.Equal(1u, input->nb_streams);
            var stream = input->streams[0];
            Assert.Equal(AVCodecID.AV_CODEC_ID_H264, stream->codecpar->codec_id);
            double timebase = ffmpeg.av_q2d(stream->time_base);
            packet = ffmpeg.av_packet_alloc();
            Assert.True(packet != null);
            var keyframes = new List<double>();
            double lastPicture = 0;
            int count = 0;
            int status;
            while ((status = ffmpeg.av_read_frame(input, packet)) >= 0)
            {
                Assert.Equal(stream->index, packet->stream_index);
                Assert.True(packet->size > 0);
                if (count == 0) Assert.NotEqual(0, packet->flags & ffmpeg.AV_PKT_FLAG_KEY);
                lastPicture = packet->pts * timebase;
                if ((packet->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0) keyframes.Add(lastPicture);
                count++;
                ffmpeg.av_packet_unref(packet);
            }
            Assert.Equal(ffmpeg.AVERROR_EOF, status);
            Assert.Equal(frameCount, count);
            Assert.NotEmpty(keyframes);
            if (frameCount > 1) Assert.True(keyframes.Count < frameCount);
            for (int i = 1; i < keyframes.Count; i++)
                Assert.InRange(keyframes[i] - keyframes[i - 1], 0, 2.1);
            Assert.InRange(lastPicture - keyframes[^1], 0, 2.1);
        }
        finally
        {
            ffmpeg.av_packet_free(&packet);
            ffmpeg.avformat_close_input(&input);
        }
    }
}

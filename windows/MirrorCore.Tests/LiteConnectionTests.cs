using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class LiteConnectionTests
{
    private const string Request = "connection request from Pat (iPhone) with deviceID = abc";

    [Fact]
    public void ConnectingUntilTheFirstPictureThenPauseResumeAndRestart()
    {
        var connection = new LiteConnection();
        connection.Start(0, false);
        Assert.False(connection.Apply(UxPlayEvent.Parse("Open connections: 0"), 0));
        Assert.Equal(LiteState.Waiting, connection.State);
        Assert.False(connection.Apply(UxPlayEvent.Parse(Request), 1));
        Assert.Equal("Pat", connection.Phone);
        Assert.Equal(LiteState.Connecting, connection.State);
        Assert.False(connection.Mirroring);
        connection.Apply(UxPlayEvent.Parse("starting mirroring"), 2);
        Assert.True(connection.Mirroring);
        Assert.Equal(LiteState.Connecting, connection.State);
        Assert.False(connection.HasPicture);
        connection.Picture(3);
        Assert.Equal(LiteState.Live, connection.State);
        connection.Apply(UxPlayEvent.Parse("video stream is stopping"), 4);
        connection.Picture(5);
        Assert.Equal(LiteState.Paused, connection.State);
        Assert.True(connection.HasPicture);
        Assert.True(connection.Mirroring);
        connection.Apply(UxPlayEvent.Parse("video renderer resumed"), 6);
        Assert.Equal(LiteState.Live, connection.State);
        Assert.True(connection.Apply(UxPlayEvent.Parse("Open connections: 0"), 7));
        connection.Start(8, true);
        Assert.Equal(LiteState.Disconnected, connection.State);
        Assert.Null(connection.Phone);
        Assert.False(connection.HasPicture);
        Assert.False(connection.Mirroring);
        connection.Apply(UxPlayEvent.Parse(Request), 9);
        Assert.True(connection.Apply(UxPlayEvent.Parse("lost connection with client"), 10));
    }

    [Fact]
    public void IgnoreLateLockFramesButResumeOnContinuedPictures()
    {
        var connection = new LiteConnection();
        connection.Picture(1);
        connection.Apply(new UxPlayEvent.StreamPaused(), 2);
        connection.Picture(5);
        Assert.Equal(LiteState.Paused, connection.State);
        connection.Picture(6);
        Assert.Equal(LiteState.Live, connection.State);
        connection.Fail();
        Assert.Equal(LiteState.Failed, connection.State);
        Assert.False(connection.HasPicture);
    }

    [Fact]
    public void HeartbeatsKeepStillPictureAliveThenSilenceDropsIt()
    {
        var connection = new LiteConnection();
        connection.Picture(1);
        connection.Apply(new UxPlayEvent.StreamPaused(), 2);
        for (int now = 4; now < 80; now += 4)
        {
            connection.Apply(UxPlayEvent.Parse("POST /feedback"), now);
            Assert.False(connection.Silent(now));
            Assert.Equal(LiteState.Paused, connection.State);
        }
        Assert.False(connection.Silent(78));
        Assert.Equal(LiteState.Live, connection.State);
        Assert.False(connection.Silent(86));
        Assert.True(connection.Silent(87));
    }

    [Fact]
    public void EarlyCrashAndHintsUseTheCurrentReceiverStart()
    {
        var connection = new LiteConnection();
        connection.Start(10, true);
        Assert.False(connection.CanRestart(15));
        Assert.True(connection.CanRestart(16));
        Assert.False(connection.ShowHint(17, false));
        Assert.True(connection.ShowHint(18, false));
        Assert.False(connection.ShowHint(40, true));
        Assert.False(connection.ShowHint(39, null));
        Assert.True(connection.ShowHint(40, null));
        connection.Apply(new UxPlayEvent.OpenConnections(1), 41);
        Assert.False(connection.ShowHint(42, null));
        connection.Apply(UxPlayEvent.Parse(Request), 43);
        Assert.False(connection.ShowHint(44, false));
        connection.Picture(45);
        Assert.False(connection.ShowHint(100, null));
    }

    [Fact]
    public void CastWaitsForPongAndStaysPausedUntilExplicitResume()
    {
        var connection = new LiteConnection();
        connection.CastConnected("Pixel", 0);
        Assert.Equal("Pixel", connection.Phone);
        Assert.Equal(LiteState.Connecting, connection.State);
        Assert.False(connection.ShowHint(40, false));
        connection.CastPaused(true, 1);
        Assert.Equal(LiteState.Paused, connection.State);
        connection.CastPaused(false, 2);
        Assert.Equal(LiteState.Connecting, connection.State);
        connection.Picture(3);
        connection.CastHeartbeat(4);
        Assert.False(connection.Silent(20));
        connection.CastHeartbeat(21, pong: true);
        connection.CastPaused(true, 22);
        connection.Picture(26);
        for (int now = 28; now <= 108; now += 2)
        {
            connection.CastHeartbeat(now);
            Assert.False(connection.Silent(now));
            Assert.Equal(LiteState.Paused, connection.State);
        }
        connection.CastPaused(false, 109);
        Assert.Equal(LiteState.Live, connection.State);
        Assert.False(connection.Silent(118.99));
        Assert.True(connection.Silent(119));
        connection.Start(120, true);
        Assert.True(connection.Waiting);
        Assert.True(connection.ShowHint(128, false));
        Assert.Null(connection.Phone);
    }
}

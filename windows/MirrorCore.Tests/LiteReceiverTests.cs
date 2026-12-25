using System.Runtime.InteropServices;
using System.Text;
using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class LiteReceiverTests
{
    [Fact]
    public void ShortensOnlyAtUtf8Boundaries()
    {
        Assert.Equal("Mirror Wall - Computer", LiteReceiver.ReceiverName(""));
        Assert.Equal("Mirror Wall - Computer", LiteReceiver.ReceiverName(null));
        Assert.Equal("Mirror Wall - Demo", LiteReceiver.ReceiverName("Demo"));
        string stem = new('x', 32);
        string full = LiteReceiver.ReceiverName(stem + "📱!");
        Assert.Equal("Mirror Wall - " + stem + "📱", full);
        Assert.Equal(50, Encoding.UTF8.GetByteCount(full));
        Assert.Equal("Mirror Wall - " + stem + "x", LiteReceiver.ReceiverName(stem + "x📱"));
    }

    [Fact]
    public void PinIsAlwaysFourDigitsAndDeviceIsLocalUnicast()
    {
        Assert.Equal("0000", LiteReceiver.FormatPin(0));
        Assert.Equal("0007", LiteReceiver.FormatPin(7));
        Assert.Equal("9999", LiteReceiver.FormatPin(9999));
        var receiver = new LiteReceiver("PC");
        Assert.Matches("^[0-9]{4}$", receiver.Pin);
        Assert.Matches("^[0-9A-F][26AE](:[0-9A-F]{2}){5}$", receiver.DeviceId);
    }

    [Fact]
    public void OnlyTheFifthFailureRotatesThePasswordAndMirroringIsNeverInterrupted()
    {
        var receiver = new LiteReceiver("PC");
        string id = receiver.DeviceId;
        for (int round = 0; round < 2; round++)
        {
            string pin = receiver.Pin;
            for (int i = 0; i < 4; i++) Assert.False(receiver.AuthenticationFailed(false));
            for (int i = 0; i < 6; i++) Assert.False(receiver.AuthenticationFailed(true));
            Assert.Equal(pin, receiver.Pin);
            Assert.True(receiver.AuthenticationFailed(false));
            Assert.NotEqual(pin, receiver.Pin);
            Assert.Equal(id, receiver.DeviceId);
            Assert.Equal(receiver.Pin, receiver.Arguments(8310, 51234)[^3]);
        }
    }

    [Fact]
    public void PasswordIsEnforcedAndRtpIsLocal()
    {
        var receiver = new LiteReceiver("Demo");
        string[] args = receiver.Arguments(8320, 51111);
        Assert.DoesNotContain("-pin", args);
        Assert.Contains("-pw", args);
        Assert.Equal(new[]
        {
            "-n", "Mirror Wall - Demo", "-nh", "-p", "8320", "-m", receiver.DeviceId,
            "-vsync", "no", "-as", "0", "-d", "1", "-fps", "30", "-nc", "no", "-pw", receiver.Pin,
            "-vrtp", "config-interval=1 ! udpsink sync=false host=127.0.0.1 port=51111"
        }, args);
    }

    [Fact]
    public void WindowsCommandLineKeepsNamesAndPipelineTogether()
    {
        var receiver = new LiteReceiver("Büro 📱");
        string[] args = receiver.Arguments(8310, 51111);
        string command = LiteReceiver.CommandLine(args);
        Assert.StartsWith("\"-n\" \"Mirror Wall - Büro 📱\" \"-nh\"", command);
        Assert.EndsWith("\"-vrtp\" \"config-interval=1 ! udpsink sync=false host=127.0.0.1 port=51111\"", command);
        Assert.Equal("\"\" \"a\\\"b\" \"c\\\\\"", LiteReceiver.CommandLine(["", "a\"b", "c\\"]));

        if (!OperatingSystem.IsWindows()) return;
        // Use the exact parser in uxplay-windows.patch, including its argv[0] rule.
        string[] examples = ["-n", "Mirror Wall - 漢字 📱", "-vrtp", args.Last(), "", "a\\\"b", "c \\\\"];
        IntPtr argv = CommandLineToArgvW("uxplay.exe " + LiteReceiver.CommandLine(examples), out int count);
        Assert.NotEqual(IntPtr.Zero, argv);
        try
        {
            Assert.Equal(examples.Length + 1, count);
            for (int i = 1; i < count; i++)
                Assert.Equal(examples[i - 1], Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)));
        }
        finally { LocalFree(argv); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CommandLineToArgvW(string command, out int count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [Fact]
    public void FirstWholeGroupOfThreeFreePorts()
    {
        Assert.Equal(8310, LiteReceiver.BasePort(_ => true));
        Assert.Equal(8340, LiteReceiver.BasePort(port => port != 8310 && port != 8321 && port != 8332));
        Assert.Equal(8390, LiteReceiver.BasePort(port => port >= 8390));
        Assert.Throws<InvalidOperationException>(() => LiteReceiver.BasePort(_ => false));
    }
}

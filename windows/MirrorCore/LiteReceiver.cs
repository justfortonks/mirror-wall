using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MirrorWall.Core;

/// <summary>One identity per app launch, shared by all replacement receivers.</summary>
public sealed class LiteReceiver(string? computer)
{
    public string Name { get; } = ReceiverName(computer);
    public string DeviceId { get; } = NewDeviceId();
    public string Pin { get; private set; } = NewPin();
    private int failures;

    public static string ReceiverName(string? computer)
    {
        const string prefix = "Mirror Wall - ";
        var name = new StringBuilder(prefix);
        int bytes = Encoding.UTF8.GetByteCount(prefix);
        foreach (var rune in (string.IsNullOrWhiteSpace(computer) ? "Computer" : computer.Trim()).EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > 50) break;
            name.Append(rune.ToString());
        }
        return name.ToString();
    }

    private static string NewDeviceId()
    {
        byte[] mac = RandomNumberGenerator.GetBytes(6);
        mac[0] = (byte)((mac[0] & 0xfc) | 2);
        return BitConverter.ToString(mac).Replace('-', ':');
    }

    internal static string FormatPin(int value) => value.ToString("D4", CultureInfo.InvariantCulture);
    private static string NewPin() => FormatPin(RandomNumberGenerator.GetInt32(10_000));

    /// <summary>True means restart with the new password. A second client must never interrupt a stream.</summary>
    public bool AuthenticationFailed(bool mirroring)
    {
        if (mirroring || ++failures < 5) return false;
        failures = 0;
        string old = Pin;
        do Pin = NewPin(); while (Pin == old);
        return true;
    }

    public string[] Arguments(int port, int rtp) =>
    [
        "-n", Name, "-nh", "-p", port.ToString(CultureInfo.InvariantCulture), "-m", DeviceId,
        "-vsync", "no", "-as", "0", "-d", "1", "-fps", "30", "-nc", "no", "-pw", Pin,
        "-vrtp", FormattableString.Invariant($"config-interval=1 ! udpsink sync=false host=127.0.0.1 port={rtp}")
    ];

    public static int BasePort(Func<int, bool> available)
    {
        for (int port = 8310; port <= 8390; port += 10)
            if (available(port) && available(port + 1) && available(port + 2)) return port;
        throw new InvalidOperationException("No free AirPlay ports.");
    }
}

namespace MirrorWall;

// Only --self-test writes diagnostics. Never copy receiver output or command lines.
internal static class TestLog
{
    public static string? Pin { private get; set; }

    public static void Write(string message)
    {
        string? path = Environment.GetEnvironmentVariable("MIRRORWALL_LITE_SELFTEST_LOG");
        if (string.IsNullOrEmpty(path)) return;
        if (Pin is string pin) message = message.Replace(pin, "[redacted]");
        try { File.AppendAllText(path, message + Environment.NewLine); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

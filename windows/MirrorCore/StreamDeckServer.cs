using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace MirrorWall.Core;

/// <summary>The local Stream Deck listener. Its callbacks run off the UI thread.</summary>
/// <remarks>The command callback returns null on success, or a protocol error code.</remarks>
public sealed class StreamDeckServer(
    string discoveryPath, Func<StreamDeckCommand, Task<string?>> runCommand, Action<Exception?> status,
    TimeSpan? helloDeadline = null)
{
    private const int MaxClients = 8;
    private const int PendingCommandLimit = 16;
    private const int Retries = 3;
    private readonly object gate = new();
    private byte[] state = StreamDeckProtocol.State(new([], null, false, []));
    private Session? active;

    private sealed class Session
    {
        public TcpListener? Listener;
        public string? Token;
        public readonly HashSet<Connection> Clients = [];
    }

    public void Start()
    {
        lock (gate)
        {
            if (active != null) return;
            var session = new Session();
            active = session;
            _ = Task.Run(() => Listen(session));
        }
    }

    public void Stop()
    {
        // A command may still be waiting for the UI thread.
        Exception? error;
        lock (gate)
        {
            if (active is not { } session) return;
            active = null;
            error = Close(session);
        }
        if (error != null) Report(error);
    }

    public void Update(StreamDeckState next)
    {
        byte[] bytes = StreamDeckProtocol.State(next);
        lock (gate)
        {
            if (state.AsSpan().SequenceEqual(bytes)) return;
            state = bytes;
            if (active == null) return;
            foreach (var client in active.Clients)
            {
                if (client.Authenticated) client.Offer(state);
            }
        }
    }

    private async Task Listen(Session session)
    {
        int retriesLeft = Retries;
        while (true)
        {
            try
            {
                TcpListener listener;
                byte[] token;
                lock (gate)
                {
                    if (active != session) return;
                    listener = new TcpListener(IPAddress.Loopback, 0);
                    session.Listener = listener;
                    if (OperatingSystem.IsWindows()) listener.ExclusiveAddressUse = true;
                    listener.Start();
                    string secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                    token = Encoding.ASCII.GetBytes(secret);
                    WriteDiscovery(((IPEndPoint)listener.LocalEndpoint).Port, secret);
                    session.Token = secret;
                    retriesLeft = Retries;
                }
                Report(null);

                while (true)
                {
                    var socket = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    Connection? client = null;
                    lock (gate)
                    {
                        if (active == session && session.Clients.Count < MaxClients)
                        {
                            client = new Connection(socket);
                            session.Clients.Add(client);
                        }
                    }
                    if (client == null) socket.Dispose();
                    else _ = Task.Run(() => Serve(session, client, token));
                }
            }
            catch (Exception error)
            {
                bool retry = retriesLeft-- > 0;
                lock (gate)
                {
                    if (active != session) return;
                    var closeError = Close(session);
                    if (closeError != null) error = new AggregateException(error, closeError);
                    if (!retry) active = null;
                }
                Report(error);
                if (!retry) return;
                await Task.Delay(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false);
            }
        }
    }

    private void WriteDiscovery(int port, string token)
    {
        string path = Path.GetFullPath(discoveryPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(temp, options))
            {
                file.Write(StreamDeckProtocol.Discovery(port, token));
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception error) { Debug.WriteLine(error); }
        }
    }

    // Keep publication and removal together so an old listener can't take down a new one.
    private Exception? Close(Session session)
    {
        try
        {
            session.Listener?.Stop();
            foreach (var client in session.Clients) client.Close();
            session.Clients.Clear();
            if (session.Token is { } token)
            {
                using var file = JsonDocument.Parse(File.ReadAllBytes(discoveryPath));
                if (file.RootElement.ValueKind == JsonValueKind.Object &&
                    StreamDeckProtocol.String(file.RootElement, "token") == token) File.Delete(discoveryPath);
            }
            return null;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or JsonException or InvalidDataException)
        {
            return null;
        }
        catch (Exception error) { return error; }
        finally
        {
            session.Listener = null;
            session.Token = null;
        }
    }

    private void Report(Exception? error)
    {
        try { status(error); }
        catch (Exception callbackError) { Debug.WriteLine(callbackError); }
    }

    private async Task Serve(Session session, Connection client, byte[] token)
    {
        try
        {
            var reader = new LineReader(client.Stream);
            using (var deadline = new CancellationTokenSource(helloDeadline ?? TimeSpan.FromSeconds(5)))
            using (var hello = await reader.Read(deadline.Token).ConfigureAwait(false))
            {
                if (hello == null) return;
                if (StreamDeckProtocol.CheckHello(hello.RootElement, token) is { } error)
                {
                    await client.Refuse(error).ConfigureAwait(false);
                    return;
                }
            }

            lock (gate)
            {
                if (active != session || !session.Clients.Contains(client)) return;
                client.Authenticated = true;
                client.Offer(state);
            }
            await client.Send().ConfigureAwait(false);
            _ = client.SendUpdates();

            while (true)
            {
                await client.CommandSlots.WaitAsync(client.ClosedToken).ConfigureAwait(false);
                using var message = await reader.Read().ConfigureAwait(false);
                if (message == null)
                {
                    // Wait for every reply, using the slot already taken for this read.
                    for (int i = 1; i < PendingCommandLimit; i++)
                        await client.CommandSlots.WaitAsync(client.ClosedToken).ConfigureAwait(false);
                    return;
                }
                var body = message.RootElement;
                string type = StreamDeckProtocol.String(body, "type") ?? throw new InvalidDataException();
                if (type is not ("switch" or "standby" or "record" or "screenshot"))
                {
                    client.CommandSlots.Release();
                    continue;
                }
                if (!StreamDeckProtocol.TryCommand(body, type, out var request, out var command))
                    throw new InvalidDataException();
                lock (gate)
                {
                    if (!session.Clients.Contains(client) || client.Closed) return;
                }
                // Only screenshots sent to the app can finish after later requests.
                if (command is StreamDeckCommand.Screenshot) _ = Reply(client, request, command);
                else await Reply(client, request, command).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or DecoderFallbackException)
        {
            try { await client.Refuse("bad-message").ConfigureAwait(false); }
            catch (Exception) { }
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        catch (Exception error) { Debug.WriteLine(error); }
        finally
        {
            client.Close();
            lock (gate) session.Clients.Remove(client);
        }
    }

    private async Task Reply(Connection client, int request, StreamDeckCommand? command)
    {
        try
        {
            string? error;
            try
            {
                error = command == null ? "unknown-slot"
                    : await runCommand(command).WaitAsync(client.ClosedToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (client.Closed) { return; }
            catch (Exception callbackError)
            {
                Debug.WriteLine(callbackError);
                error = "failed";
            }
            if (client.Closed) return;
            try { await client.Send(StreamDeckProtocol.Result(request, error)).ConfigureAwait(false); }
            catch (Exception) { client.Close(); }
        }
        finally { client.CommandSlots.Release(); }
    }

    private sealed class Connection(TcpClient socket)
    {
        private static readonly TimeSpan WriteDeadline = TimeSpan.FromSeconds(2);
        private readonly SemaphoreSlim writing = new(1);
        private readonly CancellationTokenSource closing = new();
        private readonly Channel<byte[]> updates = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
        });
        private byte[]? lastState;
        private bool refused;
        private int closed;

        public bool Authenticated { get; set; }
        public bool Closed => Volatile.Read(ref closed) != 0;
        public CancellationToken ClosedToken => closing.Token;
        public SemaphoreSlim CommandSlots { get; } = new(PendingCommandLimit, PendingCommandLimit);
        public NetworkStream Stream => socket.GetStream();

        public void Offer(byte[] state) => updates.Writer.TryWrite(state);

        public void Close()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            closing.Cancel();
            updates.Writer.TryComplete();
            socket.Dispose();
        }

        public async Task SendUpdates()
        {
            try
            {
                while (await updates.Reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    if (!await Send().ConfigureAwait(false)) return;
                }
            }
            catch (Exception) { Close(); }
        }

        public async Task<bool> Send(byte[]? reply = null, bool refusal = false)
        {
            await writing.WaitAsync().ConfigureAwait(false);
            try
            {
                if (refused || Closed) return false;
                using var deadline = new CancellationTokenSource(WriteDeadline);
                if (!refusal && updates.Reader.TryRead(out var next) &&
                    (lastState == null || !lastState.AsSpan().SequenceEqual(next)))
                {
                    await Stream.WriteAsync(next, deadline.Token).ConfigureAwait(false);
                    lastState = next;
                }
                if (reply != null) await Stream.WriteAsync(reply, deadline.Token).ConfigureAwait(false);
                if (refusal)
                {
                    refused = true;
                    socket.Client.Shutdown(SocketShutdown.Send);
                }
                return true;
            }
            finally { writing.Release(); }
        }

        public async Task Refuse(string error)
        {
            var stream = Stream;
            if (!await Send(StreamDeckProtocol.Error(error), refusal: true).ConfigureAwait(false)) return;
            // Let the peer read the error even if it already sent more data.
            using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            byte[] discard = new byte[1024];
            while (await stream.ReadAsync(discard, deadline.Token).ConfigureAwait(false) != 0) { }
        }
    }

    private sealed class LineReader(NetworkStream stream)
    {
        private readonly byte[] input = new byte[4096];
        private readonly byte[] line = new byte[StreamDeckProtocol.MaxLineBytes];
        private int start;
        private int end;

        public async Task<JsonDocument?> Read(CancellationToken cancellation = default)
        {
            int length = 0;
            while (true)
            {
                if (start == end)
                {
                    start = 0;
                    end = await stream.ReadAsync(input, cancellation).ConfigureAwait(false);
                    if (end == 0)
                    {
                        if (length != 0) throw new InvalidDataException();
                        return null;
                    }
                }
                int newline = Array.IndexOf(input, (byte)'\n', start, end - start);
                int count = (newline < 0 ? end : newline) - start;
                if (count > line.Length - length) throw new InvalidDataException();
                input.AsSpan(start, count).CopyTo(line.AsSpan(length));
                length += count;
                start += count;
                if (newline < 0) continue;

                start++;
                var message = StreamDeckProtocol.Parse(line.AsMemory(0, length));
                if (message.RootElement.ValueKind == JsonValueKind.Object) return message;
                message.Dispose();
                throw new InvalidDataException();
            }
        }
    }
}

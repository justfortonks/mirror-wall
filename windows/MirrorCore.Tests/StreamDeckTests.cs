using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class StreamDeckTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task HelloReportsTheWholeStateAndDiscoveryIsPrivate()
    {
        using var service = new Service();
        var scene = new StreamDeckScene(Guid.NewGuid(), "Démonstration");
        service.Server.Update(new([scene], null, false, []));
        var discovery = await service.Start();
        Assert.Equal(1, discovery.GetProperty("protocol").GetInt32());
        Assert.InRange(Port(discovery), 1, 65535);
        Assert.Matches("^[0-9a-f]{64}$", Token(discovery));
        Assert.Single(Directory.GetFiles(service.Folder));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(service.Path));

        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        var state = await client.Read();
        Assert.Equal("state", state.GetProperty("type").GetString());
        Assert.Equal(1, state.GetProperty("protocol").GetInt32());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("current").ValueKind);
        Assert.False(state.GetProperty("stageOpen").GetBoolean());
        Assert.False(state.GetProperty("standby").GetBoolean());
        var entry = Assert.Single(state.GetProperty("scenes").EnumerateArray());
        Assert.Equal(scene.Id.ToString("D"), entry.GetProperty("id").GetString());
        Assert.Equal(scene.Name, entry.GetProperty("name").GetString());
        Assert.Empty(state.GetProperty("slots").EnumerateArray());
    }

    [Fact]
    public async Task StandbyRepliesAndPushesChangedState()
    {
        var model = new StageModel(new StageArrangement(), null, null, null);
        using var service = new Service(command =>
        {
            model.SetStandby(Assert.IsType<StreamDeckCommand.Standby>(command).On);
            return Task.FromResult<string?>(null);
        });
        model.StateChanged += () => service.Server.Update(new([], null, true, [], model.IsOnStandby));
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        Assert.False((await client.Read()).GetProperty("standby").GetBoolean());

        await client.Send("{\"type\":\"standby\",\"request\":10,\"on\":true}\n");
        var state = await client.Read();
        Assert.Equal("state", state.GetProperty("type").GetString());
        Assert.True(state.GetProperty("standby").GetBoolean());
        AssertResult(await client.Read(), "10", true);

        await client.Send("{\"type\":\"standby\",\"request\":11,\"on\":true}\n");
        AssertResult(await client.Read(), "11", true);
        await client.Send("{\"type\":\"standby\",\"request\":12,\"on\":false}\n");
        Assert.False((await client.Read()).GetProperty("standby").GetBoolean());
        AssertResult(await client.Read(), "12", true);
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"on\":1")]
    [InlineData(",\"on\":\"true\"")]
    [InlineData(",\"on\":null")]
    public async Task StandbyRequiresABoolean(string field)
    {
        using var service = new Service();
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        await client.Read();
        await client.Send("{\"type\":\"standby\",\"request\":10" + field + "}\n");
        await AssertRefusal(client, "bad-message");
    }

    [Theory]
    [InlineData("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n")]
    [InlineData("GET / HTTP/1.1\r\nHost: localhost\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n\r\n")]
    [InlineData("[]\n")]
    [InlineData("{\"type\":\"switch\"}\n")]
    public async Task AFirstLineThatIsNotHelloIsRefused(string line)
    {
        using var service = new Service();
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(line);
        await AssertRefusal(client, "bad-message");
    }

    [Theory]
    [InlineData(1, "unauthorized")]
    [InlineData(2, "unsupported-protocol")]
    public async Task ProtocolIsCheckedBeforeTheToken(int protocol, string error)
    {
        using var service = new Service();
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery, protocol, new string('0', 64)));
        var refusal = await AssertRefusal(client, error);
        if (protocol != 1) Assert.Equal(1, refusal.GetProperty("protocol").GetInt32());
        else Assert.False(refusal.TryGetProperty("protocol", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OversizeLinesAreRefusedEvenWithoutANewline(bool newline)
    {
        using var service = new Service();
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        await client.Read();
        await client.Send(new string('x', 4097) + (newline ? "\n" : ""));
        await AssertRefusal(client, "bad-message");
    }

    [Fact]
    public async Task SplitAndJoinedLinesKeepSwitchesInOrder()
    {
        var id = Guid.NewGuid();
        var called = new List<Guid>();
        using var service = new Service(command =>
        {
            var scene = Assert.IsType<StreamDeckCommand.Switch>(command).Scene;
            called.Add(scene);
            return Task.FromResult(scene == id ? null : "unknown-scene");
        });
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        string hello = Hello(discovery).TrimEnd('\n').PadRight(4096);
        await client.Send(hello[..17]);
        using (var pause = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ReadLine(pause.Token));

        var unknown = Guid.NewGuid();
        await client.Send(hello[17..] + "\n{\"type\":\"ignored\"}\n"
            + Switch("0", id.ToString("D").ToUpperInvariant()) + Switch("2147483647", unknown.ToString("D")));

        Assert.Equal("state", (await client.Read()).GetProperty("type").GetString());
        AssertResult(await client.Read(), "0", true);
        AssertResult(await client.Read(), "2147483647", false);
        Assert.Equal(new[] { id, unknown }, called);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("2147483648")]
    [InlineData("1.5")]
    [InlineData("1.0")]
    [InlineData("1e0")]
    [InlineData("\"1\"")]
    [InlineData("true")]
    public async Task InvalidRequestIntegersAreRefused(string request)
    {
        using var service = new Service();
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        Assert.Equal("state", (await client.Read()).GetProperty("type").GetString());
        await client.Send(Switch(request, Guid.NewGuid().ToString("D")));
        await AssertRefusal(client, "bad-message");
    }

    [Fact]
    public async Task SwitchUsesTheCurrentModelAndRestoresALockedScene()
    {
        var model = new StageModel(new StageArrangement(), null, null, null);
        var item = model.AddItem(StageSourceKind.Window, "1", "Window");
        var first = model.CreateScene("First");
        model.SetLocked(true);
        var second = model.CreateScene("Second");
        bool open = false;
        Action? openChanged = null;

        using var service = new Service(command =>
        {
            var id = Assert.IsType<StreamDeckCommand.Switch>(command).Scene;
            if (model.Scenes.FirstOrDefault(scene => scene.Id == id) is not { } scene)
                return Task.FromResult<string?>("unknown-scene");
            model.Apply(scene);
            open = true;
            openChanged?.Invoke();
            return Task.FromResult<string?>(null);
        });
        void Publish() => service.Server.Update(new(model.Scenes.Select(scene => new StreamDeckScene(scene.Id, scene.Name)).ToArray(),
            model.CurrentSceneId, open, []));

        model.StateChanged += Publish;
        openChanged = Publish;
        Publish();
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        var state = await client.Read();
        Assert.Equal(second.Id, state.GetProperty("current").GetGuid());
        Assert.False(state.GetProperty("stageOpen").GetBoolean());

        await client.Send(Switch("1", first.Id.ToString("D")));
        do
        {
            state = await client.Read();
            Assert.Equal("state", state.GetProperty("type").GetString());
            Assert.Equal(first.Id, state.GetProperty("current").GetGuid());
        } while (!state.GetProperty("stageOpen").GetBoolean());
        AssertResult(await client.Read(), "1", true);

        model.SetHidden(item.Id, true);
        Assert.True(model.DiffersFromLockedScene);
        await client.Send(Switch("2", first.Id.ToString("D")));
        AssertResult(await client.Read(), "2", true);
        Assert.False(model.DiffersFromLockedScene);
        Assert.False(Assert.Single(model.Arrangement.Items).IsHidden);
    }

    [Fact]
    public async Task ChangesArePushedInSceneOrderAndUnchangedStateIsSkipped()
    {
        using var service = new Service();
        var a = new StreamDeckScene(Guid.NewGuid(), "A");
        var b = new StreamDeckScene(Guid.NewGuid(), "B");
        service.Server.Update(new([b, a], a.Id, true, []));
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        var initial = await client.Read();
        Assert.Equal(new[] { b.Id, a.Id }, SceneIds(initial));

        b = b with { Name = "Renamed" };
        service.Server.Update(new([a, b], a.Id, false, []));
        var changed = await client.Read();
        Assert.Equal(new[] { a.Id, b.Id }, SceneIds(changed));
        Assert.Equal("Renamed", changed.GetProperty("scenes")[1].GetProperty("name").GetString());
        Assert.False(changed.GetProperty("stageOpen").GetBoolean());

        service.Server.Update(new([a, b], a.Id, false, []));
        // A later reply is a barrier for any state that was queued.
        await client.Send(Switch("1", a.Id.ToString("D")));
        AssertResult(await client.Read(), "1", false);
    }

    [Fact]
    public async Task SlotStateIsCompleteAndPushedInWallOrder()
    {
        using var service = new Service();
        var a = new StreamDeckSlot(1, "First", false, false, true);
        var b = new StreamDeckSlot(2, "Second", true, true, false);
        service.Server.Update(new([], null, false, [b, a]));
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        Assert.Equal(new[] { b, a }, Slots(await client.Read()));

        a = a with { Name = "Renamed", Showing = true, Recording = true, Problem = false };
        service.Server.Update(new([], null, false, [a, b]));
        Assert.Equal(new[] { a, b }, Slots(await client.Read()));
        service.Server.Update(new([], null, false, [a]));
        Assert.Equal(a, Assert.Single(Slots(await client.Read())));
    }

    [Theory]
    [InlineData("""{"type":"record","request":8,"slot":null,"on":true}""", "record", null, true, null)]
    [InlineData("""{"type":"record","request":8,"slot":null,"on":false}""", "record", null, false, null)]
    [InlineData("""{"type":"record","request":8,"slot":1,"on":true,"extra":42}""", "record", 1, true, null)]
    [InlineData("""{"type":"record","request":8,"slot":1,"on":false}""", "record", 1, false, null)]
    [InlineData("""{"type":"record","request":8,"slot":2,"on":true}""", "record", 2, true, "unknown-slot")]
    [InlineData("""{"type":"screenshot","request":8,"slot":null}""", "screenshot", null, false, null)]
    [InlineData("""{"type":"screenshot","request":8,"slot":1}""", "screenshot", 1, false, null)]
    [InlineData("""{"type":"screenshot","request":8,"slot":-1}""", "screenshot", -1, false, "unknown-slot")]
    [InlineData("""{"type":"screenshot","request":8,"slot":2}""", "screenshot", 2, false, "no-picture")]
    [InlineData("""{"type":"screenshot","request":8,"slot":3}""", "screenshot", 3, false, "failed")]
    public async Task CaptureCommandsReturnTheirOutcome(string message, string type, int? slot, bool on, string? error)
    {
        var calls = new List<StreamDeckCommand>();
        using var service = new Service(command =>
        {
            calls.Add(command);
            return Task.FromResult(error);
        });
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        await client.Read();
        await client.Send(message + "\n");
        AssertResult(await client.Read(), "8", error == null, error);
        StreamDeckCommand expected = type == "record" ? new StreamDeckCommand.Record(slot, on) : new StreamDeckCommand.Screenshot(slot);
        Assert.Equal(expected, Assert.Single(calls));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1.5")]
    [InlineData("1.0")]
    [InlineData("1e0")]
    [InlineData("1E+20")]
    [InlineData("\"1\"")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("{}")]
    [InlineData("[]")]
    public async Task BothCaptureCommandsRequireAWholeNumberOrNullForSlot(string? slot)
    {
        string field = slot == null ? "" : ",\"slot\":" + slot;
        await AssertInvalidCommand($$"""{"type":"record","request":8,"on":true{{field}}}""");
        await AssertInvalidCommand($$"""{"type":"screenshot","request":8{{field}}}""");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("0")]
    [InlineData("\"true\"")]
    [InlineData("[]")]
    public async Task RecordRequiresABooleanEvenForAnOutOfRangeSlot(string? on)
    {
        string field = on == null ? "" : ",\"on\":" + on;
        await AssertInvalidCommand($$"""{"type":"record","request":8,"slot":2147483648{{field}}}""");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("-1")]
    [InlineData("2147483648")]
    [InlineData("1.5")]
    [InlineData("1.0")]
    [InlineData("1e0")]
    [InlineData("\"1\"")]
    [InlineData("true")]
    public async Task CaptureRequestsUseTheSameIntegerRulesAsSwitch(string? request)
    {
        string field = request == null ? "" : ",\"request\":" + request;
        await AssertInvalidCommand($$"""{"type":"record","slot":null,"on":false{{field}}}""");
        await AssertInvalidCommand($$"""{"type":"screenshot","slot":1{{field}}}""");
    }

    [Theory]
    [InlineData("2147483648")]
    [InlineData("-2147483649")]
    [InlineData("99999999999999999999999999999999999999")]
    public async Task WholeSlotNumbersOutsideInt32AreUnknownSlots(string slot)
    {
        int calls = 0;
        using var service = new Service(_ =>
        {
            calls++;
            return Task.FromResult<string?>(null);
        });
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        await client.Read();
        await client.Send($$"""{"type":"screenshot","request":8,"slot":{{slot}}}""" + "\n");
        AssertResult(await client.Read(), "8", false, "unknown-slot");
        await client.Send($$"""{"type":"record","request":9,"slot":{{slot}},"on":true}""" + "\n");
        AssertResult(await client.Read(), "9", false, "unknown-slot");
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommandResultsCanArriveOutOfOrder(bool finishSending)
    {
        var first = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var service = new Service(command => command == new StreamDeckCommand.Screenshot(1) ? first.Task : second.Task);
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        await client.Read();
        await client.Send("""
            {"type":"screenshot","request":8,"slot":1}
            {"type":"screenshot","request":9,"slot":2}
            """ + "\n");
        if (finishSending) client.FinishSending();
        try
        {
            second.SetResult("no-picture");
            AssertResult(await client.Read(), "9", false, "no-picture");
            first.SetResult(null);
            AssertResult(await client.Read(), "8", true);
            if (finishSending) Assert.Null(await client.ReadLine());
        }
        finally
        {
            first.TrySetCanceled();
            second.TrySetCanceled();
        }
    }

    [Fact]
    public async Task AnUnterminatedCommandAtEndOfInputIsRefused()
    {
        using var service = new Service();
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        await client.Read();
        await client.Send("""{"type":"screenshot","request":1,"slot":null}""");
        client.FinishSending();
        await AssertRefusal(client, "bad-message");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchAndRecordAreAnsweredBeforeLaterCommandsAndRefusals(bool recordFirst)
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var service = new Service(command =>
        {
            if ((command is StreamDeckCommand.Record) == recordFirst)
            {
                firstEntered.SetResult();
                return first.Task;
            }
            secondEntered.SetResult();
            return second.Task;
        });
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        await client.Read();

        string change = Switch(recordFirst ? "2" : "1", Guid.NewGuid().ToString("D"));
        string record = $$"""{"type":"record","request":{{(recordFirst ? 1 : 2)}},"slot":null,"on":true}""" + "\n";
        try
        {
            await client.Send((recordFirst ? record + change : change + record) + """
                {"type":"screenshot","request":3,"slot":2147483648}
                {"type":"record","request":4,"slot":2147483648,"on":false}
                {"type":"record","request":5}
                """ + "\n");
            await firstEntered.Task.WaitAsync(Timeout);
            Assert.NotSame(secondEntered.Task, await Task.WhenAny(secondEntered.Task, Task.Delay(150)));
            first.SetResult(null);
            AssertResult(await client.Read(), "1", true);
            await secondEntered.Task.WaitAsync(Timeout);
            using (var pause = new CancellationTokenSource(TimeSpan.FromMilliseconds(150)))
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ReadLine(pause.Token));

            second.SetResult(null);
            AssertResult(await client.Read(), "2", true);
            AssertResult(await client.Read(), "3", false, "unknown-slot");
            AssertResult(await client.Read(), "4", false, "unknown-slot");
            await AssertRefusal(client, "bad-message");
        }
        finally
        {
            first.TrySetResult(null);
            second.TrySetResult(null);
        }
    }

    [Fact]
    public async Task AConnectionWaitsForAReplyBeforeReadingItsSeventeenthPendingCommand()
    {
        var first = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rest = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var atLimit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using var service = new Service(command =>
        {
            if (command is not StreamDeckCommand.Screenshot) return Task.FromResult<string?>(null);
            int count = Interlocked.Increment(ref calls);
            if (count == 16) atLimit.SetResult();
            if (count == 17) next.SetResult();
            return count == 1 ? first.Task : rest.Task;
        });
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        await client.Read();
        try
        {
            await client.Send(string.Concat(Enumerable.Range(1, 17).Select(request =>
                $$"""{"type":"screenshot","request":{{request}},"slot":null}""" + "\n")));
            await atLimit.Task.WaitAsync(Timeout);

            using var other = await Peer.Connect(discovery);
            await other.Send(Hello(discovery));
            await other.Read();
            await other.Send("""{"type":"record","request":1,"slot":null,"on":true}""" + "\n");
            AssertResult(await other.Read(), "1", true);
            Assert.NotSame(next.Task, await Task.WhenAny(next.Task, Task.Delay(150)));

            first.SetResult(null);
            AssertResult(await client.Read(), "1", true);
            await next.Task.WaitAsync(Timeout);
            Assert.Equal(17, calls);
        }
        finally
        {
            first.TrySetResult(null);
            rest.TrySetResult(null);
        }
    }

    [Fact]
    public async Task ACommandCanFinishAfterItsConnectionClosed()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var service = new Service(command =>
        {
            if (command is not StreamDeckCommand.Screenshot) return Task.FromResult<string?>(null);
            entered.SetResult();
            return result.Task;
        });
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        await client.Read();
        await client.Send("""{"type":"screenshot","request":8,"slot":1}""" + "\n");
        await entered.Task.WaitAsync(Timeout);
        client.Reset();

        var peers = new List<Peer>();
        try
        {
            using var deadline = new CancellationTokenSource(Timeout);
            // The closed connection must give up its place even while its screenshot is pending.
            while (peers.Count < 8)
            {
                var peer = await Peer.Connect(discovery);
                try
                {
                    await peer.Send(Hello(discovery));
                    if (await peer.ReadLine(deadline.Token) is { } line)
                    {
                        Assert.Equal("state", JsonSerializer.Deserialize<JsonElement>(line).GetProperty("type").GetString());
                        peers.Add(peer);
                        continue;
                    }
                }
                catch (IOException error) when (error.InnerException is SocketException
                    { SocketErrorCode: SocketError.ConnectionReset }) { }
                finally
                {
                    if (!peers.Contains(peer)) peer.Dispose();
                }
                await Task.Delay(10, deadline.Token);
            }

            result.SetResult("failed");
            await peers[0].Send("""{"type":"record","request":8,"slot":1,"on":true}""" + "\n");
            AssertResult(await peers[0].Read(), "8", true);
        }
        finally
        {
            result.TrySetResult("failed");
            foreach (var peer in peers) peer.Dispose();
        }
    }

    [Fact]
    public async Task TheNinthConnectionIsRefused()
    {
        using var service = new Service();
        var discovery = await service.Start();
        var peers = new List<Peer>();
        try
        {
            for (int i = 0; i < 8; i++)
            {
                var peer = await Peer.Connect(discovery);
                peers.Add(peer);
                await peer.Send(Hello(discovery));
                Assert.Equal("state", (await peer.Read()).GetProperty("type").GetString());
            }
            using var extra = await Peer.Connect(discovery);
            Assert.Null(await extra.ReadLine());
        }
        finally
        {
            foreach (var peer in peers) peer.Dispose();
        }
    }

    [Fact]
    public async Task TheHelloDeadlineIncludesPartialLines()
    {
        using var service = new Service(helloDeadline: TimeSpan.FromMilliseconds(500));
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send("{\"type\":");
        Assert.Null(await client.ReadLine());
    }

    [Fact]
    public async Task AClientThatStopsReadingIsDropped()
    {
        using var service = new Service();
        var discovery = await service.Start();
        using var slow = await Peer.Connect(discovery, receiveBufferSize: 1024);
        await slow.Send(Hello(discovery));
        await slow.Read();
        using var fast = await Peer.Connect(discovery);
        await fast.Send(Hello(discovery));
        await fast.Read();

        const int stateCount = 4;
        string name = new('x', 4 * 1024 * 1024);
        int publishedBytes = 0;
        // Winsock can accept the first oversized write in full even when the peer stops reading.
        for (int i = 0; i < stateCount; i++)
        {
            var scene = new StreamDeckScene(Guid.NewGuid(), name);
            using var fastDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            service.Server.Update(new([scene], scene.Id, false, []));
            var spacing = Task.Delay(TimeSpan.FromMilliseconds(300));
            string? line = await fast.ReadLine(fastDeadline.Token);
            Assert.NotNull(line);
            using var received = JsonDocument.Parse(line);
            Assert.Equal(scene.Id, received.RootElement.GetProperty("current").GetGuid());
            publishedBytes += Encoding.UTF8.GetByteCount(line) + 1;
            if (i < stateCount - 1) await spacing;
        }

        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.True(await slow.DrainToEnd() < publishedBytes);
    }

    [Fact]
    public async Task StopRemovesOnlyOurFileAndClosesClientsEvenOnQuickRestart()
    {
        using var service = new Service();
        var first = await service.Start();
        using var client = await Peer.Connect(first);
        await client.Send(Hello(first));
        await client.Read();

        service.Server.Stop();
        Assert.False(File.Exists(service.Path));
        var next = await service.Start();
        Assert.Null(await client.ReadLine());
        Assert.NotEqual(Token(first), Token(next));
        using (var restarted = await Peer.Connect(next))
        {
            await restarted.Send(Hello(next));
            Assert.Equal("state", (await restarted.Read()).GetProperty("type").GetString());
        }

        string other = "{\"protocol\":1,\"port\":12345,\"token\":\"" + new string('a', 64) + "\"}";
        File.WriteAllText(service.Path, other);
        service.Server.Stop();
        Assert.Equal(other, File.ReadAllText(service.Path));
    }

    [Fact]
    public async Task StartStopBeforePublicationLeavesOnlyTheNewListener()
    {
        using var service = new Service();
        service.Server.Start();
        service.Server.Stop();
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        Assert.Equal("state", (await client.Read()).GetProperty("type").GetString());
        Assert.Single(Directory.GetFiles(service.Folder));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopDoesNotWaitForAPendingHandler(bool finishSending)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var service = new Service(_ =>
        {
            entered.SetResult();
            return result.Task;
        });
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        await client.Read();
        await client.Send(finishSending ? """{"type":"screenshot","request":1,"slot":1}""" + "\n"
            : Switch("1", Guid.NewGuid().ToString("D")));
        await entered.Task.WaitAsync(Timeout);
        if (finishSending) client.FinishSending();
        try
        {
            await Task.Run(service.Server.Stop).WaitAsync(Timeout);
            Assert.False(File.Exists(service.Path));
            Assert.Null(await client.ReadLine());
        }
        finally { result.TrySetResult(null); }
    }

    [Fact]
    public async Task ADiscoveryWriteFailureIsReportedAndTheTemporaryFileIsRemoved()
    {
        var status = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var service = new Service(status: error => status.TrySetResult(error));
        Directory.CreateDirectory(service.Path);
        service.Server.Start();
        Assert.NotNull(await status.Task.WaitAsync(Timeout));
        Assert.Empty(Directory.GetFiles(service.Folder));
        Assert.True(Directory.Exists(service.Path));
    }

    [Fact]
    public async Task ADiscoveryFailureAtStartupIsRetried()
    {
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var listening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var service = new Service(status: error =>
        {
            if (error == null) listening.TrySetResult();
            else failed.TrySetResult();
        });
        Directory.CreateDirectory(service.Path);
        service.Server.Start();
        await failed.Task.WaitAsync(Timeout);
        Directory.Delete(service.Path);
        await listening.Task.WaitAsync(Timeout);
        var discovery = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(service.Path));
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        Assert.Equal("state", (await client.Read()).GetProperty("type").GetString());
    }

    [Fact]
    public async Task TheListenerDoesNotAnswerOnOtherInterfaces()
    {
        using var service = new Service();
        var discovery = await service.Start();
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Select(entry => entry.Address)
            .Where(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address));
        foreach (var address in addresses)
        {
            using var socket = new TcpClient(AddressFamily.InterNetwork);
            using var deadline = new CancellationTokenSource(Timeout);
            var error = await Assert.ThrowsAsync<SocketException>(
                () => socket.ConnectAsync(address, Port(discovery), deadline.Token).AsTask());
            Assert.Equal(SocketError.ConnectionRefused, error.SocketErrorCode);
        }
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        Assert.Equal("state", (await client.Read()).GetProperty("type").GetString());
    }

    private static int Port(JsonElement discovery) => discovery.GetProperty("port").GetInt32();
    private static string Token(JsonElement discovery) => discovery.GetProperty("token").GetString()!;

    private static string Hello(JsonElement discovery, int protocol = 1, string? token = null) =>
        JsonSerializer.Serialize(new { type = "hello", protocol, token = token ?? Token(discovery), ignored = true }) + "\n";

    private static string Switch(string request, string scene) =>
        $$"""{"type":"switch","request":{{request}},"scene":"{{scene}}"}""" + "\n";

    private static Guid[] SceneIds(JsonElement state) =>
        state.GetProperty("scenes").EnumerateArray().Select(scene => scene.GetProperty("id").GetGuid()).ToArray();

    private static StreamDeckSlot[] Slots(JsonElement state) =>
        state.GetProperty("slots").EnumerateArray().Select(slot => new StreamDeckSlot(
            slot.GetProperty("id").GetInt32(), slot.GetProperty("name").GetString()!,
            slot.GetProperty("showing").GetBoolean(), slot.GetProperty("recording").GetBoolean(),
            slot.GetProperty("problem").GetBoolean())).ToArray();

    private static async Task AssertInvalidCommand(string message)
    {
        int calls = 0;
        using var service = new Service(_ =>
        {
            calls++;
            return Task.FromResult<string?>(null);
        });
        var discovery = await service.Start();
        using var client = await Peer.Connect(discovery);
        await client.Send(Hello(discovery));
        await client.Read();
        await client.Send(message + "\n");
        await AssertRefusal(client, "bad-message");
        Assert.Equal(0, calls);
    }

    private static async Task<JsonElement> AssertRefusal(Peer peer, string error)
    {
        var refusal = await peer.Read();
        Assert.Equal("error", refusal.GetProperty("type").GetString());
        Assert.Equal(error, refusal.GetProperty("error").GetString());
        Assert.Null(await peer.ReadLine());
        return refusal;
    }

    private static void AssertResult(JsonElement result, string request, bool ok, string? error = "unknown-scene")
    {
        Assert.Equal("result", result.GetProperty("type").GetString());
        Assert.Equal(request, result.GetProperty("request").GetRawText());
        Assert.Equal(ok, result.GetProperty("ok").GetBoolean());
        if (ok) Assert.False(result.TryGetProperty("error", out _));
        else Assert.Equal(error, result.GetProperty("error").GetString());
    }

    private sealed class Service : IDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("mirror-wall-stream-deck-").FullName;
        public string Path => System.IO.Path.Combine(Folder, "stream-deck.json");
        public StreamDeckServer Server { get; }

        public Service(Func<StreamDeckCommand, Task<string?>>? runCommand = null, TimeSpan? helloDeadline = null,
            Action<Exception?>? status = null)
        {
            Server = new StreamDeckServer(Path, runCommand ?? (_ => Task.FromResult<string?>("unknown-scene")),
                status ?? (_ => { }), helloDeadline);
        }

        public async Task<JsonElement> Start()
        {
            Server.Start();
            using var deadline = new CancellationTokenSource(Timeout);
            while (!File.Exists(Path)) await Task.Delay(10, deadline.Token);
            return JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path, deadline.Token));
        }

        public void Dispose()
        {
            Server.Stop();
            Directory.Delete(Folder, recursive: true);
        }
    }

    private sealed class Peer : IDisposable
    {
        private readonly TcpClient socket;
        private readonly StreamReader reader;

        private Peer(TcpClient socket)
        {
            this.socket = socket;
            reader = new StreamReader(socket.GetStream(), Encoding.UTF8);
        }

        public static async Task<Peer> Connect(JsonElement discovery, int? receiveBufferSize = null)
        {
            var socket = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                if (receiveBufferSize is { } size) socket.ReceiveBufferSize = size;
                using var deadline = new CancellationTokenSource(Timeout);
                await socket.ConnectAsync(IPAddress.Loopback, Port(discovery), deadline.Token);
                return new Peer(socket);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        public async Task Send(string line)
        {
            using var deadline = new CancellationTokenSource(Timeout);
            await socket.GetStream().WriteAsync(Encoding.UTF8.GetBytes(line), deadline.Token);
        }

        public void FinishSending() => socket.Client.Shutdown(SocketShutdown.Send);

        public void Reset()
        {
            socket.LingerState = new LingerOption(true, 0);
            socket.Client.Dispose();
        }

        public async Task<string?> ReadLine(CancellationToken cancellation = default)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(Timeout);
            return await reader.ReadLineAsync(deadline.Token);
        }

        public async Task<JsonElement> Read()
        {
            string? line = await ReadLine();
            Assert.NotNull(line);
            return JsonSerializer.Deserialize<JsonElement>(line);
        }

        public async Task<int> DrainToEnd()
        {
            using var deadline = new CancellationTokenSource(Timeout);
            var stream = socket.GetStream();
            byte[] buffer = new byte[64 * 1024];
            int total = 0;
            try
            {
                int count;
                while ((count = await stream.ReadAsync(buffer, deadline.Token)) != 0)
                    total += count;
            }
            catch (IOException error) when (error.InnerException is SocketException
                { SocketErrorCode: SocketError.ConnectionReset }) { }
            catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionReset) { }
            return total;
        }

        public void Dispose()
        {
            reader.Dispose();
            socket.Dispose();
        }
    }
}

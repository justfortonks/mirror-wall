import Darwin
import Foundation
import os
import XCTest
@testable import MirrorCore

final class StreamDeckServerTests: XCTestCase {
    private let firstID = UUID(uuidString: "01234567-89ab-cdef-0123-456789abcdef")!
    private let secondID = UUID(uuidString: "fedcba98-7654-3210-fedc-ba9876543210")!

    func testHelloReturnsStateInSceneOrder() throws {
        let (server, file) = try makeServer()
        server.update(.init(scenes: [
            .init(id: secondID, name: "Zoom"),
            .init(id: firstID, name: "Écran\n2")
        ], current: firstID, stageOpen: true, slots: [
            .init(id: 4, name: "Back", showing: true, recording: false, problem: false),
            .init(id: 1, name: "Front", showing: false, recording: true, problem: true)
        ]))
        let discovery = try start(server, file)
        let client = try connect(discovery)
        let state = try client.message()
        XCTAssertEqual(state["type"] as? String, "state")
        XCTAssertEqual(state["protocol"] as? Int, 1)
        XCTAssertEqual(state["stageOpen"] as? Bool, true)
        XCTAssertEqual(state["standby"] as? Bool, false)
        XCTAssertEqual(state["current"] as? String, firstID.uuidString.lowercased())
        XCTAssertEqual(state["scenes"] as? [[String: String]], [
            ["id": secondID.uuidString.lowercased(), "name": "Zoom"],
            ["id": firstID.uuidString.lowercased(), "name": "Écran\n2"]
        ])
        let slots = try XCTUnwrap(state["slots"] as? [[String: Any]])
        XCTAssertEqual(slots.map { $0["id"] as? Int }, [4, 1])
        XCTAssertEqual(slots.map { $0["name"] as? String }, ["Back", "Front"])
        XCTAssertEqual(slots.map { $0["showing"] as? Bool }, [true, false])
        XCTAssertEqual(slots.map { $0["recording"] as? Bool }, [false, true])
        XCTAssertEqual(slots.map { $0["problem"] as? Bool }, [false, true])
    }

    func testHelloRefusalsDeliverErrorBeforeClosing() throws {
        let (server, file) = try makeServer()
        let discovery = try start(server, file)
        let wrongToken = String(repeating: discovery.token.first == "0" ? "1" : "0", count: 64)
        try assertRefusal("unauthorized", port: discovery.port, input: hello(wrongToken))
        try assertRefusal("unsupported-protocol", port: discovery.port, input: hello(wrongToken, version: 2))
        try assertRefusal("bad-message", port: discovery.port, input: #"{"type":"switch"}"# + "\n")
        try assertRefusal("bad-message", port: discovery.port, input: "[]\n")
    }

    func testHTTPAndWebSocketUpgradeAreRefused() throws {
        let (server, file) = try makeServer()
        let port = try start(server, file).port
        try assertRefusal("bad-message", port: port, input: "GET / HTTP/1.1\r\n")
        try assertRefusal("bad-message", port: port, input: """
            GET / HTTP/1.1\r
            Host: localhost\r
            Connection: Upgrade\r
            Upgrade: websocket\r
            Sec-WebSocket-Version: 13\r
            Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r
            \r\n
            """)
    }

    func testLineLimitWithAndWithoutNewline() throws {
        let (server, file) = try makeServer()
        let discovery = try start(server, file)
        let prefix = String(hello(discovery.token).dropLast())
        let limit = 4096
        let maximum = prefix + String(repeating: " ", count: limit - prefix.utf8.count)
        let client = try StreamDeckSocket(port: discovery.port)
        try client.write(maximum + "\n")
        XCTAssertEqual(try client.message()["type"] as? String, "state")
        try assertRefusal("bad-message", port: discovery.port, input: maximum + " \n")
        try assertRefusal("bad-message", port: discovery.port, input: maximum + " ")
    }

    func testSplitAndJoinedLinesAndSwitchResultsStayInOrder() throws {
        let knownID = firstID
        let (server, file) = try makeServer { command, reply in
            reply(command == .switchScene(knownID) ? .ok : .error(.unknownScene))
        }
        let discovery = try start(server, file)
        let client = try StreamDeckSocket(port: discovery.port)
        let greeting = hello(discovery.token)
        try client.write(String(greeting.prefix(20)))
        XCTAssertFalse(try client.isReadable(within: 100))
        try client.write(String(greeting.dropFirst(20)) + #"{"type":"future-message","extra":true}"# + "\n"
            + switchLine(request: 0, scene: firstID.uuidString)
            + switchLine(request: 8, scene: secondID.uuidString.lowercased())
            + switchLine(request: 9, scene: firstID.uuidString.lowercased()))

        XCTAssertEqual(try client.message()["type"] as? String, "state")
        for (request, ok) in [(0, true), (8, false), (9, true)] {
            let result = try client.message()
            XCTAssertEqual(result["type"] as? String, "result")
            XCTAssertEqual(result["request"] as? Int, request)
            XCTAssertEqual(result["ok"] as? Bool, ok)
            XCTAssertEqual(result["error"] as? String, ok ? nil : "unknown-scene")
        }
    }

    func testStatePushedOnChangeAndDeduplicated() throws {
        let (server, file) = try makeServer()
        let client = try connect(start(server, file))
        let initial = try client.message()
        XCTAssertTrue(initial["current"] is NSNull)
        XCTAssertEqual(initial["stageOpen"] as? Bool, false)
        XCTAssertEqual(initial["scenes"] as? [[String: String]], [])
        XCTAssertEqual((initial["slots"] as? [[String: Any]])?.count, 0)

        let one = StreamDeckProtocol.Scene(id: firstID, name: "A")
        let two = StreamDeckProtocol.Scene(id: secondID, name: "B")
        let state = StreamDeckProtocol.State(scenes: [one, two], current: firstID, stageOpen: false)
        server.update(state)
        XCTAssertEqual(try client.message()["current"] as? String, firstID.uuidString.lowercased())
        server.update(state)
        XCTAssertFalse(try client.isReadable(within: 150))

        server.update(.init(scenes: [two, one], current: firstID, stageOpen: false))
        let reordered = try client.message()
        XCTAssertEqual((reordered["scenes"] as? [[String: String]])?.map { $0["name"] }, ["B", "A"])
        server.update(.init(scenes: [two, one], current: firstID, stageOpen: true))
        XCTAssertEqual(try client.message()["stageOpen"] as? Bool, true)
    }

    func testStandbyStatePushesEvenWhenTheStageStaysClosed() throws {
        let (server, file) = try makeServer()
        let client = try connect(start(server, file))
        XCTAssertEqual(try client.message()["standby"] as? Bool, false)

        let state = StreamDeckProtocol.State(scenes: [], current: nil, stageOpen: false, standby: true)
        server.update(state)
        let update = try client.message()
        XCTAssertEqual(update["standby"] as? Bool, true)
        XCTAssertEqual(update["stageOpen"] as? Bool, false)
        XCTAssertTrue(update["current"] is NSNull)
        server.update(state)
        XCTAssertFalse(try client.isReadable(within: 150))

        server.update(.init(scenes: [], current: nil, stageOpen: false, standby: false))
        XCTAssertEqual(try client.message()["standby"] as? Bool, false)
    }

    func testStandbyCommandsAcceptBothBooleans() throws {
        let received = OSAllocatedUnfairLock(initialState: [StreamDeckProtocol.Command]())
        let (server, file) = try makeServer { command, reply in
            received.withLock { $0.append(command) }
            reply(.ok)
        }
        let client = try connect(start(server, file))
        _ = try client.message()
        try client.write(#"{"type":"standby","request":10,"on":true}"# + "\n"
            + #"{"type":"standby","request":11,"on":false}"# + "\n")
        try assertResult(client, request: 10)
        try assertResult(client, request: 11)
        XCTAssertEqual(received.withLock { $0 }, [.standby(on: true), .standby(on: false)])
    }

    func testStandbyRequiresHelloAndABoolean() throws {
        let (server, file) = try makeServer { _, _ in XCTFail("Invalid command was dispatched") }
        let discovery = try start(server, file)
        try assertRefusal("bad-message", port: discovery.port, input: #"{"type":"standby","request":10,"on":true}"# + "\n")
        for on in ["", #","on":0"#, #","on":1"#, #","on":"true""#, #","on":null"#, #","on":{}"#, #","on":[]"#] {
            try assertBadCommand(discovery, #"{"type":"standby","request":10"# + on + "}\n")
        }
    }

    func testMaximumRequestIntegerRoundTrips() throws {
        let knownID = firstID
        let (server, file) = try makeServer { command, reply in
            reply(command == .switchScene(knownID) ? .ok : .error(.unknownScene))
        }
        let client = try connect(start(server, file))
        XCTAssertEqual(try client.message()["type"] as? String, "state")
        let request = Int32.max
        try client.write(#"{"extra":{"request":7},"scene":"\#(firstID)","type":"switch","requ\u0065st":\#(request)}"# + "\n")
        let result = try client.message()
        XCTAssertEqual(result["type"] as? String, "result")
        XCTAssertEqual(result["request"] as? Int, Int(request))
        XCTAssertEqual(result["ok"] as? Bool, true)
    }

    func testInvalidRequestIntegersAreRefused() throws {
        let (server, file) = try makeServer()
        let discovery = try start(server, file)
        for request in ["-1", "2147483648", "1.5", "1.0", "1e0", #""1""#, "true"] {
            let client = try connect(discovery)
            XCTAssertEqual(try client.message()["type"] as? String, "state")
            try client.write(#"{"type":"switch","request":\#(request),"scene":"\#(firstID)"}"# + "\n")
            XCTAssertEqual(try client.message()["error"] as? String, "bad-message", request)
            try client.expectClose()
        }
    }

    func testSlotChangesArePushedAndDeduplicated() throws {
        let (server, file) = try makeServer()
        let client = try connect(start(server, file))
        XCTAssertEqual(try client.message()["type"] as? String, "state")

        let one = StreamDeckProtocol.Slot(id: 1, name: "One", showing: false, recording: false, problem: false)
        let two = StreamDeckProtocol.Slot(id: 2, name: "Two", showing: true, recording: true, problem: false)
        let changes = [
            [one], [one, two], [two, one], [two],
            [.init(id: 2, name: "Renamed", showing: true, recording: true, problem: false)],
            [.init(id: 2, name: "Renamed", showing: false, recording: true, problem: false)],
            [.init(id: 2, name: "Renamed", showing: false, recording: true, problem: true)],
            [.init(id: 2, name: "Renamed", showing: false, recording: false, problem: true)],
            []
        ]
        for slots in changes {
            let state = StreamDeckProtocol.State(scenes: [], current: nil, stageOpen: false, slots: slots)
            server.update(state)
            let message = try client.message()
            XCTAssertEqual(message["type"] as? String, "state")
            let encoded = try XCTUnwrap(message["slots"] as? [[String: Any]])
            XCTAssertEqual(encoded.map { $0["id"] as? Int }, slots.map(\.id))
            XCTAssertEqual(encoded.map { $0["name"] as? String }, slots.map(\.name))
            XCTAssertEqual(encoded.map { $0["showing"] as? Bool }, slots.map(\.showing))
            XCTAssertEqual(encoded.map { $0["recording"] as? Bool }, slots.map(\.recording))
            XCTAssertEqual(encoded.map { $0["problem"] as? Bool }, slots.map(\.problem))
        }
        server.update(.init(scenes: [], current: nil, stageOpen: false, slots: []))
        XCTAssertFalse(try client.isReadable(within: 150))
    }

    func testRecordAndScreenshotCommandsAndResults() throws {
        let commands: [(String, StreamDeckProtocol.Command, StreamDeckProtocol.Outcome, String?)] = [
            (#""type":"record","slot":null,"on":true"#, .record(.all, on: true), .ok, nil),
            (#""type":"record","slot":null,"on":false"#, .record(.all, on: false), .ok, nil),
            (#""type":"record","sl\u006ft":1,"on":true"#, .record(.one(1), on: true), .ok, nil),
            (#""type":"record","slot":1,"on":false"#, .record(.one(1), on: false), .ok, nil),
            (#""type":"record","slot":-1,"on":true"#, .record(.one(-1), on: true), .error(.unknownSlot), "unknown-slot"),
            (#""type":"screenshot","slot":null"#, .screenshot(.all), .ok, nil),
            (#""type":"screenshot","slot":1"#, .screenshot(.one(1)), .ok, nil),
            (#""type":"screenshot","slot":3"#, .screenshot(.one(3)), .error(.unknownSlot), "unknown-slot"),
            (#""type":"screenshot","slot":4"#, .screenshot(.one(4)), .error(.noPicture), "no-picture"),
            (#""type":"screenshot","slot":5"#, .screenshot(.one(5)), .error(.failed), "failed")
        ]
        let next = OSAllocatedUnfairLock(initialState: 0)
        let (server, file) = try makeServer { command, reply in
            let index = next.withLock { index in
                defer { index += 1 }
                return index
            }
            guard commands.indices.contains(index) else { XCTFail("Unexpected command"); return }
            XCTAssertEqual(command, commands[index].1)
            reply(commands[index].2)
        }
        let client = try connect(start(server, file))
        XCTAssertEqual(try client.message()["type"] as? String, "state")
        for (request, test) in commands.enumerated() {
            try client.write("{\"request\":\(request),\(test.0)}\n")
            try assertResult(client, request: request, error: test.3)
        }
        for slot in ["9223372036854775808", "-9223372036854775809", String(repeating: "9", count: 350)] {
            try client.write("{\"type\":\"screenshot\",\"request\":20,\"slot\":\(slot)}\n")
            try assertResult(client, request: 20, error: "unknown-slot")
        }
        XCTAssertEqual(next.withLock { $0 }, commands.count)
    }

    func testInvalidRecordAndScreenshotFieldsAreRefusedBeforeDispatch() throws {
        let (server, file) = try makeServer { _, _ in XCTFail("Invalid command was dispatched") }
        let discovery = try start(server, file)
        for type in ["record", "screenshot"] {
            for slot in [nil, "1.5", "1.0", "1e0", "1E+0", #""1""#, #""null""#, "true", "false", "{}", "[]"] {
                let field = slot.map { ",\"slot\":\($0)" } ?? ""
                try assertBadCommand(discovery, "{\"type\":\"\(type)\",\"request\":1,\"on\":true\(field)}\n")
            }
            for request in [nil, "-1", "2147483648", "1.0", "1e0", #""1""#, "true", "null"] {
                let field = request.map { ",\"request\":\($0)" } ?? ""
                try assertBadCommand(discovery, "{\"type\":\"\(type)\",\"slot\":null,\"on\":true\(field)}\n")
            }
        }
        for on in [nil, "0", "1", #""true""#, "null", "[]", "{}"] {
            let field = on.map { ",\"on\":\($0)" } ?? ""
            try assertBadCommand(discovery, "{\"type\":\"record\",\"request\":1,\"slot\":9223372036854775808\(field)}\n")
        }
    }

    func testCombiningMarkAtTheStartOfAnUnknownKeyDoesNotMakeItSlot() throws {
        let (server, file) = try makeServer { _, _ in XCTFail("Invalid command was dispatched") }
        let discovery = try start(server, file)
        try assertBadCommand(discovery, "{\"type\":\"screenshot\",\"request\":1,\"\u{0301}slot\":1}\n")
    }

    func testDuplicateFieldsUseTheirLastValues() throws {
        let scene = secondID.uuidString
        let (server, file) = try makeServer { command, reply in
            XCTAssertEqual(command, .record(.one(3), on: true))
            reply(.ok)
        }
        let discovery = try start(server, file)
        let client = try StreamDeckSocket(port: discovery.port)
        try client.write(#"{"type":"other","type":"hello","protocol":2,"protocol":1,"token":"wrong","token":"\#(discovery.token)"}"# + "\n")
        XCTAssertEqual(try client.message()["type"] as? String, "state")
        try client.write(#"{"type":"switch","type":"record","request":{},"request":2,"slot":null,"sl\u006ft":3,"on":false,"on":true,"extra":{"request":99,"slot":99,"on":false}}"# + "\n")
        try assertResult(client, request: 2)

        try assertBadCommand(discovery, #"{"type":"switch","request":1,"scene":"\#(scene)","scene":[]}"# + "\n")
        try assertBadCommand(discovery, #"{"type":"screenshot","request":1,"request":{},"slot":1}"# + "\n")
        try assertBadCommand(discovery, #"{"type":"screenshot","request":1,"slot":1,"slot":[]}"# + "\n")
    }

    func testScreenshotRepliesCanArriveOutOfOrderAndOnlyOnce() throws {
        let replies = OSAllocatedUnfairLock(initialState: [StreamDeckProtocol.SlotTarget: StreamDeckServer.Reply]())
        let started = expectation(description: "Both screenshots started")
        started.expectedFulfillmentCount = 2
        let (server, file) = try makeServer { command, reply in
            guard case .screenshot(let target) = command else { XCTFail("Unexpected command"); return }
            replies.withLock { $0[target] = reply }
            started.fulfill()
        }
        let client = try connect(start(server, file))
        XCTAssertEqual(try client.message()["type"] as? String, "state")
        try client.write(#"{"type":"screenshot","request":1,"slot":null}"# + "\n"
            + #"{"type":"screenshot","request":2,"slot":3}"# + "\n")
        try client.finishWriting()
        wait(for: [started], timeout: 2)
        XCTAssertFalse(try client.isReadable(within: 100))
        let second = try XCTUnwrap(replies.withLock { $0[.one(3)] })
        second(.ok)
        second(.error(.failed))
        try assertResult(client, request: 2)
        let first = try XCTUnwrap(replies.withLock { $0[.all] })
        first(.error(.noPicture))
        try assertResult(client, request: 1, error: "no-picture")
        try client.expectClose()
    }

    func testScreenshotReplyAfterConnectionClosesIsDropped() throws {
        let pending = OSAllocatedUnfairLock(initialState: Optional<StreamDeckServer.Reply>.none)
        let started = expectation(description: "Screenshot started")
        let (server, file) = try makeServer { command, reply in
            if case .screenshot = command {
                pending.withLock { $0 = reply }
                started.fulfill()
            } else {
                reply(.ok)
            }
        }
        let discovery = try start(server, file)
        let client = try connect(discovery)
        XCTAssertEqual(try client.message()["type"] as? String, "state")
        try client.write(#"{"type":"screenshot","request":1,"slot":null}"# + "\n")
        wait(for: [started], timeout: 2)
        try client.write(#"{"type":"screenshot","request":2}"# + "\n")
        XCTAssertEqual(try client.message()["error"] as? String, "bad-message")
        try client.expectClose()

        let replacement = try connect(discovery)
        XCTAssertEqual(try replacement.message()["type"] as? String, "state")
        let reply = try XCTUnwrap(pending.withLock { $0 })
        reply(.ok)
        try replacement.write(switchLine(request: 1, scene: firstID.uuidString))
        try assertResult(replacement, request: 1)
        XCTAssertFalse(try replacement.isReadable(within: 150))
    }

    func testDiscoveryFailureIsReportedAndRetried() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        let file = folder.appendingPathComponent("stream-deck.json", isDirectory: true)
        try FileManager.default.createDirectory(at: file, withIntermediateDirectories: true)
        let failed = expectation(description: "Discovery failed")
        let listening = expectation(description: "Retry opened the listener")
        let server = StreamDeckServer(discoveryURL: file, onCommand: { _, reply in reply(.error(.unknownScene)) }) { status in
            switch status {
            case .failed: failed.fulfill()
            case .listening: listening.fulfill()
            }
        }
        defer {
            server.stop()
            try? FileManager.default.removeItem(at: folder)
        }
        server.start()
        wait(for: [failed], timeout: 2)
        try FileManager.default.removeItem(at: file)
        wait(for: [listening], timeout: 2)
        let client = try connect(readDiscovery(file))
        XCTAssertEqual(try client.message()["type"] as? String, "state")
    }

    func testStartAfterDiscoveryRetriesAreExhausted() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        let file = folder.appendingPathComponent("stream-deck.json", isDirectory: true)
        try FileManager.default.createDirectory(at: file, withIntermediateDirectories: true)
        let failed = expectation(description: "Initial attempt and three retries failed")
        failed.expectedFulfillmentCount = 4
        let server = StreamDeckServer(discoveryURL: file, onCommand: { _, reply in reply(.error(.unknownScene)) }) { status in
            if case .failed = status { failed.fulfill() }
        }
        defer {
            server.stop()
            try? FileManager.default.removeItem(at: folder)
        }
        server.start()
        wait(for: [failed], timeout: 3)
        try FileManager.default.removeItem(at: file)
        let client = try connect(start(server, file))
        XCTAssertEqual(try client.message()["type"] as? String, "state")
    }

    func testNinthConnectionIsClosed() throws {
        let (server, file) = try makeServer()
        let discovery = try start(server, file)
        let clients = try (1...8).map { _ in
            let client = try connect(discovery)
            XCTAssertEqual(try client.message()["type"] as? String, "state")
            return client
        }
        do {
            let excess = try StreamDeckSocket(port: discovery.port)
            try excess.expectClose()
        } catch let error as POSIXError where error.code == .ECONNRESET || error.code == .ECONNREFUSED {
            // The refusal can race with connect.
        }
        for client in clients {
            try client.write(switchLine(request: 1, scene: firstID.uuidString))
            XCTAssertEqual(try client.message()["error"] as? String, "unknown-scene")
        }
    }

    func testClientGetsOnlyTheNewestStateAfterAStalledWrite() throws {
        let (server, file) = try makeServer()
        let discovery = try start(server, file)
        let client = try StreamDeckSocket(port: discovery.port, receiveBuffer: 32_768)
        try client.write(hello(discovery.token))
        XCTAssertEqual(try client.message()["type"] as? String, "state")

        let longName = String(repeating: "A", count: 8 * 1024 * 1024)
        server.update(.init(scenes: [.init(id: firstID, name: longName)], current: firstID, stageOpen: true))
        XCTAssertTrue(try client.isReadable(within: 2_000))
        server.update(.init(scenes: [], current: nil, stageOpen: false))
        server.update(.init(scenes: [.init(id: secondID, name: "Newest")], current: secondID, stageOpen: true))
        XCTAssertGreaterThan(try client.messageLine().count, longName.utf8.count)
        XCTAssertEqual(try client.message()["current"] as? String, secondID.uuidString.lowercased())
    }

    func testClientThatStopsReadingIsDropped() throws {
        let (server, file) = try makeServer(helloTimeout: 15)
        let discovery = try start(server, file)
        let idle = try (1...7).map { _ in try StreamDeckSocket(port: discovery.port) }
        defer { withExtendedLifetime(idle) {} }
        let stalled = try StreamDeckSocket(port: discovery.port, receiveBuffer: 4_096)
        try stalled.write(hello(discovery.token))
        XCTAssertEqual(try stalled.message()["type"] as? String, "state")

        let longName = String(repeating: "B", count: 8 * 1024 * 1024)
        server.update(.init(scenes: [.init(id: firstID, name: longName)], current: firstID, stageOpen: true))
        XCTAssertTrue(try stalled.isReadable(within: 2_000))
        server.update(.init(scenes: [], current: nil, stageOpen: false))
        Thread.sleep(forTimeInterval: 5.2)
        let replacement = try connect(discovery)
        XCTAssertEqual(try replacement.message()["stageOpen"] as? Bool, false)
    }

    func testDiscoveryModeContentsAndRemoval() throws {
        let (server, file) = try makeServer()
        let discovery = try start(server, file)
        let attributes = try FileManager.default.attributesOfItem(atPath: file.path)
        XCTAssertEqual(attributes[.posixPermissions] as? Int, 0o600)
        let object = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])
        XCTAssertEqual(Set(object.keys), ["protocol", "port", "token"])
        XCTAssertEqual(discovery.protocolVersion, 1)
        XCTAssertGreaterThan(discovery.port, 0)
        XCTAssertNotNil(discovery.token.range(of: "^[0-9a-f]{64}$", options: .regularExpression))
        let client = try connect(discovery)
        XCTAssertEqual(try client.message()["type"] as? String, "state")
        server.stop()
        XCTAssertFalse(FileManager.default.fileExists(atPath: file.path))
        try client.expectClose()
    }

    func testStopKeepsAnotherServersDiscovery() throws {
        let (server, file) = try makeServer()
        let first = try start(server, file)
        let other = StreamDeckServer(discoveryURL: file, onCommand: { _, reply in reply(.error(.unknownScene)) }, onStatus: { _ in })
        defer { other.stop() }
        let second = try start(other, file, replacing: first.token)
        server.stop()
        XCTAssertEqual(try readDiscovery(file).token, second.token)
        let client = try connect(second)
        XCTAssertEqual(try client.message()["type"] as? String, "state")
    }

    func testRapidRestartKeepsOnlyCurrentListenerAndUsesNewToken() throws {
        let (server, file) = try makeServer()
        let first = try start(server, file)
        server.stop()
        server.start()
        server.stop()
        XCTAssertFalse(FileManager.default.fileExists(atPath: file.path))
        let second = try start(server, file)
        XCTAssertNotEqual(first.token, second.token)
        try assertRefusal("unauthorized", port: second.port, input: hello(first.token))
        let client = try connect(second)
        XCTAssertEqual(try client.message()["type"] as? String, "state")
        XCTAssertEqual(try readDiscovery(file).token, second.token)
    }

    func testListenerBindsOnlyTheLoopbackAddress() throws {
        let (server, file) = try makeServer()
        let discovery = try start(server, file)
        let client = try connect(discovery)
        XCTAssertEqual(try client.message()["type"] as? String, "state")

        var addresses: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&addresses) == 0 else { throw StreamDeckSocket.posixError }
        defer { freeifaddrs(addresses) }
        var address = addresses
        while let entry = address?.pointee {
            if entry.ifa_flags & UInt32(IFF_LOOPBACK) == 0,
               let socketAddress = entry.ifa_addr, socketAddress.pointee.sa_family == AF_INET {
                let ipv4 = UnsafeRawPointer(socketAddress).load(as: sockaddr_in.self).sin_addr
                XCTAssertThrowsError(try StreamDeckSocket(port: discovery.port, address: ipv4)) { error in
                    XCTAssertEqual((error as? POSIXError)?.code, .ECONNREFUSED)
                }
            }
            address = entry.ifa_next
        }
        var anotherLoopback = in_addr()
        XCTAssertEqual(inet_pton(AF_INET, "127.0.0.2", &anotherLoopback), 1)
        XCTAssertThrowsError(try StreamDeckSocket(port: discovery.port, address: anotherLoopback))
    }

    func testHelloDeadlineClosesSilentClient() throws {
        let (server, file) = try makeServer(helloTimeout: 0.2)
        let discovery = try start(server, file)
        let silent = try StreamDeckSocket(port: discovery.port)
        try silent.expectClose(within: 1_500)
        let client = try connect(discovery)
        XCTAssertEqual(try client.message()["type"] as? String, "state")
    }

    private func makeServer(
        helloTimeout: TimeInterval = 5,
        onCommand: @escaping StreamDeckServer.CommandHandler = { _, reply in reply(.error(.unknownScene)) }
    ) throws -> (StreamDeckServer, URL) {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let file = folder.appendingPathComponent("stream-deck.json")
        let server = StreamDeckServer(discoveryURL: file, helloTimeout: helloTimeout, onCommand: onCommand, onStatus: { _ in })
        addTeardownBlock {
            server.stop()
            try FileManager.default.removeItem(at: folder)
        }
        return (server, file)
    }

    private func start(
        _ server: StreamDeckServer, _ file: URL, replacing token: String? = nil
    ) throws -> StreamDeckProtocol.Discovery {
        server.start()
        let deadline = DispatchTime.now() + 3
        repeat {
            if let discovery = try? readDiscovery(file), discovery.token != token { return discovery }
            Thread.sleep(forTimeInterval: 0.01)
        } while DispatchTime.now() < deadline
        throw StreamDeckSocket.Failure.discoveryNotWritten
    }

    private func readDiscovery(_ file: URL) throws -> StreamDeckProtocol.Discovery {
        try JSONDecoder().decode(StreamDeckProtocol.Discovery.self, from: Data(contentsOf: file))
    }

    private func connect(_ discovery: StreamDeckProtocol.Discovery) throws -> StreamDeckSocket {
        let client = try StreamDeckSocket(port: discovery.port)
        try client.write(hello(discovery.token))
        return client
    }

    private func hello(_ token: String, version: Int = 1) -> String {
        #"{"type":"hello","protocol":\#(version),"token":"\#(token)","extra":0}"# + "\n"
    }

    private func switchLine(request: Int, scene: String) -> String {
        #"{"type":"switch","request":\#(request),"scene":"\#(scene)"}"# + "\n"
    }

    private func assertResult(
        _ client: StreamDeckSocket, request: Int, error: String? = nil,
        file: StaticString = #filePath, line: UInt = #line
    ) throws {
        let result = try client.message()
        XCTAssertEqual(result["type"] as? String, "result", file: file, line: line)
        XCTAssertEqual(result["request"] as? Int, request, file: file, line: line)
        XCTAssertEqual(result["ok"] as? Bool, error == nil, file: file, line: line)
        XCTAssertEqual(result["error"] as? String, error, file: file, line: line)
    }

    private func assertBadCommand(
        _ discovery: StreamDeckProtocol.Discovery, _ input: String,
        file: StaticString = #filePath, line: UInt = #line
    ) throws {
        let client = try connect(discovery)
        XCTAssertEqual(try client.message()["type"] as? String, "state", file: file, line: line)
        try client.write(input)
        let result = try client.message()
        XCTAssertEqual(result["type"] as? String, "error", input, file: file, line: line)
        XCTAssertEqual(result["error"] as? String, "bad-message", input, file: file, line: line)
        try client.expectClose()
    }

    private func assertRefusal(
        _ code: String, port: UInt16, input: String, file: StaticString = #filePath, line: UInt = #line
    ) throws {
        let client = try StreamDeckSocket(port: port)
        try client.write(input)
        let error = try client.message()
        XCTAssertEqual(error["type"] as? String, "error", file: file, line: line)
        XCTAssertEqual(error["error"] as? String, code, file: file, line: line)
        XCTAssertEqual(error["protocol"] as? Int, code == "unsupported-protocol" ? 1 : nil, file: file, line: line)
        try client.expectClose()
    }
}

private final class StreamDeckSocket {
    enum Failure: Error {
        case discoveryNotWritten
        case timedOut
        case unexpectedClose
        case invalidMessage
    }

    static var posixError: POSIXError { POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }

    private let fd: Int32
    private var input = Data()

    init(port: UInt16, address: in_addr = in_addr(s_addr: INADDR_LOOPBACK.bigEndian), receiveBuffer: Int32? = nil) throws {
        let fd = socket(AF_INET, SOCK_STREAM, 0)
        guard fd >= 0 else { throw Self.posixError }
        do {
            var noPipe: Int32 = 1
            guard setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &noPipe, socklen_t(MemoryLayout<Int32>.size)) == 0 else {
                throw Self.posixError
            }
            if var receiveBuffer {
                let length = socklen_t(MemoryLayout<Int32>.size)
                guard setsockopt(fd, SOL_SOCKET, SO_RCVBUF, &receiveBuffer, length) == 0 else { throw Self.posixError }
            }
            var endpoint = sockaddr_in()
            endpoint.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
            endpoint.sin_family = sa_family_t(AF_INET)
            endpoint.sin_port = port.bigEndian
            endpoint.sin_addr = address
            guard fcntl(fd, F_SETFL, O_NONBLOCK) == 0 else { throw Self.posixError }
            let result = withUnsafePointer(to: &endpoint) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    Darwin.connect(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
                }
            }
            if result != 0 {
                guard errno == EINPROGRESS else { throw Self.posixError }
                var descriptor = pollfd(fd: fd, events: Int16(POLLOUT), revents: 0)
                let ready = poll(&descriptor, 1, 1_000)
                guard ready >= 0 else { throw Self.posixError }
                guard ready > 0 else { throw Failure.timedOut }
                var error: Int32 = 0
                var length = socklen_t(MemoryLayout<Int32>.size)
                guard getsockopt(fd, SOL_SOCKET, SO_ERROR, &error, &length) == 0 else { throw Self.posixError }
                if let code = POSIXErrorCode(rawValue: error) { throw POSIXError(code) }
            }
            guard fcntl(fd, F_SETFL, 0) == 0 else { throw Self.posixError }
        } catch {
            Darwin.close(fd)
            throw error
        }
        self.fd = fd
    }

    deinit { Darwin.close(fd) }

    func write(_ text: String) throws {
        try Data(text.utf8).withUnsafeBytes { bytes in
            var sent = 0
            while sent < bytes.count {
                let count = send(fd, bytes.baseAddress!.advanced(by: sent), bytes.count - sent, 0)
                guard count > 0 else { throw Self.posixError }
                sent += count
            }
        }
    }

    func finishWriting() throws {
        guard shutdown(fd, SHUT_WR) == 0 else { throw Self.posixError }
    }

    func isReadable(within milliseconds: Int32) throws -> Bool {
        if !input.isEmpty { return true }
        var descriptor = pollfd(fd: fd, events: Int16(POLLIN), revents: 0)
        let result = poll(&descriptor, 1, milliseconds)
        guard result >= 0 else { throw Self.posixError }
        return result > 0
    }

    func message() throws -> [String: Any] {
        let line = try messageLine()
        guard let object = try JSONSerialization.jsonObject(with: line) as? [String: Any] else {
            throw Failure.invalidMessage
        }
        return object
    }

    func messageLine() throws -> Data {
        var offset = input.startIndex
        while input[offset...].firstIndex(of: 0x0A) == nil {
            let data = try read(within: 2_000)
            guard !data.isEmpty else { throw Failure.unexpectedClose }
            offset = input.endIndex
            input.append(data)
        }
        let newline = input[offset...].firstIndex(of: 0x0A)!
        let line = Data(input[..<newline])
        input.removeSubrange(...newline)
        return line
    }

    func expectClose(within milliseconds: Int32 = 2_000) throws {
        XCTAssertTrue(input.isEmpty)
        do {
            let data = try read(within: milliseconds)
            XCTAssertTrue(data.isEmpty)
        } catch let error as POSIXError where error.code == .ECONNRESET {
            // A peer with unread input can reset when it closes.
        }
    }

    private func read(within milliseconds: Int32) throws -> Data {
        var descriptor = pollfd(fd: fd, events: Int16(POLLIN), revents: 0)
        let result = poll(&descriptor, 1, milliseconds)
        guard result >= 0 else { throw Self.posixError }
        guard result > 0 else { throw Failure.timedOut }
        var bytes = [UInt8](repeating: 0, count: 32_768)
        let count = recv(fd, &bytes, bytes.count, 0)
        guard count >= 0 else { throw Self.posixError }
        return Data(bytes.prefix(count))
    }
}

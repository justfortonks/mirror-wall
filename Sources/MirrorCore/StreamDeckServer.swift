import Darwin
import Foundation
import Network
import Security

public final class StreamDeckServer: @unchecked Sendable {
    public enum Status: Sendable {
        case listening
        case failed(Error)
    }

    public typealias Reply = @Sendable (StreamDeckProtocol.Outcome) -> Void
    public typealias CommandHandler = @Sendable (StreamDeckProtocol.Command, @escaping Reply) -> Void

    private static let loopback = IPv4Address("127.0.0.1")!
    private static let clientLimit = 8
    private static let pendingCommandLimit = 16
    private static let retryLimit = 3
    private static let writeTimeout: TimeInterval = 5

    private let queue = DispatchQueue(label: "Mirror Wall Stream Deck")
    private let queueKey = DispatchSpecificKey<Bool>()
    private let discoveryURL: URL
    private let helloTimeout: TimeInterval
    private let onCommand: CommandHandler
    private let onStatus: @Sendable (Status) -> Void

    private var runID: UUID?
    private var listener: NWListener?
    private var token: String?
    private var retriesLeft = retryLimit
    private var clients: [UUID: Client] = [:]
    private var state = StreamDeckProtocol.State(scenes: [], current: nil, stageOpen: false)
    private lazy var stateLine = StreamDeckProtocol.stateLine(state)

    public init(
        discoveryURL: URL, helloTimeout: TimeInterval = 5,
        onCommand: @escaping CommandHandler, onStatus: @escaping @Sendable (Status) -> Void
    ) {
        self.discoveryURL = discoveryURL
        self.helloTimeout = helloTimeout
        self.onCommand = onCommand
        self.onStatus = onStatus
        queue.setSpecific(key: queueKey, value: true)
    }

    deinit { stop() }

    public func start() {
        queue.async {
            guard self.runID == nil else { return }
            self.runID = UUID()
            self.retriesLeft = Self.retryLimit
            self.openListener()
        }
    }

    public func stop() {
        if DispatchQueue.getSpecific(key: queueKey) == true {
            stopOnQueue()
        } else {
            queue.sync { stopOnQueue() }
        }
    }

    private func stopOnQueue() {
        runID = nil
        closeListener()
    }

    public func update(_ state: StreamDeckProtocol.State) {
        queue.async {
            guard self.state != state else { return }
            self.state = state
            self.stateLine = StreamDeckProtocol.stateLine(state)
            for client in Array(self.clients.values) where client.authenticated {
                self.advance(client)
            }
        }
    }

    private func openListener() {
        do {
            var bytes = [UInt8](repeating: 0, count: 32)
            let result = SecRandomCopyBytes(kSecRandomDefault, bytes.count, &bytes)
            guard result == errSecSuccess else { throw NSError(domain: NSOSStatusErrorDomain, code: Int(result)) }
            let token = bytes.map { String(format: "%02x", $0) }.joined()
            let parameters = NWParameters.tcp
            parameters.requiredLocalEndpoint = .hostPort(host: .ipv4(Self.loopback), port: .any)
            let listener = try NWListener(using: parameters)
            listener.newConnectionHandler = { [weak self, weak listener] connection in
                guard let self, let listener, self.listener === listener else {
                    connection.cancel()
                    return
                }
                self.accept(connection)
            }
            listener.stateUpdateHandler = { [weak self, weak listener] status in
                guard let self, let listener, self.listener === listener else { return }
                switch status {
                case .ready:
                    do {
                        guard let port = listener.port else { throw POSIXError(.EADDRNOTAVAIL) }
                        try self.writeDiscovery(port: port.rawValue, token: token)
                        self.retriesLeft = Self.retryLimit
                        self.onStatus(.listening)
                    } catch {
                        self.listenerFailed(error)
                    }
                case .waiting(let error), .failed(let error):
                    self.listenerFailed(error)
                default: break
                }
            }
            self.token = token
            self.listener = listener
            listener.start(queue: queue)
        } catch {
            listenerFailed(error)
        }
    }

    private func listenerFailed(_ error: Error) {
        closeListener()
        onStatus(.failed(error))
        guard let runID, retriesLeft > 0 else {
            self.runID = nil
            return
        }
        retriesLeft -= 1
        queue.asyncAfter(deadline: .now() + 0.5) { [weak self] in
            guard let self, self.runID == runID else { return }
            self.openListener()
        }
    }

    private func closeListener() {
        listener?.cancel()
        listener = nil
        for client in Array(clients.values) { close(client) }
        if let token {
            try? withDiscoveryDirectoryLock {
                guard let data = try? Data(contentsOf: discoveryURL),
                      let file = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                      file["token"] as? String == token else { return }
                try FileManager.default.removeItem(at: discoveryURL)
            }
        }
        token = nil
    }

    private func writeDiscovery(port: UInt16, token: String) throws {
        let folder = discoveryURL.deletingLastPathComponent()
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let data = try JSONEncoder().encode(StreamDeckProtocol.Discovery(
            protocolVersion: StreamDeckProtocol.version, port: port, token: token
        ))
        let temporary = folder.appendingPathComponent(".stream-deck-\(UUID().uuidString)")
        let fd = open(temporary.path, O_WRONLY | O_CREAT | O_EXCL, 0o600)
        guard fd >= 0 else { throw currentPOSIXError() }
        let handle = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
        defer { try? FileManager.default.removeItem(at: temporary) }
        guard fchmod(fd, 0o600) == 0 else { throw currentPOSIXError() }
        try handle.write(contentsOf: data)
        try handle.close()
        try withDiscoveryDirectoryLock {
            guard rename(temporary.path, discoveryURL.path) == 0 else { throw currentPOSIXError() }
        }
    }

    // Copies of the app serialize replacement and token-checked removal.
    private func withDiscoveryDirectoryLock(_ body: () throws -> Void) throws {
        let fd = open(discoveryURL.deletingLastPathComponent().path, O_RDONLY | O_DIRECTORY)
        guard fd >= 0 else { throw currentPOSIXError() }
        defer { _ = Darwin.close(fd) }
        while flock(fd, LOCK_EX) != 0 {
            guard errno == EINTR else { throw currentPOSIXError() }
        }
        try body()
    }

    private func currentPOSIXError() -> POSIXError {
        POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO)
    }

    private final class Client: @unchecked Sendable {
        let id = UUID()
        let connection: NWConnection
        let timer: DispatchSourceTimer
        var deadline = DispatchTime.distantFuture
        var input = Data()
        var authenticated = false
        var receiving = false
        var endOfInput = false
        var sending = false
        var waitingForCommand = false
        var pendingCommands: Set<UUID> = []
        var results: [Data] = []
        var lastState: StreamDeckProtocol.State?

        init(connection: NWConnection, queue: DispatchQueue) {
            self.connection = connection
            timer = DispatchSource.makeTimerSource(queue: queue)
        }

        func setDeadline(_ deadline: DispatchTime) {
            self.deadline = deadline
            timer.schedule(deadline: deadline)
        }
    }

    private func accept(_ connection: NWConnection) {
        guard case .hostPort(.ipv4(let address), _) = connection.endpoint, address == Self.loopback,
              clients.count < Self.clientLimit else {
            connection.cancel()
            return
        }
        let client = Client(connection: connection, queue: queue)
        clients[client.id] = client
        client.timer.setEventHandler { [weak self, weak client] in
            guard let client, DispatchTime.now() >= client.deadline else { return }
            self?.close(client)
        }
        client.setDeadline(.now() + helloTimeout)
        client.timer.activate()
        connection.stateUpdateHandler = { [weak self, weak client] status in
            guard let self, let client else { return }
            switch status {
            case .ready: self.advance(client)
            case .failed, .cancelled: self.close(client)
            default: break
            }
        }
        connection.start(queue: queue)
    }

    private func close(_ client: Client) {
        guard clients.removeValue(forKey: client.id) != nil else { return }
        client.timer.cancel()
        client.connection.cancel()
    }

    private func advance(_ client: Client) {
        guard clients[client.id] != nil, !client.sending, let token else { return }
        if !client.results.isEmpty {
            send(client.results.removeFirst(), to: client)
            return
        }
        guard !client.waitingForCommand else { return }
        if client.authenticated, client.lastState != state {
            sendState(to: client)
            return
        }

        while let newline = client.input.firstIndex(of: 0x0A) {
            guard client.pendingCommands.count < Self.pendingCommandLimit else { return }
            let line = Data(client.input[..<newline])
            client.input.removeSubrange(...newline)
            switch StreamDeckProtocol.parse(line, token: token, authenticated: client.authenticated) {
            case .hello:
                client.authenticated = true
                sendState(to: client)
            case .command(let request, let command):
                // Only screenshots wait for files. Keep the other commands in order.
                if case .screenshot = command {
                    handleCommand(client, request: request, command: command)
                    continue
                }
                client.waitingForCommand = true
                handleCommand(client, request: request, command: command)
            case .result(let request, let outcome):
                send(StreamDeckProtocol.resultLine(request: request, outcome: outcome), to: client)
            case .ignored:
                continue
            case .refused(let refusal):
                refuse(client, refusal)
            }
            return
        }

        if client.input.count > StreamDeckProtocol.lineLimit || (client.endOfInput && !client.input.isEmpty) {
            refuse(client, .badMessage)
        } else if client.endOfInput {
            if client.pendingCommands.isEmpty { close(client) }
        } else if !client.receiving {
            receive(client)
        }
    }

    private func receive(_ client: Client) {
        client.receiving = true
        client.connection.receive(minimumIncompleteLength: 1, maximumLength: StreamDeckProtocol.lineLimit) {
            [weak self, weak client] data, _, complete, error in
            guard let self, let client, self.clients[client.id] != nil else { return }
            guard error == nil else { self.close(client); return }
            guard client.authenticated || DispatchTime.now() < client.deadline else { self.close(client); return }
            client.receiving = false
            if let data { client.input.append(data) }
            client.endOfInput = complete
            self.advance(client)
        }
    }

    private func handleCommand(_ client: Client, request: Int32, command: StreamDeckProtocol.Command) {
        let commandID = UUID()
        client.pendingCommands.insert(commandID)
        onCommand(command) { [weak self, weak client] outcome in
            guard let self else { return }
            self.queue.async {
                guard let client, self.clients[client.id] != nil,
                      client.pendingCommands.remove(commandID) != nil else { return }
                switch command {
                case .switchScene, .standby, .record: client.waitingForCommand = false
                case .screenshot: break
                }
                client.results.append(StreamDeckProtocol.resultLine(request: request, outcome: outcome))
                self.advance(client)
            }
        }
    }

    private func sendState(to client: Client) {
        client.lastState = state
        send(stateLine, to: client)
    }

    private func refuse(_ client: Client, _ refusal: StreamDeckProtocol.Refusal) {
        send(StreamDeckProtocol.refusalLine(refusal), to: client, closeAfter: true)
    }

    private func send(_ data: Data, to client: Client, closeAfter: Bool = false) {
        // One write at a time. advance reads the latest state when the write finishes.
        client.sending = true
        client.setDeadline(.now() + Self.writeTimeout)
        client.connection.send(
            content: data, contentContext: closeAfter ? .finalMessage : .defaultMessage,
            completion: .contentProcessed { [weak self, weak client] error in
                guard let self, let client, self.clients[client.id] != nil else { return }
                if closeAfter || error != nil {
                    self.close(client)
                    return
                }
                client.sending = false
                client.setDeadline(.distantFuture)
                self.advance(client)
            }
        )
    }
}

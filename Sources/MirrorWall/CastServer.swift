import CryptoKit
import Foundation
import MirrorCore
import Network
import SystemConfiguration

/// A slot's block on phone-requested pairing, shared by its successive Cast servers.
final class RequestPairingCooldown {
    private let lock = NSLock()
    private var blockedUntil: DispatchTime?

    var isBlocked: Bool {
        lock.withLock { blockedUntil.map { $0 > .now() } ?? false }
    }

    func block() {
        lock.withLock { blockedUntil = .now() + .seconds(300) }
    }
}

/// Listens on a slot's cast port for Android phones running the Mirror Wall Cast app, and
/// advertises the slot on the network (`_mirrorwall._tcp`) under its name so the app can list it.
///
/// Everything here runs on the server's own queue; callbacks arrive there too.
final class CastServer {
    let port: UInt16
    private let name: String
    private let signingKey: () -> P256.Signing.PrivateKey
    private let loopbackOnly: Bool
    private let strictPairingDeadline: Bool
    /// Set before starting. Called on the main queue with the bound port.
    var onReady: ((UInt16) -> Void)?
    private let queue: DispatchQueue
    private let requestPairingCooldown: RequestPairingCooldown
    private var listener: NWListener?
    private var addressMonitor: SCDynamicStore?
    private static let listenRetryLimit = 4
    private var listenRetriesLeft = 0
    private var listenRetry: DispatchWorkItem?
    private var listenFailure: DispatchWorkItem?
    private var connections: [CastConnection] = []
    private let onConnection: (CastConnection) -> Void
    private var advertised = true
    /// Set before starting. Called on the main queue if the listener runs out of retries.
    var onListenFailed: (() -> Void)?

    /// Whether the slot is listed on the network. A listing withdrawn while a phone is connected
    /// doesn't affect that phone, which already has the address. Safe from any queue.
    func setAdvertised(_ on: Bool) {
        queue.async { [self] in
            guard on != advertised else { return }
            advertised = on
            listener?.service = on ? service : nil
        }
    }

    private var service: NWListener.Service {
        let record = loopbackOnly ? NWTXTRecord([CastProtocol.ipsTXTKey: "127.0.0.1"]) : Self.addressRecord()
        return NWListener.Service(name: name, type: CastProtocol.serviceType, txtRecord: record)
    }

    private static func addressRecord() -> NWTXTRecord {
        NWTXTRecord([CastProtocol.ipsTXTKey: CastDiscovery.addressesTXTValue(ComputerAddress.ipv4())])
    }

    private func monitorAddresses(for listener: NWListener) {
        guard !loopbackOnly else { return }
        // Watch interface state so a DHCP change can refresh the listing even if the route is the same.
        var context = SCDynamicStoreContext(
            version: 0, info: Unmanaged.passUnretained(listener).toOpaque(),
            retain: {
                _ = Unmanaged<NWListener>.fromOpaque($0).retain()
                return $0
            },
            release: { Unmanaged<NWListener>.fromOpaque($0).release() },
            copyDescription: nil
        )
        guard let store = SCDynamicStoreCreate(nil, "Mirror Wall Cast" as CFString, { _, _, info in
            guard let info else { return }
            let listener = Unmanaged<NWListener>.fromOpaque(info).takeUnretainedValue()
            guard var service = listener.service else { return }
            let record = CastServer.addressRecord()
            guard service.txtRecordObject != record else { return }
            service.txtRecordObject = record
            listener.service = service
        }, &context) else { return }
        let patterns = ["State:/Network/Interface/en[^/]+/(IPv4|Link)$"] as CFArray
        guard SCDynamicStoreSetNotificationKeys(store, nil, patterns),
              SCDynamicStoreSetDispatchQueue(store, queue) else { return }
        addressMonitor = store
    }

    /// Port zero lets the OS choose an available port.
    init(port: UInt16, name: String, requestPairingCooldown: RequestPairingCooldown,
         signingKey: @escaping () -> P256.Signing.PrivateKey, loopbackOnly: Bool = false,
         strictPairingDeadline: Bool = false,
         onConnection: @escaping (CastConnection) -> Void) {
        self.port = port
        self.name = name
        self.requestPairingCooldown = requestPairingCooldown
        self.signingKey = signingKey
        self.loopbackOnly = loopbackOnly
        self.strictPairingDeadline = strictPairingDeadline
        self.onConnection = onConnection
        queue = DispatchQueue(label: "Mirror Wall cast \(port)", qos: .userInteractive)
    }

    func start() throws {
        try queue.sync { try openListener(retriesLeft: Self.listenRetryLimit) }
    }

    private func openListener(retriesLeft: Int) throws {
        let parameters = NWParameters.tcp
        parameters.allowLocalEndpointReuse = true
        if let options = parameters.defaultProtocolStack.transportProtocol as? NWProtocolTCP.Options {
            options.noDelay = true
        }
        let endpointPort = port == 0 ? .any : NWEndpoint.Port(rawValue: port)!
        if loopbackOnly {
            parameters.requiredInterfaceType = .loopback
            parameters.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: endpointPort)
        }
        let listener = try NWListener(using: parameters, on: endpointPort)
        listener.newConnectionHandler = { [weak self, weak listener] connection in
            guard let self, let listener, self.listener === listener else {
                connection.cancel()
                return
            }
            self.accept(connection)
        }
        listener.stateUpdateHandler = { [weak self, weak listener] state in
            guard let self, let listener, self.listener === listener else { return }
            switch state {
            case .ready:
                // A later failure gets a fresh set of retries once the port has opened.
                self.listenRetriesLeft = Self.listenRetryLimit
                if let port = listener.port?.rawValue, let onReady = self.onReady {
                    DispatchQueue.main.async { onReady(port) }
                }
            case .failed:
                self.closeListener()
                self.retryListening(retriesLeft: self.listenRetriesLeft)
            default: break
            }
        }
        monitorAddresses(for: listener)
        listener.service = advertised ? service : nil
        self.listener = listener
        listenRetriesLeft = retriesLeft
        listener.start(queue: queue)
    }

    private func retryListening(retriesLeft: Int) {
        guard retriesLeft > 0 else {
            let failure = DispatchWorkItem { [weak self] in self?.onListenFailed?() }
            listenFailure = failure
            DispatchQueue.main.async(execute: failure)
            return
        }
        // Canceling a listener can take a moment to free the port, even on the same slot.
        let retry = DispatchWorkItem { [weak self] in
            guard let self else { return }
            self.listenRetry = nil
            do {
                try self.openListener(retriesLeft: retriesLeft - 1)
            } catch {
                self.retryListening(retriesLeft: retriesLeft - 1)
            }
        }
        listenRetry = retry
        queue.asyncAfter(deadline: .now() + 0.5, execute: retry)
    }

    private func closeListener() {
        if let addressMonitor { SCDynamicStoreSetDispatchQueue(addressMonitor, nil) }
        addressMonitor = nil
        listener?.cancel()
        listener = nil
    }

    /// Stops listening and drops any phone that's connected.
    func stop() {
        queue.sync {
            listenRetry?.cancel()
            listenRetry = nil
            listenFailure?.cancel()
            listenFailure = nil
            closeListener()
            for connection in connections { connection.close() }
            connections = []
        }
    }

    /// A slot shows one phone; a few more may be saying hello or being turned away at once, but
    /// past this many, more connections are dropped unanswered (something on the network flooding
    /// the port, not phones).
    static let connectionLimit = 8

    private func accept(_ nwConnection: NWConnection) {
        guard connections.count < Self.connectionLimit else {
            nwConnection.cancel()
            return
        }
        let connection = CastConnection(nwConnection, queue: queue, requestPairingCooldown: requestPairingCooldown,
                                        signingKey: signingKey, strictPairingDeadline: strictPairingDeadline)
        connections.append(connection)
        connection.onEnded = { [weak self, weak connection] in
            self?.connections.removeAll { $0 === connection }
        }
        onConnection(connection)
        connection.start()
    }
}

/// How a phone's connection turned out once it said hello.
enum CastAuthentication: Equatable {
    /// As before pairing existed: the connection isn't encrypted, and the phone is who it says.
    case plain
    /// Encrypted, with a phone that proved it holds the key it was paired with (just now, if
    /// `newlyPaired`).
    case secure(phoneKey: String, newlyPaired: Bool)
}

/// One phone's connection. Set the callbacks before it starts; they run on the server's queue.
///
/// Once the slot has the phone's hello it calls `authenticate`, which either leaves the connection
/// as it always was (plain) or runs the secure handshake first, pairing the phone if it's new
/// ("Pairing and encryption" in docs/mirror-wall-cast.md). After a secure handshake every message
/// both ways is sealed; `onMessage` and `send` see them unsealed either way.
final class CastConnection {
    private let connection: NWConnection
    private let queue: DispatchQueue
    private let requestPairingCooldown: RequestPairingCooldown
    private let signingKey: () -> P256.Signing.PrivateKey
    private let strictPairingDeadline: Bool
    private let reader = CastReader(payloadLimit: 64 << 10)
    private var ended = false

    /// Each message from the phone.
    var onMessage: ((CastMessage) -> Void)?
    /// Once, when the connection ends for any reason.
    var onClose: (() -> Void)?
    fileprivate var onEnded: (() -> Void)?

    /// The phone's address, for the log.
    var remoteDescription: String { "\(connection.endpoint)" }

    /// Set (on the queue) once the slot has taken this phone; its video is ignored until then.
    private(set) var isAccepted = false

    /// A phone pairs within this long of saying hello, or the connection ends.
    static let pairingTimeLimit: TimeInterval = 150
    /// A phone says hello within this long of connecting (the app does at once), or the connection
    /// ends, so a connection that never speaks doesn't hold a place for good.
    static let helloTimeLimit: TimeInterval = 10

    /// The secure handshake under way (queue only).
    private var handshake: Handshake?
    private var pairingDeadline: DispatchTime?
    private var pairingTimer: DispatchSourceTimer?
    /// Set once a secure handshake is done: every message both ways is sealed from then on.
    private var sealer: CastChannel?
    private var opener: CastChannel?
    private var saidHello = false
    /// Set once the phone is being turned away: nothing more from it counts.
    private var refusing = false

    private struct Handshake {
        var computerKey: [UInt8]
        var phoneKey: [UInt8]
        var phoneKeyText: String
        var phoneEphemeral: [UInt8]
        var ephemeral: P256.KeyAgreement.PrivateKey
        var transcript2: [UInt8]
        var completion: (CastAuthentication) -> Void
        /// Shows the pairing code on the Mac (main queue), and nil hides it again.
        var showCode: (Int?) -> Void
        var requestOnlyPairing: Bool
        /// The code being checked, while pairing.
        var code: Int?
        var round = 0
        var phoneCommitment: [UInt8]?
        var nonce: [UInt8]?
        var newlyPaired = false
    }

    fileprivate init(_ connection: NWConnection, queue: DispatchQueue, requestPairingCooldown: RequestPairingCooldown,
                     signingKey: @escaping () -> P256.Signing.PrivateKey, strictPairingDeadline: Bool) {
        self.connection = connection
        self.queue = queue
        self.requestPairingCooldown = requestPairingCooldown
        self.signingKey = signingKey
        self.strictPairingDeadline = strictPairingDeadline
    }

    fileprivate func start() {
        connection.stateUpdateHandler = { [weak self] state in
            switch state {
            case .failed, .cancelled: self?.end()
            default: break
            }
        }
        connection.start(queue: queue)
        receive()
        queue.asyncAfter(deadline: .now() + Self.helloTimeLimit) { [weak self] in
            guard let self, !self.ended, !self.saidHello else { return }
            self.close()
        }
    }

    /// Applies the decision for the phone's hello, running the handshake and pairing as needed.
    /// `completion` runs on the main queue once the slot can welcome the
    /// phone; it never runs if the phone is turned away or leaves. While pairing, `showCode` gets
    /// the code to show (main queue), then nil when pairing is over either way. `computerName` is
    /// what the phone calls this Mac while pairing and in its list. Safe from any queue.
    func authenticate(_ hello: CastHello, decision: CastSecurity.ConnectionDecision, requirePairing: Bool,
                      slotName: String, computerName: String, showCode: @escaping (Int?) -> Void,
                      completion: @escaping (CastAuthentication) -> Void) {
        queue.async { [self] in
            guard !ended, !refusing else { return }
            defer { reader.discardHelloPayload() }
            let done = { (result: CastAuthentication) in DispatchQueue.main.async { completion(result) } }
            let paired: Bool
            switch decision {
            case .plain:
                done(.plain)
                return
            case .pairingRequired:
                refuseNow("\(slotName) only takes Android phones paired with it. Update Mirror Wall Cast on this phone, then connect again to pair it.")
                return
            case .pairedPhoneRequiresEncryption:
                refuseNow("This phone is paired, so it only connects encrypted. Update Mirror Wall Cast, or forget the phone in Mirror Wall's Settings and try again.")
                return
            case .secure(let alreadyPaired):
                paired = alreadyPaired
            }
            let requestOnlyPairing = !requirePairing && !paired
            if requestOnlyPairing, requestPairingCooldown.isBlocked {
                refuseNow("Pairing was just cancelled on this computer. Try again in a few minutes.")
                return
            }
            guard let offer = hello.secure,
                  let phoneKey = Data(base64Encoded: offer.key).map({ [UInt8]($0) }), (try? CastSecurity.signingKey(phoneKey)) != nil,
                  let phoneEphemeral = Data(base64Encoded: offer.ephemeral).map({ [UInt8]($0) }), (try? CastSecurity.signingKey(phoneEphemeral)) != nil,
                  let helloPayload = reader.helloPayload else {
                close()
                return
            }
            let ephemeral = P256.KeyAgreement.PrivateKey()
            let ephemeralPublic = Array(ephemeral.publicKey.x963Representation)
            let signingKey = signingKey()
            let computerKey = Array(signingKey.publicKey.x963Representation)
            let transcript1 = CastSecurity.transcript1(hello: helloPayload, computerKey: computerKey, computerEphemeral: ephemeralPublic)
            guard let signature = try? CastSecurity.sign(signingKey, transcript1) else {
                close()
                return
            }
            handshake = Handshake(
                computerKey: computerKey,
                phoneKey: phoneKey,
                phoneKeyText: offer.key,
                phoneEphemeral: phoneEphemeral,
                ephemeral: ephemeral,
                transcript2: CastSecurity.transcript2(transcript1, computerSignature: signature),
                completion: done,
                showCode: { code in DispatchQueue.main.async { showCode(code) } },
                requestOnlyPairing: requestOnlyPairing
            )
            transmit(.secure(CastSecure(
                key: Data(computerKey).base64EncodedString(),
                ephemeral: Data(ephemeralPublic).base64EncodedString(),
                signature: Data(signature).base64EncodedString(),
                paired: paired,
                computer: computerName
            )))
            if !paired {
                let code = CastSecurity.newCode()
                handshake?.code = code
                handshake?.showCode(code)
            }
            startPairingTimer()
        }
    }

    private func startPairingTimer() {
        let deadline = DispatchTime.now() + Self.pairingTimeLimit
        if strictPairingDeadline {
            // Dispatch may coalesce a delayed work item by several seconds at this interval.
            let timer = DispatchSource.makeTimerSource(flags: .strict, queue: queue)
            timer.schedule(deadline: deadline)
            timer.setEventHandler { [weak self] in self?.pairingTimedOut() }
            pairingDeadline = deadline
            pairingTimer = timer
            timer.resume()
        } else {
            queue.asyncAfter(deadline: deadline) { [weak self] in self?.pairingTimedOut() }
        }
    }

    private func pairingTimedOut() {
        guard !ended, let handshake else { return }
        if handshake.requestOnlyPairing { requestPairingCooldown.block() }
        refuseNow("Pairing took too long. Connect again to get a new code.")
    }

    private func clearHandshake() {
        hidePairingCode()
        handshake = nil
        pairingTimer?.cancel()
        pairingTimer = nil
        pairingDeadline = nil
    }

    /// On the main queue, gives up a finished check or replaces a phone that still has a code.
    func makeWayForNewcomer(canReplacePairing: Bool) -> Bool {
        queue.sync {
            if ended || refusing { return true }
            guard canReplacePairing, handshake?.code != nil else { return false }
            refuseNow("Another phone took this slot. Connect again to pair.")
            return true
        }
    }

    /// The person closed the pairing window. Safe from any queue.
    func cancelPairing() {
        queue.async { [self] in
            guard !ended, handshake?.code != nil else { return }
            requestPairingCooldown.block()
            refuseNow("Pairing was cancelled on the computer.")
        }
    }

    /// Tells the phone it has the slot. Safe from any queue.
    func accept(_ welcome: CastWelcome) {
        queue.async { [self] in
            guard !ended, !refusing else { return }
            reader.payloadLimit = CastReader.maxPayload
            isAccepted = true
            transmit(.welcome(welcome))
        }
    }

    /// Turns the phone away with a reason it shows, then hangs up. Safe from any queue.
    func refuse(_ reason: String) {
        queue.async { [self] in
            guard !ended else { return }
            refuseNow(reason)
        }
    }

    private func refuseNow(_ reason: String) {
        guard !refusing else { return }
        refusing = true
        clearHandshake()
        connection.send(content: Data(wrap(.busy(CastBusy(reason: reason)))), completion: .contentProcessed { [weak self] _ in
            self?.close()
        })
    }

    /// Hangs up and drains the active message callback. Call from outside the server queue.
    func hangUp() {
        queue.sync { close() }
    }

    /// Hangs up. Call on the queue.
    func close() {
        connection.cancel()
        end()
    }

    /// Sends a message to the phone. Safe from any queue.
    func send(_ message: CastMessage) {
        queue.async { [self] in
            guard !ended, !refusing else { return }
            transmit(message)
        }
    }

    private func transmit(_ message: CastMessage) {
        connection.send(content: Data(wrap(message)), completion: .contentProcessed { _ in })
    }

    /// The message as it goes on the wire: sealed once the connection is secure.
    private func wrap(_ message: CastMessage) -> [UInt8] {
        let bytes = message.encoded()
        guard let sealer else { return bytes }
        guard let box = try? sealer.seal(bytes) else { return [] }
        return CastMessage.computerSealed(box).encoded()
    }

    private func receive() {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 1 << 20) { [weak self] data, _, isComplete, error in
            guard let self, !self.ended else { return }
            if let data, !data.isEmpty {
                do {
                    for message in try self.reader.push(Array(data)) {
                        try self.handle(message)
                        if self.ended { return }
                    }
                } catch {
                    self.close()
                    return
                }
            }
            if isComplete || error != nil {
                self.close()
            } else {
                self.receive()
            }
        }
    }

    private struct Refused: Error {}

    private func handle(_ message: CastMessage) throws {
        if refusing { return }
        if let opener {
            // Secure: only sealed messages, each opening to one message of a kind the phone sends.
            guard case .sealed(let box) = message,
                  let inner = try CastReader.decodeMessage(try opener.open(box)) else {
                if case .sealed = message { return } // a newer message type, sealed: skipped
                throw Refused()
            }
            switch inner {
            case .sealed, .proof, .pairCommit, .pairReveal, .hello: throw Refused()
            default: onMessage?(inner)
            }
        } else if handshake != nil {
            try continueHandshake(message)
        } else {
            if case .hello = message {
                // Only one: a secure connection's handshake covers that hello.
                if saidHello { throw Refused() }
                saidHello = true
            }
            onMessage?(message)
        }
    }

    private func continueHandshake(_ message: CastMessage) throws {
        guard var step = handshake else { return }
        if let pairingDeadline, DispatchTime.now() >= pairingDeadline {
            pairingTimedOut()
            return
        }
        switch message {
        case .pairCommit(let round, let commitment) where step.code != nil && round == step.round && step.phoneCommitment == nil:
            let nonce = CastSecurity.newNonce()
            step.phoneCommitment = commitment
            step.nonce = nonce
            handshake = step
            transmit(.computerPairCommit(round: round, commitment: CastSecurity.commitment(
                fromPhone: false, nonce: nonce, phoneKey: step.phoneKey, computerKey: step.computerKey,
                round: round, bit: CastSecurity.codeBit(step.code!, round: round)
            )))
        case .pairReveal(let round, let phoneNonce) where step.code != nil && round == step.round && step.phoneCommitment != nil:
            let expected = CastSecurity.commitment(
                fromPhone: true, nonce: phoneNonce, phoneKey: step.phoneKey, computerKey: step.computerKey,
                round: round, bit: CastSecurity.codeBit(step.code!, round: round)
            )
            guard sameBytes(expected, step.phoneCommitment!) else {
                refuseNow("That code doesn't match the one on the computer. Connect again to get a new code.")
                return
            }
            transmit(.computerPairReveal(round: round, nonce: step.nonce!))
            step.round += 1
            step.phoneCommitment = nil
            step.nonce = nil
            if step.round == CastSecurity.codeRounds {
                step.code = nil
                step.newlyPaired = true
                step.showCode(nil)
            }
            handshake = step
        case .proof(let signature) where step.code == nil:
            guard CastSecurity.verify(key: step.phoneKey, signature: signature, data: step.transcript2),
                  let shared = try? CastSecurity.sharedSecret(step.ephemeral, other: step.phoneEphemeral) else {
                refuseNow("This phone couldn't prove who it is. Forget it on the computer and pair it again.")
                return
            }
            let keys = CastSecurity.sessionKeys(sharedSecret: shared, transcript2: step.transcript2)
            sealer = CastChannel(key: keys.computerToPhone)
            opener = CastChannel(key: keys.phoneToComputer)
            clearHandshake()
            step.completion(.secure(phoneKey: step.phoneKeyText, newlyPaired: step.newlyPaired))
        default:
            // Anything else (a bye, a message out of turn) ends it.
            throw Refused()
        }
    }

    /// Compares without stopping at the first difference.
    private func sameBytes(_ a: [UInt8], _ b: [UInt8]) -> Bool {
        guard a.count == b.count else { return false }
        return zip(a, b).reduce(UInt8(0)) { $0 | ($1.0 ^ $1.1) } == 0
    }

    private func hidePairingCode() {
        if handshake?.code != nil { handshake?.showCode(nil) }
    }

    private func end() {
        guard !ended else { return }
        ended = true
        reader.discardHelloPayload()
        clearHandshake()
        onClose?()
        onEnded?()
        onMessage = nil
        onClose = nil
    }
}

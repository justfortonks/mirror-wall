import Darwin
import Foundation
import MirrorCore

/// Streams uxplay's terminal output in memory and keeps the supervisor's lifeline open.
final class LiteReceiverProcess {
    private let process = Process()
    private let lifeline = Pipe()
    private var reader: DispatchSourceRead?

    init(executable: URL, arguments: [String], runFolder: URL,
         onLine: @escaping (String) -> Void, onExit: @escaping (Int32, TimeInterval) -> Void) throws {
        var master: Int32 = -1
        var slave: Int32 = -1
        guard openpty(&master, &slave, nil, nil, nil) == 0 else { throw litePOSIXError() }
        let terminal = FileHandle(fileDescriptor: slave, closeOnDealloc: true)
        guard fcntl(master, F_SETFD, FD_CLOEXEC) == 0,
              fcntl(lifeline.fileHandleForWriting.fileDescriptor, F_SETFD, FD_CLOEXEC) == 0 else {
            let error = litePOSIXError()
            close(master)
            throw error
        }
        process.standardInput = lifeline
        process.standardOutput = terminal
        process.standardError = terminal
        process.executableURL = Bundle.main.executableURL
        process.currentDirectoryURL = runFolder
        process.arguments = [LiteReceiverSupervisor.flag, executable.path] + arguments
        process.environment = Self.environment(executable: executable, runFolder: runFolder)
        let startedAt = ProcessInfo.processInfo.systemUptime
        process.terminationHandler = { process in
            let status = process.terminationStatus
            let runtime = ProcessInfo.processInfo.systemUptime - startedAt
            DispatchQueue.main.async { onExit(status, runtime) }
        }
        do {
            try process.run()
        } catch {
            close(master)
            throw error
        }
        try? terminal.close()
        try? lifeline.fileHandleForReading.close()
        readLines(from: master, onLine: onLine)
    }

    private static func environment(executable: URL, runFolder: URL) -> [String: String] {
        let registry = runFolder.appendingPathComponent("gstreamer-registry.bin").path
        var inherited = ProcessInfo.processInfo.environment
        // Prefer this empty configuration over a user's uxplayrc, which can enable logging,
        // registration, plugin settings or extra protocols. Keep library caches here as well.
        inherited["UXPLAYRC"] = "/dev/null"
        for key in ["HOME", "XDG_CONFIG_HOMEDIR", "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "XDG_DATA_HOME", "TMPDIR"] {
            inherited[key] = runFolder.path
        }
        inherited["GST_DEBUG_FILE"] = nil
        inherited["GST_DEBUG_DUMP_DOT_DIR"] = nil
        inherited["GST_REGISTRY"] = registry
        return PackagedReceiver.environment(
            forExecutableAt: executable.path, inheriting: inherited, registryPath: registry,
            fileExists: FileManager.default.fileExists(atPath:)
        ) ?? inherited
    }

    /// Closing the pipe tells the supervisor to stop and reap uxplay before returning.
    func stop() {
        try? lifeline.fileHandleForWriting.close()
        process.waitUntilExit()
        reader?.cancel()
    }

    deinit {
        try? lifeline.fileHandleForWriting.close()
        reader?.cancel()
    }

    private func readLines(from fd: Int32, onLine: @escaping (String) -> Void) {
        var pending = Data()
        let source = DispatchSource.makeReadSource(fileDescriptor: fd, queue: .global(qos: .utility))
        source.setEventHandler { [weak source] in
            var bytes = [UInt8](repeating: 0, count: 4096)
            let count = read(fd, &bytes, bytes.count)
            guard count > 0 else {
                if count == 0 || errno != EINTR { source?.cancel() }
                return
            }
            pending.append(contentsOf: bytes.prefix(count))
            guard let lastNewline = pending.lastIndex(of: 10) else {
                if pending.count > 65_536 { pending.removeAll() }
                return
            }
            let lines = String(decoding: pending[...lastNewline], as: UTF8.self)
                .replacingOccurrences(of: "\r", with: "").split(separator: "\n").map(String.init)
            pending.removeSubrange(...lastNewline)
            DispatchQueue.main.async { lines.forEach(onLine) }
        }
        source.setCancelHandler { close(fd) }
        reader = source
        source.resume()
    }
}

/// Runs in a separate process, before any AppKit setup. EOF on stdin also arrives if macOS
/// force-kills the app. A separate process group lets shutdown reach uxplay's helpers too.
enum LiteReceiverSupervisor {
    static let flag = "--supervise-lite-receiver"

    static func run(executable: String, arguments: [String]) -> Int32 {
        let lease = open(".", O_RDONLY | O_CLOEXEC)
        guard lease >= 0 else { return 1 }
        defer { close(lease) }
        guard flock(lease, LOCK_SH | LOCK_NB) == 0, !lifelineEnded(waiting: 0) else { return 1 }

        var child: pid_t = 0
        var actions: posix_spawn_file_actions_t?
        var attributes: posix_spawnattr_t?
        guard posix_spawn_file_actions_init(&actions) == 0 else { return 1 }
        defer { posix_spawn_file_actions_destroy(&actions) }
        guard posix_spawnattr_init(&attributes) == 0 else { return 1 }
        defer { posix_spawnattr_destroy(&attributes) }
        guard posix_spawn_file_actions_addopen(&actions, STDIN_FILENO, "/dev/null", O_RDONLY, 0) == 0,
              posix_spawnattr_setpgroup(&attributes, 0) == 0,
              posix_spawnattr_setflags(&attributes, Int16(POSIX_SPAWN_SETPGROUP)) == 0 else { return 1 }

        var argv = ([executable] + arguments).map { strdup($0) }
        defer { argv.forEach { free($0) } }
        guard argv.allSatisfy({ $0 != nil }) else { return 1 }
        argv.append(nil)
        var environment = ProcessInfo.processInfo.environment.map { strdup("\($0.key)=\($0.value)") }
        defer { environment.forEach { free($0) } }
        guard environment.allSatisfy({ $0 != nil }) else { return 1 }
        environment.append(nil)
        let result = argv.withUnsafeMutableBufferPointer { arguments in
            environment.withUnsafeMutableBufferPointer { env in
                posix_spawn(&child, executable, &actions, &attributes, arguments.baseAddress!, env.baseAddress!)
            }
        }
        guard result == 0 else { return 127 }

        var status: Int32 = 0
        while true {
            let ended = waitpid(child, &status, WNOHANG)
            if ended == child { return exitCode(status) }
            if ended < 0 && errno != EINTR { return 1 }
            if lifelineEnded(waiting: 100) { break }
        }
        kill(-child, SIGTERM)
        let deadline = ProcessInfo.processInfo.systemUptime + 1.5
        repeat {
            let ended = waitpid(child, &status, WNOHANG)
            if ended == child { return exitCode(status) }
            if ended < 0 && errno != EINTR { return 1 }
            usleep(50_000)
        } while ProcessInfo.processInfo.systemUptime < deadline

        kill(-child, SIGKILL)
        while waitpid(child, &status, 0) < 0 {
            if errno != EINTR { return 1 }
        }
        return exitCode(status)
    }

    private static func lifelineEnded(waiting milliseconds: Int32) -> Bool {
        var pipe = pollfd(fd: STDIN_FILENO, events: Int16(POLLIN), revents: 0)
        let result = poll(&pipe, 1, milliseconds)
        return result > 0 || (result < 0 && errno != EINTR)
    }

    private static func exitCode(_ status: Int32) -> Int32 {
        let signal = status & 0x7F
        return signal == 0 ? (status >> 8) & 0xFF : 128 + signal
    }
}

func litePOSIXError() -> POSIXError {
    POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO)
}

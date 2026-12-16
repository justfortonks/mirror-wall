import Darwin
import Foundation
import MirrorCore

/// A single instance per user's temp directory, and a private folder for each run.
final class LiteRun {
    static let bundleID = "com.justfortonks.mirrorwall.lite"
    static let bringForward = Notification.Name(bundleID + ".bringForward")
    private static let runPrefix = bundleID + ".run-"
    private let base = FileManager.default.temporaryDirectory
    private let lockURL: URL
    private var lockFD: Int32?
    private(set) var folder: URL?

    /// Returns nil if the app already has an instance.
    static func acquire() throws -> LiteRun? {
        let lockURL = FileManager.default.temporaryDirectory.appendingPathComponent(bundleID + ".lock")
        while true {
            let fd = open(lockURL.path, O_CREAT | O_RDWR | O_NOFOLLOW | O_CLOEXEC, 0o600)
            guard fd >= 0 else { throw litePOSIXError() }
            if flock(fd, LOCK_EX | LOCK_NB) != 0 {
                let error = litePOSIXError()
                close(fd)
                if error.code == .EWOULDBLOCK { return nil }
                if error.code == .EINTR { continue }
                throw error
            }
            // If the previous instance unlinked its lock just as we opened it, try the new
            // path instead. Two instances must never hold locks on different inodes.
            var opened = stat()
            var named = stat()
            if fstat(fd, &opened) == 0, lstat(lockURL.path, &named) == 0,
               opened.st_dev == named.st_dev, opened.st_ino == named.st_ino {
                return LiteRun(lockURL: lockURL, lockFD: fd)
            }
            close(fd)
        }
    }

    private init(lockURL: URL, lockFD: Int32) {
        self.lockURL = lockURL
        self.lockFD = lockFD
    }

    func prepareFolder() throws -> URL {
        if let folder { return folder }
        let oldFolders = try FileManager.default.contentsOfDirectory(at: base, includingPropertiesForKeys: nil)
        for old in oldFolders where old.lastPathComponent.hasPrefix(Self.runPrefix) {
            guard UUID(uuidString: String(old.lastPathComponent.dropFirst(Self.runPrefix.count))) != nil else { continue }
            try sweep(old)
        }
        let folder = base.appendingPathComponent(Self.runPrefix + UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: false,
                                                attributes: [.posixPermissions: 0o700])
        self.folder = folder
        return folder
    }

    private func sweep(_ folder: URL) throws {
        let fd = open(folder.path, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC)
        guard fd >= 0 else { return }
        defer { close(fd) }
        // A recently orphaned supervisor may still be giving its receiver time to exit.
        let deadline = ProcessInfo.processInfo.systemUptime + 2.5
        while flock(fd, LOCK_EX | LOCK_NB) != 0 {
            let error = litePOSIXError()
            guard error.code == .EWOULDBLOCK || error.code == .EINTR else { throw error }
            guard ProcessInfo.processInfo.systemUptime < deadline else { throw error }
            usleep(50_000)
        }
        try FileManager.default.removeItem(at: folder)
    }

    func closeRun() {
        guard let lockFD else { return }
        if let folder { try? FileManager.default.removeItem(at: folder) }
        folder = nil
        unlink(lockURL.path)
        close(lockFD)
        self.lockFD = nil
    }

    deinit { closeRun() }
}

enum LitePorts {
    /// Checks both protocols for each port uxplay can allocate, on IPv4 and IPv6.
    static func airPlayBase() -> UInt16? {
        LiteReceiver.airPlayBasePorts.first { base in
            (base...base + 2).allSatisfy { port in
                [AF_INET, AF_INET6].allSatisfy { family in
                    [SOCK_STREAM, SOCK_DGRAM].allSatisfy { type in
                        let fd = socket(family, type, 0)
                        if fd < 0 { return family == AF_INET6 && errno == EAFNOSUPPORT }
                        defer { close(fd) }
                        if family == AF_INET6 {
                            var onlyIPv6: Int32 = 1
                            setsockopt(fd, IPPROTO_IPV6, IPV6_V6ONLY, &onlyIPv6, socklen_t(MemoryLayout<Int32>.size))
                            var address = sockaddr_in6()
                            address.sin6_len = UInt8(MemoryLayout<sockaddr_in6>.size)
                            address.sin6_family = sa_family_t(AF_INET6)
                            address.sin6_port = port.bigEndian
                            return bindAddress(fd, &address)
                        }
                        return bindIPv4(fd, port: port, loopback: false)
                    }
                }
            }
        }
    }

    static func rtp() throws -> UInt16 {
        let fd = socket(AF_INET, SOCK_DGRAM, 0)
        guard fd >= 0 else { throw litePOSIXError() }
        defer { close(fd) }
        guard bindIPv4(fd, port: 0, loopback: true) else { throw litePOSIXError() }
        var address = sockaddr_in()
        var size = socklen_t(MemoryLayout<sockaddr_in>.size)
        let result = withUnsafeMutablePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { getsockname(fd, $0, &size) }
        }
        guard result == 0 else { throw litePOSIXError() }
        return UInt16(bigEndian: address.sin_port)
    }

    private static func bindIPv4(_ fd: Int32, port: UInt16, loopback: Bool) -> Bool {
        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = port.bigEndian
        if loopback { address.sin_addr.s_addr = inet_addr("127.0.0.1") }
        return bindAddress(fd, &address)
    }

    private static func bindAddress<T>(_ fd: Int32, _ address: inout T) -> Bool {
        withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                bind(fd, $0, socklen_t(MemoryLayout<T>.size)) == 0
            }
        }
    }
}

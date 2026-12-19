import Foundation

public enum MirrorWallStorage {
    public static var applicationSupportFolder: URL {
        let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support")
        return support.appendingPathComponent("Mirror Wall", isDirectory: true)
    }
}

/// The key and remembered phones that uxplay keeps for each Direct Connection slot.
public struct DirectConnectionPairing {
    public static let shared = DirectConnectionPairing(
        directory: MirrorWallStorage.applicationSupportFolder.appendingPathComponent("Direct Connection", isDirectory: true)
    )

    private let directory: URL

    public init(directory: URL) {
        self.directory = directory
    }

    public func keyFile(for slotID: Int) -> URL {
        directory.appendingPathComponent("slot-\(slotID).pem")
    }

    public func clientsFile(for slotID: Int) -> URL {
        directory.appendingPathComponent("slot-\(slotID).clients")
    }

    public func createDirectory() throws {
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
    }

    public func clearClients() throws {
        let files: [URL]
        do {
            files = try FileManager.default.contentsOfDirectory(at: directory, includingPropertiesForKeys: nil)
        } catch CocoaError.fileReadNoSuchFile {
            return
        }
        for file in files where file.lastPathComponent.hasPrefix("slot-") && file.pathExtension == "clients" {
            try removeClientsFile(file)
        }
    }

    public func clearClients(for slotID: Int) throws {
        try removeClientsFile(clientsFile(for: slotID))
    }

    private func removeClientsFile(_ file: URL) throws {
        do {
            guard try file.resourceValues(forKeys: [.isDirectoryKey]).isDirectory != true else { return }
            try FileManager.default.removeItem(at: file)
        } catch CocoaError.fileReadNoSuchFile {
        } catch CocoaError.fileNoSuchFile {
        }
    }
}

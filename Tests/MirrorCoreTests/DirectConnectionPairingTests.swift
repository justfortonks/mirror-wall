import XCTest
@testable import MirrorCore

final class DirectConnectionPairingTests: XCTestCase {
    private let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    private var pairing: DirectConnectionPairing { DirectConnectionPairing(directory: folder) }

    override func tearDown() {
        try? FileManager.default.removeItem(at: folder)
        super.tearDown()
    }

    func testFileNamesArePerSlot() {
        XCTAssertEqual(pairing.keyFile(for: 1).path, folder.appendingPathComponent("slot-1.pem").path)
        XCTAssertEqual(pairing.clientsFile(for: 1).path, folder.appendingPathComponent("slot-1.clients").path)
        XCTAssertEqual(pairing.keyFile(for: 12).path, folder.appendingPathComponent("slot-12.pem").path)
        XCTAssertEqual(pairing.clientsFile(for: 12).path, folder.appendingPathComponent("slot-12.clients").path)
    }

    func testCreatesPrivateDirectory() throws {
        try pairing.createDirectory()
        try pairing.createDirectory()
        let attributes = try FileManager.default.attributesOfItem(atPath: folder.path)
        XCTAssertEqual(attributes[.posixPermissions] as? Int, 0o700)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: folder.path), [])
    }

    func testDirectoryCreationFailsWhenAFileBlocksIt() throws {
        try Data().write(to: folder)
        XCTAssertThrowsError(try pairing.createDirectory())
    }

    func testClearingListsKeepsKeysAndUnrelatedFiles() throws {
        try pairing.clearClients()
        try pairing.createDirectory()
        for id in [1, 12] {
            try Data().write(to: pairing.keyFile(for: id))
            try Data().write(to: pairing.clientsFile(for: id))
        }
        try Data().write(to: folder.appendingPathComponent("other.clients"))

        try pairing.clearClients()

        let names = try FileManager.default.contentsOfDirectory(atPath: folder.path).sorted()
        XCTAssertEqual(names, ["other.clients", "slot-1.pem", "slot-12.pem"])
    }

    func testClearingOneListOnlyRemovesThatSlotsClients() throws {
        try pairing.clearClients(for: 1)
        try pairing.createDirectory()
        try Data().write(to: pairing.clientsFile(for: 1))
        try Data().write(to: pairing.clientsFile(for: 2))
        try Data().write(to: pairing.keyFile(for: 1))

        try pairing.clearClients(for: 1)
        try pairing.clearClients(for: 1)

        let names = try FileManager.default.contentsOfDirectory(atPath: folder.path).sorted()
        XCTAssertEqual(names, ["slot-1.pem", "slot-2.clients"])
    }
}

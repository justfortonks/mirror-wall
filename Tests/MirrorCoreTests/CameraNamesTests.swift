import XCTest
@testable import MirrorCore

final class CameraNamesTests: XCTestCase {
    private let front = "046d:085e:front"
    private let side = "046d:085e:side"

    func testNamesAreTrimmedAndBlankOrNilRemovesThem() {
        var names = CameraNames()
        names.rename("left", to: "  Front desk\n")
        names.rename("right", to: "Side desk")
        XCTAssertEqual(names.name(for: "left"), "Front desk")
        XCTAssertEqual(names.name(for: "right"), "Side desk")

        names.rename("left", to: " \n\t")
        names.rename("right", to: nil)
        XCTAssertNil(names.name(for: "left"))
        XCTAssertNil(names.name(for: "right"))
    }

    func testMigrationKeepsSavedNamesAndUsesTheStageThenScenesInOrder() {
        var names = CameraNames()
        names.rename("saved", to: "Already saved")
        var arrangement = StageArrangement(items: [
            camera("here", name: "  From the Stage "),
            camera("there"),
            camera("saved"),
            StageItem(kind: .window, key: "window", label: "Notes", name: "My notes"),
        ])
        var scenes = [
            SavedStageLayout(name: "First", arrangement: StageArrangement(items: [
                camera("here", name: "A different older name"),
                camera("there", name: "From the first scene"),
                camera("window"),
            ]), locked: true),
            SavedStageLayout(name: "Second", arrangement: StageArrangement(items: [
                camera("here"), camera("there", name: "From the second scene"), camera("saved", name: "Old saved name"),
            ])),
        ]

        names.migrate(arrangement: &arrangement, scenes: &scenes)

        XCTAssertEqual(names.name(for: "here"), "From the Stage")
        XCTAssertEqual(names.name(for: "there"), "From the first scene")
        XCTAssertEqual(names.name(for: "saved"), "Already saved")
        XCTAssertNil(names.name(for: "window"))
        XCTAssertEqual(arrangement.items.map(\.name), ["  From the Stage ", "From the first scene", "Already saved", "My notes"])
        XCTAssertEqual(scenes[0].arrangement.items.map(\.name), ["A different older name", "From the first scene", nil])
        XCTAssertEqual(scenes[1].arrangement.items.map(\.name), ["From the Stage", "From the second scene", "Old saved name"])
        XCTAssertTrue(scenes[0].isLocked)
    }

    func testACameraFollowsItsSerialToANewPort() {
        var names = CameraNames()
        names.rename("left", to: "Front", connected: [("left", front)])

        XCTAssertEqual(names.follow(connected: [("right", front)]), ["left": "right"])
        XCTAssertNil(names.name(for: "left"))
        XCTAssertEqual(names.name(for: "right"), "Front")
        XCTAssertTrue(names.follow(connected: [("right", front)]).isEmpty)
    }

    func testUnassignedCameraNamesStayOnItemsThroughMigrationAndRename() {
        let key = ScenePreset.unassignedSourcePrefix + UUID().uuidString
        var names = CameraNames()
        var arrangement = StageArrangement(items: [camera(key, name: "From file")])
        var scenes = [SavedStageLayout(name: "Locked", arrangement: .init(items: [camera(key)]), locked: true)]

        names.migrate(arrangement: &arrangement, scenes: &scenes)
        XCTAssertNil(names.name(for: key))
        XCTAssertEqual(arrangement.items[0].name, "From file")
        XCTAssertNil(scenes[0].arrangement.items[0].name)

        let renamed = names.rename(key, to: "  Later angle  ")
        arrangement.nameCamera(key, to: renamed)
        scenes[0].arrangement.nameCamera(key, to: renamed)
        XCTAssertEqual(arrangement.items[0].name, "Later angle")
        XCTAssertEqual(scenes[0].arrangement.items[0].name, "Later angle")
        XCTAssertEqual(names, CameraNames())
    }

    func testSwappingCamerasAlsoSwapsItemKeysOnce() {
        let connected: [CameraNames.ConnectedCamera] = [("left", front), ("right", side)]
        var names = CameraNames()
        names.rename("left", to: "Front", connected: connected)
        names.rename("right", to: "Side", connected: connected)
        var arrangement = StageArrangement(items: [
            camera("left", name: "Front"),
            camera("right", name: "Side"),
            StageItem(kind: .window, key: "left", label: "Notes"),
        ])
        let original = arrangement
        let moves = names.follow(connected: [("left", side), ("right", front)])
        names.apply(moves, to: &arrangement)

        XCTAssertEqual(moves, ["left": "right", "right": "left"])
        XCTAssertEqual(names.name(for: "left"), "Side")
        XCTAssertEqual(names.name(for: "right"), "Front")
        XCTAssertEqual(arrangement.items.map(\.key), ["right", "left", "left"])
        XCTAssertEqual(arrangement.items.map(\.name), original.items.map(\.name))
        XCTAssertEqual(arrangement.items.map(\.id), original.items.map(\.id))
    }

    func testAReplacementParksTheNamedCameraUntilItReturns() {
        var names = CameraNames()
        names.rename("left", to: "Front", connected: [("left", front)])
        let parked = "missing-camera:\(front)"
        var arrangement = StageArrangement(items: [camera("left", name: "Front")])

        XCTAssertTrue(names.follow(connected: []).isEmpty)
        let moves = names.follow(connected: [("left", side)])
        names.apply(moves, to: &arrangement)
        XCTAssertEqual(moves, ["left": parked])
        XCTAssertNil(names.name(for: "left"))
        XCTAssertEqual(arrangement.items[0].key, parked)
        XCTAssertEqual(arrangement.items[0].displayName, "Front")

        names.rename(parked, to: "Front desk", connected: [("left", side)])
        XCTAssertEqual(names.follow(connected: [("left", side), ("right", front)]), [parked: "right"])
        XCTAssertEqual(names.name(for: "right"), "Front desk")
    }

    func testDuplicateSerialsStayWithTheirPorts() {
        let duplicates: [CameraNames.ConnectedCamera] = [("left", front), ("right", front)]
        var names = CameraNames()
        names.rename("left", to: "Front", connected: [("left", front)])
        XCTAssertTrue(names.follow(connected: duplicates).isEmpty)
        XCTAssertFalse(names.hasIdentities)

        names.rename("right", to: "Side", connected: duplicates)
        XCTAssertFalse(names.hasIdentities)
        XCTAssertTrue(names.follow(connected: [("new port", front)]).isEmpty)
        XCTAssertEqual(names.name(for: "left"), "Front")
        XCTAssertEqual(names.name(for: "right"), "Side")
    }

    func testClearingAParkedNameStillLetsTheCameraReturnAfterReloading() throws {
        var names = CameraNames()
        names.rename("left", to: "Front", connected: [("left", front)])
        let parked = "missing-camera:\(front)"
        XCTAssertEqual(names.follow(connected: [("left", side)]), ["left": parked])
        names.rename(parked, to: " \n")
        XCTAssertNil(names.name(for: parked))

        let data = try JSONEncoder().encode(names)
        var loaded = try JSONDecoder().decode(CameraNames.self, from: data)
        XCTAssertEqual(loaded, names)
        XCTAssertTrue(loaded.hasIdentities)
        XCTAssertNil(loaded.name(for: parked))

        var arrangement = StageArrangement(items: [camera(parked)])
        let moves = loaded.follow(connected: [("right", front)])
        loaded.apply(moves, to: &arrangement)
        XCTAssertEqual(moves, [parked: "right"])
        XCTAssertEqual(arrangement.items[0].key, "right")
        XCTAssertNil(arrangement.items[0].name)
        XCTAssertEqual(loaded, CameraNames())
    }

    func testAParkedCameraWaitsUntilItsSerialIsUniqueAgain() {
        var names = CameraNames()
        names.rename("left", to: "Front", connected: [("left", front)])
        let parked = "missing-camera:\(front)"
        XCTAssertEqual(names.follow(connected: [("left", side)]), ["left": parked])

        XCTAssertTrue(names.follow(connected: [("right", front), ("new port", front)]).isEmpty)
        XCTAssertTrue(names.hasIdentities)
        XCTAssertEqual(names.name(for: parked), "Front")
        XCTAssertEqual(names.follow(connected: [("right", front)]), [parked: "right"])
        XCTAssertEqual(names.name(for: "right"), "Front")
    }

    func testANameWithoutASerialStaysAtItsPortUntilASerialFollowsThere() {
        var names = CameraNames()
        names.rename("right", to: "Port name", connected: [("right", nil)])
        XCTAssertFalse(names.hasIdentities)
        XCTAssertTrue(names.follow(connected: [("left", nil)]).isEmpty)
        XCTAssertEqual(names.name(for: "right"), "Port name")

        names.rename("left", to: "Front", connected: [("left", front)])
        XCTAssertTrue(names.follow(connected: [("left", nil)]).isEmpty)
        let moves = names.follow(connected: [("right", front)])
        XCTAssertEqual(moves, ["left": "right"])
        XCTAssertEqual(names.name(for: "right"), "Front")
        var arrangement = StageArrangement(items: [camera("left", name: "Front"), camera("right", name: "Port name")])
        names.apply(moves, to: &arrangement)
        XCTAssertEqual(arrangement.items.map(\.displayName), ["Front", "Front"])
        names.rename("right", to: nil)
        XCTAssertNil(names.name(for: "right"))
    }

    func testCodableRoundTripPreservesIdentityAndPortNames() throws {
        var names = CameraNames()
        names.rename("left", to: "Front", connected: [("left", front)])
        names.rename("right", to: "Side")

        let data = try JSONEncoder().encode(names)
        var loaded = try JSONDecoder().decode(CameraNames.self, from: data)
        XCTAssertEqual(loaded, names)
        XCTAssertEqual(loaded.follow(connected: [("new port", front)]), ["left": "new port"])
        XCTAssertEqual(loaded.name(for: "right"), "Side")
    }

    func testCameraNamesDoNotChangeTheArrangement() {
        let original = StageArrangement(items: [camera("left"), StageItem(kind: .window, key: "left", label: "Notes")])
        var renamed = original
        renamed.nameCamera("left", to: "Front")
        XCTAssertEqual(renamed.items.map(\.name), ["Front", nil])
        XCTAssertTrue(renamed.matchesIgnoringCameraNames(original))
        renamed.items[0].hidden = true
        XCTAssertFalse(renamed.matchesIgnoringCameraNames(original))
    }

    private func camera(_ key: String, name: String? = nil) -> StageItem {
        StageItem(kind: .camera, key: key, label: "USB Camera", name: name)
    }
}

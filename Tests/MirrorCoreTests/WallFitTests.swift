import XCTest
@testable import MirrorCore

final class WallFitTests: XCTestCase {
    func testFourPhonesInAWideWindowGoSideBySide() {
        // An 860 × 520 window less margins and toolbar: four portrait phones fit in one row.
        let fit = WallFit.best(count: 4, width: 828, height: 440)
        XCTAssertEqual(fit.columns, 4)
        XCTAssertEqual(fit.pictureHeight, 440 - 52, accuracy: 0.01)
    }

    func testFourPhonesInATallWindowUseTwoRows() {
        let fit = WallFit.best(count: 4, width: 500, height: 1400)
        XCTAssertEqual(fit.columns, 2)
    }

    func testOnePhoneFillsTheHeight() {
        let fit = WallFit.best(count: 1, width: 1000, height: 600)
        XCTAssertEqual(fit.columns, 1)
        XCTAssertEqual(fit.pictureHeight, 548, accuracy: 0.01)
    }

    func testManyPhonesInASmallWindowStopShrinking() {
        let fit = WallFit.best(count: 8, width: 300, height: 300)
        XCTAssertEqual(fit.pictureHeight, 160)
    }

    func testNothingToPlace() {
        XCTAssertEqual(WallFit.best(count: 0, width: 800, height: 600).columns, 1)
        XCTAssertEqual(WallFit.best(count: 3, width: 0, height: 600).columns, 1)
    }
}

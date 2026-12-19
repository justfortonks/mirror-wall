import XCTest
@testable import MirrorCore

final class CastDiscoveryTests: XCTestCase {
    func testTXTValueRoundTripsAsCommaSeparatedUTF8() {
        // Use the same value as the Android discovery test, with the address from the failed resolve.
        let value = CastDiscovery.addressesTXTValue([
            "169.254.112.159", "192.168.6.5", "10.0.0.7", "192.168.6.5",
            "fe80::1", "192.168.6.256", "192.168.06.5", "bad"
        ])
        XCTAssertEqual(value, "192.168.6.5,10.0.0.7")
        let decoded = String(decoding: value.utf8, as: UTF8.self)
        XCTAssertEqual(decoded.split(separator: ",").map(String.init), ["192.168.6.5", "10.0.0.7"])
    }

    func testTXTValueCapsTheLengthWithoutSplittingAnAddress() {
        let addresses = (100...130).map { "192.168.100.\($0)" }
        let value = CastDiscovery.addressesTXTValue(addresses)
        let decoded = value.split(separator: ",").map(String.init)
        XCTAssertLessThanOrEqual(value.utf8.count, CastDiscovery.maxTXTValueBytes)
        XCTAssertEqual(decoded, Array(addresses.prefix(12)))
        XCTAssertGreaterThan((value + "," + addresses[decoded.count]).utf8.count, CastDiscovery.maxTXTValueBytes)
    }

    func testTXTValueIsEmptyWithoutUsableAddresses() {
        XCTAssertEqual(CastDiscovery.addressesTXTValue([]), "")
        XCTAssertEqual(CastDiscovery.addressesTXTValue(["169.254.0.1", "fe80::1"]), "")
    }
}

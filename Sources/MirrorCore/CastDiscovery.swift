/// The IPv4 hints in a slot's Bonjour TXT record.
public enum CastDiscovery {
    // Leave room for the key and keep the whole record small.
    static let maxTXTValueBytes = 200

    public static func addressesTXTValue(_ addresses: [String]) -> String {
        var seen: Set<String> = []
        var value = ""
        for address in addresses {
            let octets = address.split(separator: ".", omittingEmptySubsequences: false)
            guard octets.count == 4, octets.allSatisfy({ octet in
                guard let number = UInt8(octet) else { return false }
                return String(number) == octet
            }), !address.hasPrefix("169.254."), seen.insert(address).inserted else { continue }
            let separator = value.isEmpty ? "" : ","
            guard value.utf8.count + separator.utf8.count + address.utf8.count <= maxTXTValueBytes else { break }
            value += separator + address
        }
        return value
    }
}

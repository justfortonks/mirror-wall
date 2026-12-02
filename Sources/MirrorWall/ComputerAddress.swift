import Darwin
import Foundation

/// The IPv4 addresses this Mac has on its network, for typing into Mirror Wall Cast's "connect by
/// address" box when an Android phone can't find a slot by itself.
enum ComputerAddress {
    /// Wi-Fi and Ethernet addresses. Skips loopback, link-local (169.254.x.x) and virtual
    /// interfaces such as the direct link to iPhones (awdl) and VPN tunnels.
    static func ipv4() -> [String] {
        var list: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&list) == 0, let first = list else { return [] }
        defer { freeifaddrs(list) }
        var found: [(interface: String, address: String)] = []
        var pointer: UnsafeMutablePointer<ifaddrs>? = first
        while let entry = pointer {
            defer { pointer = entry.pointee.ifa_next }
            let flags = Int32(entry.pointee.ifa_flags)
            guard flags & IFF_UP != 0, flags & IFF_LOOPBACK == 0,
                  let socket = entry.pointee.ifa_addr,
                  socket.pointee.sa_family == sa_family_t(AF_INET) else { continue }
            let interface = String(cString: entry.pointee.ifa_name)
            guard interface.hasPrefix("en") else { continue }
            var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
            guard getnameinfo(socket, socklen_t(socket.pointee.sa_len), &host, socklen_t(host.count), nil, 0, NI_NUMERICHOST) == 0 else { continue }
            let address = String(cString: host)
            if address.hasPrefix("169.254.") { continue }
            found.append((interface, address))
        }
        // en0 (usually Wi-Fi) first.
        return found.sorted { $0.interface.localizedStandardCompare($1.interface) == .orderedAscending }.map(\.address)
    }
}

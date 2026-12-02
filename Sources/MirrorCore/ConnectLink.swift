import Foundation

/// The link in the QR code a slot shows for Android phones: `mirrorwall://connect?host=…&host=…
/// &port=7450&name=…`. It only says where the slot is (the same thing as typing the address into
/// Mirror Wall Cast), with every address this computer has so the phone can pick the one it can
/// reach. See "QR code" in docs/mirror-wall-cast.md.
public enum ConnectLink {
    public static func url(hosts: [String], port: UInt16, name: String) -> String {
        var query = hosts.map { "host=" + encode($0) }
        query.append("port=\(port)")
        query.append("name=" + encode(name))
        return "mirrorwall://connect?" + query.joined(separator: "&")
    }

    private static func encode(_ text: String) -> String {
        // Everything except letters, digits and - . _ ~ is %-escaped (UTF-8), so names with spaces,
        // dots or "·" survive.
        text.addingPercentEncoding(withAllowedCharacters: CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~")) ?? ""
    }
}

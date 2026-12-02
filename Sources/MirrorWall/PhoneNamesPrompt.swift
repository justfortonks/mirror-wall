import AppKit
import MirrorCore

/// The one-time question, the first time a copy of Mirror Wall with phone-name lookups opens (a
/// fresh install, or an update from a copy without them): whether to look up the names of
/// iPhones newer than this copy knows. Lookups stay off until the answer is yes; Settings ›
/// General › Phone names changes it later.
@MainActor
enum PhoneNamesPrompt {
    static func askIfNeeded() {
        guard PhoneModelDirectory.needsToAsk() else { return }
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = "Look up the names of newer iPhones online?"
        alert.informativeText = """
            Mirror Wall shows each phone's model name, such as “iPhone 17e”. It knows the iPhones \
            that were out when this version was made.

            Turned on, when a newer iPhone or iPad connects, Mirror Wall asks a public device list \
            (AppleDB, api.appledb.dev) for its name, sending only the model code (such as \
            iPhone18,5), and remembers the answer.

            Left off, a newer phone shows its model code instead. You can change this any time in \
            Settings › General › Phone names.
            """
        alert.addButton(withTitle: "Turn On")
        alert.addButton(withTitle: "Leave Off")
        PhoneModelDirectory.record(answer: alert.runModal() == .alertFirstButtonReturn)
    }
}

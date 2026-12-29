import MirrorCore
import SwiftUI

/// Mirror Wall › Settings, in tabs by what the settings do: General (how Mirror Wall starts and
/// runs, alerts, updates), Wall & Stage (what the screens show), Phones (who can connect and
/// how) and Saving & OBS (where pictures go). Each section's note is one line, with the rest
/// behind "More about this…".
struct SettingsView: View {
    @EnvironmentObject private var store: SlotStore
    /// The Direct Connection PIN as typed, before it's four digits.
    @State private var directLinkPINText = ""
    @AppStorage(SlotStore.bounceKey) private var bounceOnDisconnect = true
    @AppStorage(SlotStore.menuBarIconKey) private var showsMenuBarIcon = true
    @AppStorage(SlotStore.hardwareDecodingKey) private var hardwareDecoding = true
    // Read so the rows update when a folder is chosen; SaveFolders reads the same keys.
    @AppStorage(SaveFolders.Kind.recordings.key) private var recordingsPath = ""
    @AppStorage(SaveFolders.Kind.screenshots.key) private var screenshotsPath = ""
    @AppStorage(Updater.channelKey) private var updateChannel = UpdateChannel.stable.rawValue
    @AppStorage(SlotStore.opensToStageKey) private var opensToStage = false
    @AppStorage(SlotStore.androidQRKey) private var showsAndroidQR = true
    @AppStorage(SlotStore.emptySlotsInWallKey) private var emptySlotsInWall = false
    @AppStorage(SlotStore.stagePhonesKey) private var stagePhones = SlotStore.StagePhones.none.rawValue
    @AppStorage(PhoneModelDirectory.enabledKey) private var looksUpPhoneModels = false
    /// Counts the names PhoneModelDirectory has looked up, so the phone list below redraws with them.
    @State private var phoneNamesRevision = 0

    var body: some View {
        TabView {
            general
                .tabItem { Label("General", systemImage: "gearshape") }
            wallAndStage
                .tabItem { Label("Wall & Stage", systemImage: "rectangle.grid.2x2") }
            phones
                .tabItem { Label("Phones", systemImage: "iphone") }
            savingAndOBS
                .tabItem { Label("Saving & OBS", systemImage: "tray.and.arrow.down") }
        }
        .frame(minWidth: 520, idealWidth: 560, minHeight: 480, idealHeight: 620)
        .onReceive(NotificationCenter.default.publisher(for: .phoneModelNamesChanged)) { _ in
            phoneNamesRevision += 1
        }
    }

    // MARK: - General: how Mirror Wall starts and runs

    private var general: some View {
        Form {
            Section {
                Toggle("Open to the Stage instead of the wall", isOn: $opensToStage)
                Toggle("Reopen slots' own windows", isOn: Binding(
                    get: { store.reopensOwnWindows },
                    set: { store.setReopensOwnWindows($0) }
                ))
            } header: {
                Text("When Mirror Wall starts")
            } footer: {
                SettingNote("Window › Show Wall brings the wall back after opening to the Stage.", more: "Opening to the Stage keeps the wall closed at launch, and clicking the Dock icon then brings back the Stage. Own windows that were open when Mirror Wall quit stay closed unless the second switch is on.")
            }

            Section {
                Toggle("Keep the Mac and its screen awake while a phone is mirroring", isOn: Binding(
                    get: { store.keepsMacAwake },
                    set: { store.setKeepsMacAwake($0) }
                ))
                Toggle("Show Mirror Wall in the menu bar", isOn: $showsMenuBarIcon)
            } header: {
                Text("While it's running")
            } footer: {
                SettingNote("Awake ends once no phone is mirroring or recording.", more: "Closing the lid or choosing Sleep still works. With the menu bar icon, closing the wall's window leaves Mirror Wall running, so phones keep mirroring to their own windows and OBS; quit from the icon's menu.")
            }

            Section {
                Toggle("Decode video on the GPU", isOn: $hardwareDecoding)
            } header: {
                Text("Video")
            } footer: {
                SettingNote("Applies to phones that connect from now on.", more: "Turn it off if a picture looks wrong. The processor then decodes every phone's video, which is more work for it. Stats for Nerds shows which one is decoding.")
            }

            Section {
                Toggle("Bounce the Dock icon when a phone disconnects", isOn: $bounceOnDisconnect)
            } header: {
                Text("Alerts")
            } footer: {
                SettingNote("It keeps bouncing until you click Mirror Wall.", more: "macOS doesn't bounce it while Mirror Wall is the app in front.")
            }

            Section {
                Picker("Check for Update offers", selection: $updateChannel) {
                    Text("Releases (Stable)").tag(UpdateChannel.stable.rawValue)
                    Text("Releases and test builds (Beta)").tag(UpdateChannel.beta.rawValue)
                }
            } header: {
                Text("Updates")
            } footer: {
                SettingNote("Mirror Wall only checks when you choose Mirror Wall › Check for Update.", more: "With Beta, Check for Update lists every test build on offer and the newest release, to install whichever you choose. To go back, choose Stable, then Check for Update and go back to the release, or pick the release from the Beta list.")
            }
        }
        .formStyle(.grouped)
    }

    // MARK: - Wall & Stage: what the screens show

    private var wallAndStage: some View {
        Form {
            Section {
                Toggle("Keep empty slots in the wall", isOn: $emptySlotsInWall)
            } header: {
                Text("Wall")
            } footer: {
                SettingNote("Off: slots with no phone move to a narrow Free slots column beside the wall, so phones that are mirroring get the room.", more: "A slot moves onto the wall as soon as a phone connects to it. With no phone mirroring, every slot is on the wall. On: every slot keeps its place in the wall.")
            }

            Section {
                Picker("Phones on the Stage", selection: $stagePhones) {
                    ForEach(SlotStore.StagePhones.allCases) { choice in
                        Text(choice.title).tag(choice.rawValue)
                    }
                }
            } header: {
                Text("Stage")
            } footer: {
                SettingNote("Which phones the Stage shows without a scene.", more: "Put a phone on the Stage with its chip in the Stage's controls, its ⋯ menu › Show on Stage, or View › Phones on Stage. With every phone, one taken off the Stage stays off until it reconnects. To open to the Stage at launch, see General › When Mirror Wall starts.")
            }

            StreamDeckSettings(control: store.streamDeck, setup: store.streamDeckSetup)

            Section {
                Picker("Show", selection: Binding(
                    get: { StandbyChoice(store.defaultStandby) },
                    set: { choice in
                        switch choice {
                        case .allSlots, .message: store.setDefaultStandby(.message)
                        case .blank: store.setDefaultStandby(.blank)
                        case .image: DispatchQueue.main.async { store.chooseDefaultStandbyImage() }
                        }
                    }
                )) {
                    Text("Waiting message").tag(StandbyChoice.message)
                    Text("Blank").tag(StandbyChoice.blank)
                    Text("Image…").tag(StandbyChoice.image)
                }
                if case .image = store.defaultStandby {
                    Button("Choose a Different Image…") { DispatchQueue.main.async { store.chooseDefaultStandbyImage() } }
                }
            } header: {
                Text("Standby picture")
            } footer: {
                SettingNote("What empty slots and their own windows show. A slot's ⋯ menu can choose its own.", more: "Images are scaled to fit, with black bars if the shape differs.")
            }

            Section {
                Toggle("Show a bezel around every phone", isOn: Binding(
                    get: { store.bezelsForAllSlots },
                    set: { store.setBezelsForAllSlots($0) }
                ))
            } header: {
                Text("Bezels")
            } footer: {
                SettingNote("On the wall and in own windows. Recordings and screenshots never have one.", more: "The bezel is styled after the phone's model (home button, notch or Dynamic Island). A slot's ⋯ menu › Bezel can still turn its own off or on. The OBS (Syphon) feed stays bare unless a slot's ⋯ menu › Bezel › In the OBS Feed is on.")
            }
        }
        .formStyle(.grouped)
    }

    // MARK: - Phones: who can connect and how

    private var phones: some View {
        Form {
            Section {
                Toggle("Only allow the phones ticked below", isOn: Binding(
                    get: { store.allowListEnabled },
                    set: { store.setAllowListEnabled($0) }
                ))
                if store.knownPhones.isEmpty {
                    Text("Phones appear here once they've mirrored to this Mac.")
                        .foregroundStyle(.secondary)
                }
                ForEach(store.knownPhones) { phone in
                    HStack {
                        Toggle(isOn: Binding(
                            get: { store.allowedDeviceIDs.contains(phone.deviceID) },
                            set: { store.setAllowed(phone, $0) }
                        )) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(phone.name)
                                Text("\(phone.model.isEmpty ? "iPhone" : modelName(phone.model)), last mirrored \(phone.lastSeen.formatted(.relative(presentation: .named)))")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                        }
                        .disabled(!store.allowListEnabled)
                        Button("Forget") { store.forget(phone) }
                            .buttonStyle(.borderless)
                    }
                }
            } header: {
                Text("Who can mirror")
            } footer: {
                SettingNote("Off: any phone on your network can mirror. Changing this restarts the slots. A device can fake a ticked phone's ID; for Android phones, Require pairing stops that.", more: "Phones mirroring now will need to reconnect after a change. When Android pairing is required, being paired is what lets Android phones in, not a tick here. If a ticked phone can't connect, turn this off, mirror once, and turn it back on.")
            }

            Section {
                Toggle("Show a QR code on empty slots", isOn: $showsAndroidQR)
                Toggle("Require pairing", isOn: Binding(
                    get: { store.requireCastPairing },
                    set: { store.setRequireCastPairing($0) }
                ))
                if store.requireCastPairing || !store.pairedPhones.isEmpty {
                    if store.pairedPhones.isEmpty {
                        Text("No Android phones are paired with this Mac yet.")
                            .foregroundStyle(.secondary)
                    }
                    ForEach(store.pairedPhones) { phone in
                        HStack {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(phone.name)
                                Text("\(phone.model.isEmpty ? "Android phone" : phone.model), paired \(phone.pairedAt.formatted(.relative(presentation: .named)))")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                            Spacer()
                            Button("Forget") { store.forgetPairedPhone(phone) }
                                .buttonStyle(.borderless)
                        }
                    }
                }
            } header: {
                Text("Android phones")
            } footer: {
                SettingNote("Scan a slot's QR code in Mirror Wall Cast to share to it. With pairing on, each phone also pairs once, then connects on its own.", more: "The QR code is only on the wall, never in own windows, on the Stage or in OBS; it says where the slot is and adds no security. A slot's ⋯ menu › Connection › Android Address… shows it in a window. Pairing is off by default: any Android phone on your network can share to a slot. On: when a phone first connects, Mirror Wall shows a QR code to scan in Mirror Wall Cast, with a code to type if scanning isn't possible; after that Mirror Wall checks it's the phone that was paired. A paired phone's picture is encrypted on the way, whether pairing is required or not. When on, the allow-list above doesn't apply to Android phones. iPhones aren't affected. Applies to phones that connect from now on.")
            }

            Section {
                LabeledContent("PIN") {
                    TextField("PIN", text: $directLinkPINText)
                        .labelsHidden()
                        .frame(width: 70)
                        .multilineTextAlignment(.trailing)
                        .onSubmit { commitDirectLinkPIN() }
                        .onChange(of: directLinkPINText) { _, text in
                            // Four digits at most; anything else typed is dropped.
                            let digits = String(text.filter(\.isNumber).prefix(4))
                            if digits != text { directLinkPINText = digits }
                            if digits.count == 4 { commitDirectLinkPIN() }
                        }
                        .onAppear { directLinkPINText = String(format: "%04d", store.directLinkPIN) }
                }
                if store.directLinkWaitingForAirPlayReceiver {
                    Label("Direct Connection isn't active yet. In System Settings › General › AirDrop & Continuity, turn AirPlay Receiver off and on again.", systemImage: "exclamationmark.triangle")
                        .foregroundStyle(.orange)
                }
            } header: {
                Text("Direct connection (iPhone)")
            } footer: {
                SettingNote("For guest Wi-Fi. Turn it on for a slot in its ⋯ menu › Connection.", more: "For Wi-Fi that stops devices seeing each other. iPhones then reach that slot over the direct link AirDrop uses, so the phone and this Mac keep their own internet connection. Needs Wi-Fi and Bluetooth on, and AirPlay Receiver turned on in System Settings. Each iPhone asks for this PIN, four digits other than 0000, the first time it mirrors to such a slot. Changing the PIN restarts those slots.")
            }

            Section {
                Toggle("Look up the names of newer iPhone models online", isOn: $looksUpPhoneModels)
                    // Choosing here answers the one-time question too.
                    .onChange(of: looksUpPhoneModels) { _, _ in
                        UserDefaults.standard.set(true, forKey: PhoneModelDirectory.askedKey)
                    }
            } header: {
                Text("Phone names")
            } footer: {
                SettingNote("Off: a newer iPhone shows its model code, such as iPhone18,5, until Mirror Wall is updated.", more: "Mirror Wall knows the names of the iPhones out when it was built. On: for a newer one it asks AppleDB (api.appledb.dev) for the name, sending only the phone's model code, and remembers the answer. Mirror Wall asks once, when it's first installed or updated, whether to turn this on.")
            }
        }
        .formStyle(.grouped)
    }

    // MARK: - Saving & OBS: where pictures go

    private var savingAndOBS: some View {
        Form {
            Section {
                folderRow("Recordings", .recordings, chosen: recordingsPath)
                folderRow("Screenshots", .screenshots, chosen: screenshotsPath)
            } header: {
                Text("Save to")
            }

            Section {
                Toggle("Send every slot to OBS (Syphon)", isOn: Binding(
                    get: { store.obsFeedForAllSlots },
                    set: { store.setOBSFeedForAllSlots($0) }
                ))
            } header: {
                Text("OBS feeds")
            } footer: {
                SettingNote("A slot's ⋯ menu can still turn its own feed off or on.", more: "This applies to every slot, including ones you add later.")
            }

            if WindowFeedStore.isAvailable {
                Section {
                    Button("Send a Window to OBS (Syphon)…") { WindowFeedStore.shared.pickWindow() }
                    Button("Windows Sent to OBS") { WindowFeedStore.shared.showList() }
                } header: {
                    Text("Any window")
                } footer: {
                    SettingNote("Keep the window open: macOS stops drawing a minimized one.", more: "Sends any Mac window, such as Screen Sharing, to OBS as a Syphon feed. The window can be behind other windows. Sending stops when Mirror Wall quits.")
                }
            }
        }
        .formStyle(.grouped)
    }

    /// A phone's model name, redrawn when a newer model's name is looked up.
    private func modelName(_ code: String) -> String {
        _ = phoneNamesRevision
        return phoneModelName(code)
    }

    /// Saves the typed PIN if it's usable, and shows the PIN in use either way.
    private func commitDirectLinkPIN() {
        if let pin = Int(directLinkPINText), (1...9999).contains(pin) { store.setDirectLinkPIN(pin) }
        if directLinkPINText.count == 4 || directLinkPINText.isEmpty {
            directLinkPINText = String(format: "%04d", store.directLinkPIN)
        }
    }

    private func folderRow(_ title: String, _ kind: SaveFolders.Kind, chosen: String) -> some View {
        let url = chosen.isEmpty ? kind.defaultFolder : URL(fileURLWithPath: chosen)
        let missing = !chosen.isEmpty && SaveFolders.folder(kind) != url
        return HStack {
            VStack(alignment: .leading, spacing: 2) {
                Text(title)
                Text(url.path.replacingOccurrences(of: FileManager.default.homeDirectoryForCurrentUser.path, with: "~"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.middle)
                if missing {
                    Text("Not available right now, so saving to the default folder")
                        .font(.caption)
                        .foregroundStyle(.orange)
                }
            }
            Spacer()
            if !chosen.isEmpty {
                Button("Default") { SaveFolders.reset(kind) }
            }
            Button("Choose…") { DispatchQueue.main.async { SaveFolders.choose(kind) } }
        }
    }
}

private struct StreamDeckSettings: View {
    @ObservedObject var control: StreamDeckControl
    @ObservedObject var setup: StreamDeckSupport

    var body: some View {
        Section {
            Toggle("Enable Stream Deck Support", isOn: Binding(
                get: { control.enabled || setup.install.isWaiting },
                set: { on in DispatchQueue.main.async { setup.setEnabled(on) } }
            ))
            .disabled(setup.prompting)
            if setup.install.isWaiting {
                Text("Waiting for the Stream Deck app to install the plugin…")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else if setup.install == .timedOut {
                Text("The plugin wasn't installed. Turn this on to try again.")
                    .font(.caption)
                    .foregroundStyle(.orange)
            }
            if control.failed {
                Label("Couldn't start. Turn this off and on again.", systemImage: "exclamationmark.triangle")
                    .foregroundStyle(.orange)
            }
        } header: {
            Text("Stream Deck")
        }
    }
}

/// A Settings section's note: one line, with the rest behind "More about this…".
struct SettingNote: View {
    let summary: String
    let more: String?
    @State private var expanded = false

    init(_ summary: String, more: String? = nil) {
        self.summary = summary
        self.more = more
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(summary)
            if let more {
                if expanded {
                    Text(more)
                }
                Button(expanded ? "Less" : "More about this…") {
                    withAnimation(.easeOut(duration: 0.15)) { expanded.toggle() }
                }
                .buttonStyle(.link)
            }
        }
        .font(.caption)
        .foregroundStyle(.secondary)
        .fixedSize(horizontal: false, vertical: true)
    }
}

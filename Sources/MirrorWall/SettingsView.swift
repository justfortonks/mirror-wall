import MirrorCore
import SwiftUI

/// Mirror Wall › Settings, in tabs: General (staying awake, the menu bar icon, save folders,
/// alerts), Wall (standby picture, bezels), OBS, and Phones (who can mirror).
struct SettingsView: View {
    @EnvironmentObject private var store: SlotStore
    /// The Direct Connection PIN as typed, before it's four digits.
    @State private var directLinkPINText = ""
    @AppStorage(SlotStore.bounceKey) private var bounceOnDisconnect = true
    @AppStorage(SlotStore.menuBarIconKey) private var showsMenuBarIcon = true
    // Read so the rows update when a folder is chosen; SaveFolders reads the same keys.
    @AppStorage(SaveFolders.Kind.recordings.key) private var recordingsPath = ""
    @AppStorage(SaveFolders.Kind.screenshots.key) private var screenshotsPath = ""
    @AppStorage(Updater.channelKey) private var updateChannel = UpdateChannel.stable.rawValue
    @AppStorage(SlotStore.opensToStageKey) private var opensToStage = false
    @AppStorage(SlotStore.androidQRKey) private var showsAndroidQR = true
    @AppStorage(SlotStore.stagePhonesKey) private var stagePhones = SlotStore.StagePhones.none.rawValue
    @AppStorage(PhoneModelDirectory.enabledKey) private var looksUpPhoneModels = false
    /// Counts the names PhoneModelDirectory has looked up, so the phone list below redraws with them.
    @State private var phoneNamesRevision = 0

    var body: some View {
        TabView {
            Form {
                Section {
                    Toggle("Keep the Mac and its screen awake while a phone is mirroring", isOn: Binding(
                        get: { store.keepsMacAwake },
                        set: { store.setKeepsMacAwake($0) }
                    ))
                    Toggle("Show Mirror Wall in the menu bar", isOn: $showsMenuBarIcon)
                } header: {
                    Text("While mirroring")
                } footer: {
                    Text("Awake also covers recording, and ends once no phone is mirroring. Closing the lid or choosing Sleep still works. With the menu bar icon, closing the wall's window leaves Mirror Wall running, so phones keep mirroring to their own windows and OBS; quit from the icon's menu or with ⌘Q.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                Section {
                    folderRow("Recordings", .recordings, chosen: recordingsPath)
                    folderRow("Screenshots", .screenshots, chosen: screenshotsPath)
                } header: {
                    Text("Save to")
                }

                Section {
                    Toggle("Bounce the Dock icon when a phone disconnects", isOn: $bounceOnDisconnect)
                } header: {
                    Text("Alerts")
                } footer: {
                    Text("It keeps bouncing until you click Mirror Wall. macOS doesn't bounce it while Mirror Wall is the app in front.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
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
                    Text("Mirror Wall knows the names of the iPhones out when it was built. For a newer one it asks AppleDB (api.appledb.dev) for the name, sending only the phone's model code, such as iPhone18,5, and remembers the answer. Off, the default: a newer phone shows its model code until Mirror Wall is updated. Mirror Wall asks once, when it's first installed or updated, whether to turn this on.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                Section {
                    Picker("Check for Update offers", selection: $updateChannel) {
                        Text("Releases (Stable)").tag(UpdateChannel.stable.rawValue)
                        Text("Releases and test builds (Beta)").tag(UpdateChannel.beta.rawValue)
                    }
                } header: {
                    Text("Updates")
                } footer: {
                    Text("With Beta, Check for Update lists every test build on offer and the newest release, to install whichever you choose. To go back, choose Stable, then Check for Update › Go Back, or pick the release from the Beta list. Mirror Wall only checks when you choose Mirror Wall › Check for Update.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
            .formStyle(.grouped)
            .tabItem { Label("General", systemImage: "gearshape") }

            Form {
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
                    Text("What every slot, and its own window, shows while no phone is mirroring. A slot can have its own from its ⋯ menu. Images are scaled to fit, with black bars if the shape differs.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                Section {
                    Toggle("Show a phone frame around every slot", isOn: Binding(
                        get: { store.bezelsForAllSlots },
                        set: { store.setBezelsForAllSlots($0) }
                    ))
                } header: {
                    Text("Phone bezels")
                } footer: {
                    Text("Draws the phone around its picture, on the wall and in the slot's own window, styled after the phone's model (home button, notch or Dynamic Island). A slot's ⋯ menu can still turn its own frame off or on. Recordings and screenshots stay unframed; the OBS (Syphon) feed does too unless a slot's ⋯ menu › Phone Bezel › In the OBS Feed is on.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                Section {
                    Toggle("Show a QR code for Android phones on empty slots", isOn: $showsAndroidQR)
                } header: {
                    Text("Android")
                } footer: {
                    Text("Over an empty slot on the wall, with its address under it, to scan with Mirror Wall Cast on an Android phone. It only says where the slot is and adds no security. It never appears in a slot's own window, on the Stage or in the OBS feed. A slot's ⋯ menu › Android Address… shows it in a window.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                Section {
                    Toggle("Open to the Stage when Mirror Wall starts", isOn: $opensToStage)
                    Picker("Phones on the Stage", selection: $stagePhones) {
                        ForEach(SlotStore.StagePhones.allCases) { choice in
                            Text(choice.title).tag(choice.rawValue)
                        }
                    }
                } header: {
                    Text("Stage")
                } footer: {
                    Text("Opening to the Stage keeps the wall closed at launch, and clicking the Dock icon brings back the Stage; the wall is still in Window › Show Wall. Put a phone on the Stage with its chip on the Stage's control bar, its ⋯ menu › Show on Stage, or View › Phones on Stage. With every phone, one taken off the Stage stays off until it reconnects.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

            }
            .formStyle(.grouped)
            .tabItem { Label("Wall", systemImage: "rectangle.grid.2x2") }

            Form {
                Section {
                    Toggle("Send every slot to OBS (Syphon)", isOn: Binding(
                        get: { store.obsFeedForAllSlots },
                        set: { store.setOBSFeedForAllSlots($0) }
                    ))
                    Toggle("Reopen slots' own windows when Mirror Wall starts", isOn: Binding(
                        get: { store.reopensOwnWindows },
                        set: { store.setReopensOwnWindows($0) }
                    ))
                } header: {
                    Text("OBS and own windows")
                } footer: {
                    Text("Sending to OBS applies to every slot, including ones you add later; a slot's ⋯ menu can still turn its own feed off or on. Own windows that were open when Mirror Wall quit stay closed unless the second switch is on.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                if WindowFeedStore.isAvailable {
                    Section {
                        Button("Send a Window to OBS (Syphon)…") { WindowFeedStore.shared.pickWindow() }
                        Button("Windows Sent to OBS") { WindowFeedStore.shared.showList() }
                    } header: {
                        Text("Any window")
                    } footer: {
                        Text("Sends any Mac window, such as Screen Sharing, to OBS as a Syphon feed. Keep the window open (it can be behind other windows): macOS stops drawing a minimized window. Sending stops when Mirror Wall quits.")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                }

            }
            .formStyle(.grouped)
            .tabItem { Label("OBS", systemImage: "video") }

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
                    Text("Off: any iPhone or Android phone on your network can mirror to a slot. When Android pairing is required, being paired is what lets Android phones in, not a tick here. Changing this restarts the slots, so phones mirroring now will need to reconnect. If a ticked phone can't connect, turn this off, mirror once, and turn it back on.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                Section {
                    Toggle("Require pairing for Android phones", isOn: Binding(
                        get: { store.requireCastPairing },
                        set: { store.setRequireCastPairing($0) }
                    ))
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
                } header: {
                    Text("Android pairing")
                } footer: {
                    Text("Off, the default: any Android phone on your network can share to a slot, as before. On: an Android phone has to be paired once before it can share to this Mac. When it first connects, Mirror Wall shows a QR code to scan in Mirror Wall Cast, with a code to type if scanning isn't possible. After that it connects on its own, and Mirror Wall checks it's the phone that was paired. A paired phone's picture is encrypted on the way, whether this is on or off. When on, the allow-list above doesn't apply to Android phones: being paired is what lets them in. iPhones aren't affected. Applies to phones that connect from now on.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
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
                    Text("Direct connection")
                } footer: {
                    Text("For Wi-Fi that stops devices seeing each other, such as guest networks. Turn it on in a slot's ⋯ menu: iPhones then reach that slot over the direct link AirDrop uses, so the phone and this Mac keep their own internet connection. Needs Wi-Fi and Bluetooth on, and AirPlay Receiver turned on in System Settings. Each iPhone asks for this PIN, four digits other than 0000, the first time it mirrors to such a slot. Changing the PIN restarts those slots.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

            }
            .formStyle(.grouped)
            .tabItem { Label("Phones", systemImage: "iphone") }
        }
        .frame(width: 500, height: 480)
        .onReceive(NotificationCenter.default.publisher(for: .phoneModelNamesChanged)) { _ in
            phoneNamesRevision += 1
        }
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

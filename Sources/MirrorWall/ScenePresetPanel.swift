import AppKit
import CoreGraphics
import ImageIO
import MirrorCore
import UniformTypeIdentifiers

@MainActor
enum ScenePresetPanel {
    private static let contentType = UTType(filenameExtension: ScenePreset.fileExtension) ?? UTType(exportedAs: "com.mirrorwall.scenes")
    private static var importingScenes = false

    static func exportScenes(makePreset: (_ imageData: (String) -> Data?) -> ScenePreset) {
        let panel = NSSavePanel()
        panel.allowedContentTypes = [contentType]
        panel.nameFieldStringValue = "Mirror Wall Scenes.\(ScenePreset.fileExtension)"
        NSApp.activate(ignoringOtherApps: true)
        guard panel.runModal() == .OK, let url = panel.url else { return }

        let folder = StageController.backgroundsFolder()
        let preset = makePreset { name in
            folder.flatMap { ScenePresetPicture.export(from: $0.appendingPathComponent(name)) }
        }
        do {
            let data = try preset.encode()
            guard data.count <= ScenePreset.maximumFileSize else {
                showError("Couldn't export scenes", detail: "The scenes file is larger than 200 MB.")
                return
            }
            try data.write(to: url, options: .atomic)
        } catch is ScenePreset.ReadError {
            showError("Couldn't export scenes", detail: "The scenes exceed the preset file limits or contain invalid data.")
        } catch {
            showError("Couldn't save the scenes file", detail: error.localizedDescription)
        }
    }

    static func importScenes(stage: StageController, store: SlotStore) {
        guard !importingScenes else { return }
        importingScenes = true
        var scheduledRemap = false
        defer { if !scheduledRemap { importingScenes = false } }

        let panel = NSOpenPanel()
        panel.allowedContentTypes = [contentType]
        panel.allowsMultipleSelection = false
        NSApp.activate(ignoringOtherApps: true)
        guard panel.runModal() == .OK, let url = panel.url else { return }

        let preset: ScenePreset
        do {
            let info = try url.resourceValues(forKeys: [.isRegularFileKey, .fileSizeKey])
            guard info.isRegularFile == true, let size = info.fileSize, size <= ScenePreset.maximumFileSize else {
                throw ScenePreset.ReadError.damaged
            }
            let data = try Data(contentsOf: url, options: .mappedIfSafe)
            guard data.count <= ScenePreset.maximumFileSize else { throw ScenePreset.ReadError.damaged }
            preset = try ScenePreset.decode(data, validateImage: ScenePresetPicture.canRead)
        } catch ScenePreset.ReadError.newerVersion {
            showError("This file was made by a newer Mirror Wall. Update Mirror Wall to import it.")
            return
        } catch {
            showError("This isn't a Mirror Wall scenes file, or it's damaged.")
            return
        }

        scheduledRemap = true
        withOpenWindows(needed: !preset.windows.isEmpty) { [weak stage, weak store] open in
            guard let stage, let store else {
                importingScenes = false
                return
            }
            remapSources(preset, stage: stage, store: store, open: open)
        }
    }

    private static func withOpenWindows(needed: Bool, then work: @escaping @MainActor @Sendable ([MacOpenWindow]) -> Void) {
        guard needed, MacWindowCatalog.hasAccess else {
            performInMainRunLoop { work([]) }
            return
        }
        Task {
            let open = await MacWindowCatalog.windows()
            // Modal dialogs need the main dispatch queue free to deliver live Stage updates.
            performInMainRunLoop { work(open) }
        }
    }

    private static func remapSources(_ preset: ScenePreset, stage: StageController, store: SlotStore, open: [MacOpenWindow]) {
        let slots = store.slots
        let devices = stage.cameraDevices.map {
            ScenePreset.CameraOption(id: $0.uniqueID, name: $0.localizedName, savedName: stage.cameraName(for: $0.uniqueID))
        }
        let capacity = max(0, SlotStore.maxSlots - slots.count)
        let suggestions = preset.suggestions(slots: slots.map(\.config), newSlotCapacity: capacity,
                                             windows: open.map { ($0.candidate, $0.appName) }, cameras: devices)
        let remap = ScenePresetRemap(preset: preset, slots: slots, capacity: capacity, windows: open,
                                     cameras: devices, suggestions: suggestions)
        guard remap.confirm() else {
            importingScenes = false
            return
        }

        withOpenWindows(needed: !remap.windows.isEmpty) { [weak stage, weak store] currentWindows in
            defer { importingScenes = false }
            guard let stage, let store else { return }
            finishImport(preset, stage: stage, store: store, slots: slots, remap: remap, open: open, currentWindows: currentWindows)
        }
    }

    private static func finishImport(_ preset: ScenePreset, stage: StageController, store: SlotStore,
                                     slots: [Slot], remap: ScenePresetRemap, open: [MacOpenWindow], currentWindows: [MacOpenWindow]) {
        var pickedWindows: [String: MacOpenWindow] = [:]
        for (source, id) in remap.windows {
            if let original = open.first(where: { $0.candidate.id == id }),
               let current = currentWindows.first(where: { $0.id == original.id && $0.processID == original.processID }) {
                pickedWindows[source] = current
            }
        }
        let currentCameras = stage.cameraDevices
        let cameraChoices = remap.cameras
        var cameras: [String: ScenePreset.ResolvedSource] = [:]
        for camera in preset.cameras {
            if let id = cameraChoices[camera.id], let device = currentCameras.first(where: { $0.uniqueID == id }) {
                cameras[camera.id] = .chosen(key: id, label: device.localizedName, cameraName: stage.cameraName(for: id))
            }
        }

        let images: [String: String]
        do {
            images = try writePictures(preset.images)
        } catch {
            showError("Couldn't save the Stage background pictures", detail: error.localizedDescription)
            return
        }

        let phoneChoices = remap.phones
        var phones: [String: Int] = [:]
        for phone in preset.phones {
            switch phoneChoices[phone.id] ?? .skip {
            case let .slot(id):
                if let original = slots.first(where: { $0.id == id }), store.slots.contains(where: { $0 === original }) {
                    phones[phone.id] = id
                }
            case .newSlot:
                phones[phone.id] = store.addSlot(name: phone.name)?.id
            case .skip:
                break
            }
        }
        stage.appendImportedScenes(preset, phones: phones, slots: store.slots.map(\.config), windows: pickedWindows,
                                   open: currentWindows.map(\.candidate), cameras: cameras, images: images)
    }

    private static func writePictures(_ pictures: [ScenePreset.Image]) throws -> [String: String] {
        guard !pictures.isEmpty else { return [:] }
        guard let folder = StageController.backgroundsFolder() else { throw CocoaError(.fileNoSuchFile) }
        var written: [String: String] = [:]
        do {
            for picture in pictures {
                guard let ext = picture.fileExtension else { throw ScenePreset.ReadError.damaged }
                let name = UUID().uuidString + "." + ext
                try picture.data.write(to: folder.appendingPathComponent(name), options: .atomic)
                written[picture.id] = name
            }
            return written
        } catch {
            for name in written.values { try? FileManager.default.removeItem(at: folder.appendingPathComponent(name)) }
            throw error
        }
    }

    private static func showError(_ message: String, detail: String = "") {
        let alert = NSAlert()
        alert.messageText = message
        alert.informativeText = detail
        alert.addButton(withTitle: "OK")
        alert.runModal()
    }
}

private enum ScenePresetPicture {
    static func canRead(_ picture: ScenePreset.Image) -> Bool {
        guard let source = CGImageSourceCreateWithData(picture.data as CFData, nil),
              let type = CGImageSourceGetType(source), let ext = picture.fileExtension,
              (type as String) == (ext == "png" ? UTType.png.identifier : UTType.jpeg.identifier),
              let size = pixelSize(source), (1...10000).contains(size.width), (1...10000).contains(size.height) else { return false }
        let options = [kCGImageSourceShouldCacheImmediately: true] as CFDictionary
        return CGImageSourceCreateImageAtIndex(source, 0, options) != nil
            && CGImageSourceGetStatusAtIndex(source, 0) == .statusComplete
    }

    static func export(from url: URL) -> Data? {
        guard let source = CGImageSourceCreateWithURL(url as CFURL, nil), let size = pixelSize(source) else { return nil }
        let options = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: min(3840, max(size.width, size.height))
        ] as CFDictionary
        guard let thumbnail = CGImageSourceCreateThumbnailAtIndex(source, 0, options) else { return nil }
        let hasAlpha: Bool
        switch thumbnail.alphaInfo {
        case .none, .noneSkipFirst, .noneSkipLast: hasAlpha = false
        default: hasAlpha = true
        }
        let alpha = hasAlpha ? CGImageAlphaInfo.premultipliedLast : .noneSkipLast
        guard let colorSpace = CGColorSpace(name: CGColorSpace.sRGB),
              let context = CGContext(data: nil, width: thumbnail.width, height: thumbnail.height, bitsPerComponent: 8,
                                      bytesPerRow: 0, space: colorSpace, bitmapInfo: alpha.rawValue) else { return nil }
        context.draw(thumbnail, in: CGRect(x: 0, y: 0, width: thumbnail.width, height: thumbnail.height))
        guard let pixels = context.makeImage() else { return nil }

        let data = NSMutableData()
        let type = hasAlpha ? UTType.png : .jpeg
        guard let destination = CGImageDestinationCreateWithData(data, type.identifier as CFString, 1, nil) else { return nil }
        let properties = hasAlpha ? nil : [kCGImageDestinationLossyCompressionQuality: 0.9] as CFDictionary
        CGImageDestinationAddImage(destination, pixels, properties)
        return CGImageDestinationFinalize(destination) ? data as Data : nil
    }

    private static func pixelSize(_ source: CGImageSource) -> (width: Int, height: Int)? {
        guard let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = properties[kCGImagePropertyPixelWidth] as? Int, width > 0,
              let height = properties[kCGImagePropertyPixelHeight] as? Int, height > 0 else { return nil }
        return (width, height)
    }
}

@MainActor
private final class ScenePresetRemap: NSObject {
    private enum Choice: Equatable {
        case phone(ScenePreset.PhoneChoice)
        case window(String?)
        case camera(String?)

        var swaps: Bool {
            switch self {
            case .phone(.slot), .window(.some): return true
            default: return false
            }
        }
    }

    private struct Row {
        let id: String
        let button: NSPopUpButton
        let choices: [Choice]
        var selected: Choice
    }

    private let capacity: Int
    private let stack = NSStackView()
    private var rows: [Row] = []

    init(preset: ScenePreset, slots: [Slot], capacity: Int, windows: [MacOpenWindow],
         cameras: [ScenePreset.CameraOption], suggestions: ScenePreset.Suggestions) {
        self.capacity = capacity
        super.init()
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 6

        if !preset.phones.isEmpty {
            var options: [(String, Choice)] = slots.map { slot in
                let label = slot.phoneName.map { "\(slot.name) (\($0))" } ?? slot.name
                return (label, .phone(.slot(slot.id)))
            }
            if capacity > 0 { options.append(("New Slot", .phone(.newSlot))) }
            options.append(("Skip", .phone(.skip)))
            addHeading("Phones")
            for phone in preset.phones {
                addRow(phone.id, name: phone.name, options: options, selected: .phone(suggestions.phones[phone.id] ?? .skip))
            }
        }

        let names = preset.remapRowNames()
        if !names.windows.isEmpty {
            let options: [(String, Choice)] = [("Choose Later", .window(nil))] + windows.map { window in
                (WindowFeedName.make(app: window.appName, title: window.title), .window(window.candidate.id))
            }
            addHeading("Windows")
            for window in names.windows {
                addRow(window.id, name: window.title, toolTip: window.toolTip, options: options,
                       selected: .window(suggestions.windows[window.id]))
            }
        }

        if !names.cameras.isEmpty {
            let options: [(String, Choice)] = [("Choose Later", .camera(nil))] + zip(cameras, ScenePreset.cameraChoiceNames(cameras))
                .map { ($1, .camera($0.id)) }
            addHeading("Cameras")
            for camera in names.cameras {
                addRow(camera.id, name: camera.title, toolTip: camera.toolTip, options: options,
                       selected: .camera(suggestions.cameras[camera.id]))
            }
        }
        refresh()
    }

    var phones: [String: ScenePreset.PhoneChoice] {
        Dictionary(uniqueKeysWithValues: rows.compactMap { row in
            guard case let .phone(choice) = row.selected else { return nil }
            return (row.id, choice)
        })
    }

    var windows: [String: String] {
        Dictionary(uniqueKeysWithValues: rows.compactMap { row in
            guard case let .window(id?) = row.selected else { return nil }
            return (row.id, id)
        })
    }

    var cameras: [String: String] {
        Dictionary(uniqueKeysWithValues: rows.compactMap { row in
            guard case let .camera(id?) = row.selected else { return nil }
            return (row.id, id)
        })
    }

    func confirm() -> Bool {
        guard !rows.isEmpty else { return true }
        let alert = NSAlert()
        alert.messageText = "Import scenes"
        alert.addButton(withTitle: "Import")
        alert.addButton(withTitle: "Cancel")
        stack.frame.size = stack.fittingSize
        if stack.frame.height > 360 {
            let scroll = NSScrollView(frame: NSRect(x: 0, y: 0, width: stack.frame.width + 18, height: 360))
            scroll.hasVerticalScroller = true
            scroll.autohidesScrollers = true
            scroll.drawsBackground = false
            scroll.documentView = stack
            scroll.contentView.scroll(to: NSPoint(x: 0, y: stack.isFlipped ? 0 : stack.frame.height - scroll.contentSize.height))
            scroll.reflectScrolledClipView(scroll.contentView)
            alert.accessoryView = scroll
        } else {
            alert.accessoryView = stack
        }
        NSApp.activate(ignoringOtherApps: true)
        return alert.runModal() == .alertFirstButtonReturn
    }

    private func addHeading(_ name: String) {
        let heading = NSTextField(labelWithString: name)
        heading.font = .boldSystemFont(ofSize: NSFont.systemFontSize)
        stack.addArrangedSubview(heading)
    }

    private func addRow(_ id: String, name: String, toolTip: String? = nil, options: [(String, Choice)], selected: Choice) {
        let label = NSTextField(labelWithString: name)
        label.lineBreakMode = .byTruncatingTail
        label.toolTip = toolTip ?? name
        label.widthAnchor.constraint(equalToConstant: 150).isActive = true

        let popup = NSPopUpButton(frame: .zero, pullsDown: false)
        popup.widthAnchor.constraint(equalToConstant: 264).isActive = true
        popup.autoenablesItems = false
        popup.removeAllItems()
        // Separate entries can have the same visible title.
        popup.addItems(withTitles: options.indices.map(String.init))
        for (item, option) in zip(popup.itemArray, options) {
            item.title = option.0
        }
        popup.target = self
        popup.action = #selector(selectionChanged(_:))
        popup.setAccessibilityLabel(name)
        let row = NSStackView(views: [label, popup])
        row.alignment = .centerY
        row.spacing = 8
        stack.addArrangedSubview(row)
        rows.append(Row(id: id, button: popup, choices: options.map(\.1), selected: selected))
    }

    @objc private func selectionChanged(_ sender: NSPopUpButton) {
        guard let index = rows.firstIndex(where: { $0.button === sender }),
              rows[index].choices.indices.contains(sender.indexOfSelectedItem) else { return }
        let choice = rows[index].choices[sender.indexOfSelectedItem]
        if choice.swaps, let other = rows.indices.first(where: { $0 != index && rows[$0].selected == choice }) {
            rows[other].selected = rows[index].selected
        }
        rows[index].selected = choice
        refresh()
    }

    private func refresh() {
        let newSlots = rows.filter { $0.selected == .phone(.newSlot) }.count
        for row in rows {
            if let index = row.choices.firstIndex(of: row.selected) {
                row.button.selectItem(at: index)
            }
            if let index = row.choices.firstIndex(of: .phone(.newSlot)) {
                row.button.item(at: index)?.isEnabled = row.selected == .phone(.newSlot) || newSlots < capacity
            }
            row.button.toolTip = row.button.titleOfSelectedItem
        }
    }
}

import Foundation

// What the Stage shows and where: phones, Mac windows and cameras, placed by one of the automatic
// layouts (StageLayout.swift) or freely, by dragging. A set of them is an arrangement, which can
// be saved under a name as a layout.

/// What kind of picture an item on the Stage shows.
public enum StageSourceKind: String, Codable, CaseIterable {
    case phone
    case window
    case camera
}

/// One picture on the Stage: which source it shows, and where it goes in a free arrangement.
public struct StageItem: Codable, Equatable, Identifiable {
    public var id: UUID
    public var kind: StageSourceKind
    /// Which source: a phone's slot number ("2"), a Mac window's name as Mirror Wall calls it
    /// ("Safari – Docs"), or a camera's device ID.
    public var key: String
    /// A name to show while the source isn't there: "Slot 2", "Safari – Docs", "Logitech Brio".
    public var label: String
    /// Where it goes in a free arrangement, as fractions of the Stage's width and height (y
    /// pointing down). The picture fits inside this box, centered. Nil until it has been placed.
    public var frame: StageRect?
    /// Quarter turns clockwise the picture is turned on the Stage (0 to 3), e.g. for a camera
    /// mounted on its side. Nil for none.
    public var turns: Int?
    /// Kept in the scene but not shown for now (its chip in the control bar is off). Nil for shown.
    public var hidden: Bool?
    /// A name the person gave it (Rename… in its menu), used instead of `label` where it's shown.
    public var name: String?

    public init(id: UUID = UUID(), kind: StageSourceKind, key: String, label: String, frame: StageRect? = nil, turns: Int? = nil, hidden: Bool? = nil, name: String? = nil) {
        self.id = id
        self.kind = kind
        self.key = key
        self.label = label
        self.frame = frame
        self.turns = turns
        self.hidden = hidden
        self.name = name
    }

    /// What to call it: the name it was given, or else its label.
    public var displayName: String {
        let given = name?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return given.isEmpty ? label : given
    }

    /// The most characters of a name a chip in the control bar shows before its "…".
    public static let chipNameLimit = 28

    /// Its name as the control bar's chip shows it: a long title is cut short (the full name is in
    /// the chip's tooltip), so one window can't stretch the bar.
    public var chipName: String {
        let text = displayName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard text.count > Self.chipNameLimit else { return text }
        return String(text.prefix(Self.chipNameLimit - 1)).trimmingCharacters(in: .whitespaces) + "…"
    }

    /// Quarter turns clockwise, 0 to 3.
    public var quarterTurns: Int { ((turns ?? 0) % 4 + 4) % 4 }

    public var isHidden: Bool { hidden ?? false }

    /// The shape (width over height) of a picture of this shape once the item's turns apply.
    public func turnedAspect(_ aspect: Double) -> Double {
        quarterTurns % 2 == 1 && aspect > 0 ? 1 / aspect : aspect
    }
}

/// The items on the Stage, and how they're placed.
public struct StageArrangement: Codable, Equatable {
    /// How items are placed for you, or nil to place them freely, each where its `frame` says.
    public var automatic: StageLayout?
    /// In drawing order: later items are in front of earlier ones.
    public var items: [StageItem]
    /// What's behind the pictures in this scene; nil for the Stage's usual background.
    public var background: StageBackground?

    public init(automatic: StageLayout? = .sideBySide, items: [StageItem] = [], background: StageBackground? = nil) {
        self.automatic = automatic
        self.items = items
        self.background = background
    }

    public var isFree: Bool { automatic == nil }
}

/// An arrangement saved under a name, to come back to.
public struct SavedStageLayout: Codable, Equatable, Identifiable {
    public var id: UUID
    public var name: String
    public var arrangement: StageArrangement
    /// Locked: the scene keeps its arrangement. Changes made while it shows (hiding a picture,
    /// say) last until the scene is chosen again. Nil for unlocked, where every change is kept.
    public var locked: Bool?

    public init(id: UUID = UUID(), name: String, arrangement: StageArrangement, locked: Bool? = nil) {
        self.id = id
        self.name = name
        self.arrangement = arrangement
        self.locked = locked
    }

    public var isLocked: Bool { locked ?? false }
}

/// What's behind the pictures on the Stage: a color, or a picture filling it.
public struct StageBackground: Codable, Equatable {
    /// "#RRGGBB".
    public var color: String?
    /// A copied picture's file name or a "builtin:" identifier; drawn filling the Stage
    /// (cropped to its shape), over `color` if both are set.
    public var image: String?

    public init(color: String? = nil, image: String? = nil) {
        self.color = color
        self.image = image
    }
}

/// Bundled pictures shared by the Stage and its standby screen.
public enum StageBuiltInBackgrounds {
    private static let prefix = "builtin:"

    public static let choices: [(name: String, image: String)] = [
        ("Deep Slate", "builtin:deep-slate"),
        ("Deep Pine", "builtin:deep-pine"),
        ("Warm Umber", "builtin:warm-umber"),
        ("Deep Cobalt", "builtin:deep-cobalt"),
        ("Deep Plum", "builtin:deep-plum"),
    ]

    public static func slug(for image: String) -> String? {
        guard let match = choices.first(where: { $0.image == image }) else { return nil }
        return String(match.image.dropFirst(prefix.count))
    }

    public static func isBuiltIn(_ image: String?) -> Bool {
        image?.utf8.starts(with: prefix.utf8) ?? false
    }
}

/// Red, green and blue (0 to 1) from "#RRGGBB" or "RRGGBB"; nil for anything else.
public func stageColorComponents(hex: String) -> (red: Double, green: Double, blue: Double)? {
    var text = hex.trimmingCharacters(in: .whitespaces)
    if text.hasPrefix("#") { text.removeFirst() }
    guard text.count == 6, let value = UInt32(text, radix: 16) else { return nil }
    return (Double((value >> 16) & 0xFF) / 255, Double((value >> 8) & 0xFF) / 255, Double(value & 0xFF) / 255)
}

/// "#RRGGBB" for red, green and blue from 0 to 1 (clamped).
public func stageHexColor(red: Double, green: Double, blue: Double) -> String {
    func byte(_ value: Double) -> Int { Int((min(max(value, 0), 1) * 255).rounded()) }
    return String(format: "#%02X%02X%02X", byte(red), byte(green), byte(blue))
}

// MARK: - Sizes

/// The size of a Mac window's or camera's picture on the Stage in an automatic layout, in the
/// same units as `stagePhoneSize` (an iPhone 17 Pro Max's longer side is 1): a landscape picture
/// is 1.2 wide, so a window beside a phone is a little shorter than the phone, and a portrait one
/// is 1 tall.
public func stageSourceSize(aspect: Double) -> (width: Double, height: Double) {
    guard aspect > 0 else { return (1.2, 1.2 * 9 / 16) }
    return aspect >= 1 ? (1.2, 1.2 / aspect) : (aspect, 1)
}

/// A starting box for an item put into a free arrangement; each new one sits a little lower and
/// further right than the one before, so they don't hide each other.
public func stageDefaultFrame(index: Int) -> StageRect {
    let step = Double(max(0, index) % 6) * 0.03
    return StageRect(x: 0.2 + step, y: 0.12 + step, width: 0.3, height: 0.6)
}

// MARK: - Fitting, moving and resizing

extension StageRect {
    public var maxX: Double { x + width }
    public var maxY: Double { y + height }
    public var midX: Double { x + width / 2 }
    public var midY: Double { y + height / 2 }

    /// Every coordinate and size multiplied: x and width by `sx`, y and height by `sy`. Turns a
    /// rectangle in fractions of the Stage into points, or back.
    public func scaled(x sx: Double, y sy: Double) -> StageRect {
        StageRect(x: x * sx, y: y * sy, width: width * sx, height: height * sy)
    }

    public func offsetBy(dx: Double, dy: Double) -> StageRect {
        StageRect(x: x + dx, y: y + dy, width: width, height: height)
    }

    /// Moved the least it takes to lie inside `bounds`, at the same size; a rectangle bigger than
    /// the bounds lines up with their top left.
    public func clamped(inside bounds: StageRect) -> StageRect {
        let farthestX = max(bounds.x, bounds.maxX - width)
        let farthestY = max(bounds.y, bounds.maxY - height)
        return StageRect(x: min(max(x, bounds.x), farthestX), y: min(max(y, bounds.y), farthestY), width: width, height: height)
    }

    /// Resized by dragging `corner` by (`dx`, `dy`) while the opposite corner stays put and the
    /// shape stays the same, no smaller than `minWidth` wide and no bigger than `bounds`. Near an
    /// edge it grows by moving away from the edge, so it always stays inside `bounds`.
    public func resizing(corner: StageCorner, dx: Double, dy: Double, minWidth: Double, bounds: StageRect) -> StageRect {
        guard width > 0, height > 0 else { return self }
        // Dragging outward grows it, whichever corner it is.
        let growX = corner.isLeft ? -dx : dx
        let growY = corner.isTop ? -dy : dy
        let scale = ((width + growX) * width + (height + growY) * height) / (width * width + height * height)
        let ratio = height / width
        let anchorX = corner.isLeft ? maxX : x
        let anchorY = corner.isTop ? maxY : y
        let newWidth = max(0, min(max(minWidth, width * scale), bounds.width, bounds.height / ratio))
        let newHeight = newWidth * ratio
        return StageRect(x: corner.isLeft ? anchorX - newWidth : anchorX, y: corner.isTop ? anchorY - newHeight : anchorY, width: newWidth, height: newHeight)
            .clamped(inside: bounds)
    }
}

/// The corners of an item that can be dragged to resize it.
public enum StageCorner: CaseIterable {
    case topLeft, topRight, bottomLeft, bottomRight

    public var isLeft: Bool { self == .topLeft || self == .bottomLeft }
    public var isTop: Bool { self == .topLeft || self == .topRight }
}

/// The biggest rectangle of this shape (width over height) that fits in `box`, centered in it.
/// With no sensible shape, or an empty box, the box itself.
public func stageFit(aspect: Double, in box: StageRect) -> StageRect {
    guard aspect > 0, box.width > 0, box.height > 0 else { return box }
    if aspect > box.width / box.height {
        let height = box.width / aspect
        return StageRect(x: box.x, y: box.y + (box.height - height) / 2, width: box.width, height: height)
    }
    let width = box.height * aspect
    return StageRect(x: box.x + (box.width - width) / 2, y: box.y, width: width, height: box.height)
}

/// How far to shift a rectangle being dragged so that its left, middle or right lines up with
/// one of `xTargets`, and its top, middle or bottom with one of `yTargets`, when one is within
/// `threshold`; zero on an axis where nothing is close enough.
public func stageSnapOffset(for rect: StageRect, xTargets: [Double], yTargets: [Double], threshold: Double) -> (dx: Double, dy: Double) {
    func nearest(of edges: [Double], to targets: [Double]) -> Double {
        var best: Double?
        for edge in edges {
            for target in targets {
                let delta = target - edge
                if abs(delta) <= threshold, best == nil || abs(delta) < abs(best!) { best = delta }
            }
        }
        return best ?? 0
    }
    return (nearest(of: [rect.x, rect.midX, rect.maxX], to: xTargets), nearest(of: [rect.y, rect.midY, rect.maxY], to: yTargets))
}

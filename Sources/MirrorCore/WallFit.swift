import Foundation

/// How the wall's tiles share its window: the number of columns that gives the biggest pictures
/// with every tile, footer included, in view, and how tall each picture may be. The same rule
/// as the Windows app's (windows/MirrorCore/WallFit.cs).
public struct WallFit: Equatable {
    public var columns: Int
    /// The tallest a tile's picture may be. Never below `smallest`, so with many slots in a
    /// small window the tiles stay readable and the wall scrolls instead.
    public var pictureHeight: Double

    public init(columns: Int, pictureHeight: Double) {
        self.columns = columns
        self.pictureHeight = pictureHeight
    }

    /// Height of a portrait phone over its width, which tiles are planned around until a picture
    /// arrives; landscape phones fit easily in the same space.
    public static let portrait = 19.5 / 9

    /// - Parameters:
    ///   - count: tiles to place.
    ///   - width, height: the space for them, margins already taken off.
    ///   - spacing: between tiles, across and down.
    ///   - footer: the height under each picture (name, status, buttons).
    ///   - smallest: the shortest a picture is made.
    public static func best(count: Int, width: Double, height: Double, spacing: Double = 16, footer: Double = 52, smallest: Double = 160) -> WallFit {
        guard count > 0, width > 0, height > 0 else { return WallFit(columns: 1, pictureHeight: smallest) }
        var bestColumns = 1
        var bestHeight = 0.0
        for columns in 1...count {
            let rows = (count + columns - 1) / columns
            let columnWidth = (width - spacing * Double(columns - 1)) / Double(columns)
            let rowHeight = (height - spacing * Double(rows - 1)) / Double(rows) - footer
            let pictureHeight = min(columnWidth * portrait, rowHeight)
            if pictureHeight > bestHeight + 0.5 {
                bestHeight = pictureHeight
                bestColumns = columns
            }
        }
        let rows = (count + bestColumns - 1) / bestColumns
        let rowHeight = (height - spacing * Double(rows - 1)) / Double(rows) - footer
        return WallFit(columns: bestColumns, pictureHeight: max(smallest, rowHeight))
    }
}

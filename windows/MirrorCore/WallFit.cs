namespace MirrorWall.Core;

/// <summary>
/// How the wall's tiles share its window: the number of columns that gives the biggest pictures
/// with every tile, footer included, in view, and how tall each picture may be. The same rule
/// as the Mac app's (Sources/MirrorCore/WallFit.swift).
/// </summary>
/// <param name="Columns">Columns of tiles.</param>
/// <param name="PictureHeight">The tallest a tile's picture may be; never below the smallest
/// size, so with many slots in a small window the tiles stay readable and the wall scrolls.</param>
public readonly record struct WallFit(int Columns, double PictureHeight)
{
    /// <summary>Height of a portrait phone over its width, which tiles are planned around until a
    /// picture arrives; landscape phones fit easily in the same space.</summary>
    public const double Portrait = 19.5 / 9;

    public static WallFit Best(int count, double width, double height, double spacing = 16, double footer = 52, double smallest = 160)
    {
        if (count <= 0 || width <= 0 || height <= 0) return new WallFit(1, smallest);
        int bestColumns = 1;
        double bestHeight = 0;
        for (int columns = 1; columns <= count; columns++)
        {
            int rows = (count + columns - 1) / columns;
            double columnWidth = (width - spacing * (columns - 1)) / columns;
            double rowHeight = (height - spacing * (rows - 1)) / rows - footer;
            double pictureHeight = Math.Min(columnWidth * Portrait, rowHeight);
            if (pictureHeight > bestHeight + 0.5)
            {
                bestHeight = pictureHeight;
                bestColumns = columns;
            }
        }
        int bestRows = (count + bestColumns - 1) / bestColumns;
        double bestRowHeight = (height - spacing * (bestRows - 1)) / bestRows - footer;
        return new WallFit(bestColumns, Math.Max(smallest, bestRowHeight));
    }
}

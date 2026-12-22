namespace Bench.Core.Storage;

public readonly record struct TileRect(double X, double Y, double Width, double Height);

public readonly record struct Tile(int Index, TileRect Rect);

/// <summary>Squarified treemap (Bruls, Huizing, van Wijk). Keeps tiles close to square so areas compare fairly.</summary>
public static class Treemap
{
    /// <param name="weights">Positive weights in descending order.</param>
    public static List<Tile> Layout(IReadOnlyList<double> weights, double width, double height)
    {
        var tiles = new List<Tile>(weights.Count);
        var total = weights.Sum();
        if (total <= 0 || width <= 0 || height <= 0) return tiles;

        var scale = width * height / total;
        double x = 0, y = 0, w = width, h = height;
        var start = 0;
        while (start < weights.Count && weights[start] > 0)
        {
            var side = Math.Min(w, h);
            if (side <= 0) break;
            double sum = weights[start] * scale, max = sum, worst = Worst(sum, max, max, side);
            var end = start + 1;
            while (end < weights.Count && weights[end] > 0)
            {
                var area = weights[end] * scale;
                var next = Worst(sum + area, max, area, side);
                if (next > worst) break;
                sum += area;
                worst = next;
                end++;
            }

            var thickness = sum / side;
            var offset = 0.0;
            for (var i = start; i < end; i++)
            {
                var length = weights[i] * scale / thickness;
                tiles.Add(new Tile(i, w >= h
                    ? new TileRect(x, y + offset, thickness, length)
                    : new TileRect(x + offset, y, length, thickness)));
                offset += length;
            }

            if (w >= h) { x += thickness; w -= thickness; }
            else { y += thickness; h -= thickness; }
            start = end;
        }

        return tiles;
    }

    private static double Worst(double sum, double max, double min, double side)
    {
        var s2 = sum * sum;
        var side2 = side * side;
        return Math.Max(side2 * max / s2, s2 / (side2 * min));
    }
}

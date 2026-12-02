namespace YarnDesignEditor.Core;

// Automatic layout in a region (meeting of 2026-10-28; Junke, 2026-11-10): the user draws a region on a panel and picks
// a yarn type and a number, and the editor places that many yarns in the region, spread evenly, each where it has no
// warning. Where a yarn type should go on the body is not known, so the place comes from the user's region and the
// rules are the ones of YarnPlacement.Check and CheckCircuit.
public static class RegionFill
{
    // At most about this many places are tried in a region; each takes a full check of a yarn.
    const int MostPlaces = 400;

    // The control points of up to `count` yarns of `type`, with the length `type` has, in `region`, a closed polygon in
    // the plane of `panel`. The yarns are straight and parallel, along the longer side of the region's bounding box, as
    // in a yarn group, with the circuit in the middle. Fewer come back if the region has fewer places.
    // A place is a point of a grid over the region, the middle of a yarn. It counts if the whole yarn is in the region
    // and the yarn there has no problem, with `others`, the yarns already on the garment. The grid is 5 mm, or wider in a
    // large region, so that at most MostPlaces points are checked.
    // The places are spread evenly by k-means over the points that count (Lloyd's steps): each yarn takes the middle of
    // the points nearer to it than to any other yarn, until nothing moves. The start is the point nearest the middle of
    // them all, then in turn the point farthest from those chosen. Each yarn then goes to the point nearest its middle
    // where its circuit does not overlap one placed before it.
    public static List<List<Point2>> Places(IReadOnlyList<Panel> panels, Panel panel, IReadOnlyList<Point2> region, YarnType type, int count,
        IEnumerable<(YarnType Type, YarnCheck Check)> others)
    {
        List<(YarnType Type, YarnCheck Check)> rest = others.ToList();
        double minX = region.Min(p => p.X), maxX = region.Max(p => p.X), minY = region.Min(p => p.Y), maxY = region.Max(p => p.Y);
        bool alongX = maxX - minX >= maxY - minY;
        double ux = alongX ? 1 : 0, uy = alongX ? 0 : 1, half = type.Length / 2;
        double step = Math.Max(5, Math.Sqrt((maxX - minX) * (maxY - minY) / MostPlaces));

        var places = new List<(Point2 Middle, List<Point2> Controls, YarnCheck Check)>();
        // The grid is centred in the bounding box, so the places lie the same way on both sides of the region.
        int columns = Math.Max(1, (int)((maxX - minX) / step)), rows = Math.Max(1, (int)((maxY - minY) / step));
        double x0 = (minX + maxX - (columns - 1) * step) / 2, y0 = (minY + maxY - (rows - 1) * step) / 2;
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < columns; i++)
            {
                double x = x0 + i * step, y = y0 + j * step;
                Point2 start = new(x - ux * half, y - uy * half), end = new(x + ux * half, y + uy * half);
                if (!Panel.Inside(region, start) || !Panel.Inside(region, end) || PanelMapping.Locate2d(panel, start) == null)
                    continue;
                List<Point2> controls = YarnPath.Straight(start, end, type.Length);
                YarnCheck check = YarnPlacement.CheckCircuit(YarnPlacement.Check(panels, type, controls), type, rest);
                if (check.Problem == null)
                    places.Add((new Point2(x, y), controls, check));
            }
        int yarns = Math.Min(count, places.Count);
        if (yarns == 0)
            return new List<List<Point2>>();

        static double Squared(Point2 a, Point2 b) => (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);
        static Point2 Mean(IEnumerable<Point2> points) => new(points.Average(p => p.X), points.Average(p => p.Y));
        Point2 all = Mean(places.Select(p => p.Middle));
        var middles = new List<Point2> { places.MinBy(p => Squared(p.Middle, all)).Middle };
        while (middles.Count < yarns)
            middles.Add(places.MaxBy(p => middles.Min(m => Squared(p.Middle, m))).Middle);
        for (int round = 0; round < 50; round++)
        {
            List<Point2> moved = places.GroupBy(p => Enumerable.Range(0, yarns).MinBy(k => Squared(p.Middle, middles[k])))
                .OrderBy(g => g.Key).Select(g => Mean(g.Select(p => p.Middle))).ToList();
            // A yarn with no point nearer to it than to the others keeps its place: then fewer groups come back.
            if (moved.Count != yarns || moved.SequenceEqual(middles))
                break;
            middles = moved;
        }

        var placed = new List<(Point2 Middle, List<Point2> Controls, YarnCheck Check)>();
        foreach (Point2 middle in middles)
            foreach (var place in places.OrderBy(p => Squared(p.Middle, middle)))
                if (!placed.Contains(place) && YarnPlacement.CheckCircuit(place.Check, type, placed.Select(p => (type, p.Check))).Problem == null)
                {
                    placed.Add(place);
                    break;
                }
        // In reading order along the yarns' direction, so the result does not depend on the order of the steps above.
        return placed.OrderBy(p => alongX ? p.Middle.Y : p.Middle.X).ThenBy(p => alongX ? p.Middle.X : p.Middle.Y).Select(p => p.Controls).ToList();
    }
}

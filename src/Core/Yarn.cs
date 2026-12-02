using System.Runtime.CompilerServices;
using System.Text.Json;

namespace YarnDesignEditor.Core;

// An entry of the yarn library. Lengths are in millimetres along the yarn.
// CircuitCenter is measured from the start of the yarn. MaxStretch is the most the fabric under the yarn may be
// stretched along it, in percent (DESIGN.md M8). CircuitMaxStretch is the most the fabric under its circuit (FPC) may be
// stretched in any direction, in percent (meeting of 2026-10-28). Sources gives, for each value by its name in
// YarnLibrary.json ("length", "circuitLength", "circuitCenter", "minBendRadius", "maxStretch", "circuitMaxStretch"),
// where the value comes from. A source that starts with "PLACEHOLDER" marks a value to be replaced by the hardware team's.
public sealed record YarnType(string Id, string Name, double Length, double CircuitLength, double CircuitCenter, double MinBendRadius, double MaxStretch,
    double CircuitMaxStretch, IReadOnlyDictionary<string, string> Sources)
{
    public static readonly string[] ValueNames = { "length", "circuitLength", "circuitCenter", "minBendRadius", "maxStretch", "circuitMaxStretch" };

    public bool IsPlaceholder(string valueName) => Sources[valueName].StartsWith("PLACEHOLDER");

    // The shortest a yarn may be, in mm, for every type (hardware team, 2026-10-22: "for now"). There is no longest:
    // that depends only on the length of its wires.
    public const double MinLength = 30;

    // The shortest this yarn may be: MinLength, and at least its circuit.
    public double ShortestLength => Math.Max(MinLength, CircuitLength);

    // This type for one yarn of `length` mm, with its circuit in the middle. Each placed yarn has its own length, at
    // least ShortestLength, with no upper limit (Junke, 2026-10-15). The library's length is the default for a new yarn.
    // Callers check the length against ShortestLength first: it comes from the user.
    public YarnType WithLength(double length)
    {
        if (!(length >= ShortestLength))
            throw new ArgumentOutOfRangeException(nameof(length), $"A {Name} is at least {ShortestLength} mm long.");
        var sources = new Dictionary<string, string>(Sources) { ["length"] = "Set for this yarn. The library's value is the default." };
        return this with { Length = length, CircuitCenter = length / 2, Sources = sources };
    }

    // This yarn with its circuit centred `center` mm from its start, moved along the yarn by the user (Junke,
    // 2026-10-22). The whole circuit stays on the yarn. Callers check that first: it comes from the user or a file.
    public YarnType WithCircuitAt(double center)
    {
        if (!(center >= CircuitLength / 2 && center <= Length - CircuitLength / 2))
            throw new ArgumentOutOfRangeException(nameof(center), $"The circuit of a {Length} mm {Name} is centred {CircuitLength / 2} to {Length - CircuitLength / 2} mm from its start.");
        var sources = new Dictionary<string, string>(Sources) { ["circuitCenter"] = "Set for this yarn. The default is the middle of the yarn." };
        return this with { CircuitCenter = center, Sources = sources };
    }

    // Where the circuit of this yarn may be centred, mm from its start, nearest to `center`.
    public double CircuitWithin(double center) => Math.Clamp(center, CircuitLength / 2, Length - CircuitLength / 2);
}

// Yarns side by side in a rectangle, dense as in a woven patch such as the LED matrix of the Circuit2Yarn paper (Figure 10;
// Junke, 2026-10-15). The yarns of a group are stored as yarns with a group ID and their number in it.
public static class YarnGroup
{
    // Distances between the yarns of a group, middle to middle, in mm (Junke, 2026-10-22). The hardware team said yarns
    // may touch (2026-10-22); the yarn's width is not known yet, so the smallest distance is a PLACEHOLDER.
    public const double DefaultPitch = 3;
    public const double MinPitch = 1.5;

    // Where the circuit of yarn `index` of a group sits, mm from the start of its yarn. `type` has the group's length. In
    // the middle; but where the yarns are nearer than YarnPlacement.CircuitWidth, neighbouring circuits take turns at
    // places one circuit length and 2 mm apart along the yarns, so they do not overlap (Junke, 2026-10-22).
    public static double CircuitCenter(YarnType type, double pitch, int index)
    {
        int turns = (int)Math.Ceiling(YarnPlacement.CircuitWidth / pitch - 1e-9);
        return type.Length / 2 + (index % turns - (turns - 1) / 2.0) * (type.CircuitLength + 2);
    }

    // The control points of the yarns that fill the rectangle with corners a and b: straight yarns along its longer side
    // and as long as it, `pitch` mm apart, centred across the shorter side, numbered from its lower or left edge. They
    // all run the same way, toward +x or +y.
    public static List<List<Point2>> Layout(Point2 a, Point2 b, double pitch)
    {
        double minX = Math.Min(a.X, b.X), maxX = Math.Max(a.X, b.X), minY = Math.Min(a.Y, b.Y), maxY = Math.Max(a.Y, b.Y);
        bool alongX = maxX - minX >= maxY - minY;
        double length = alongX ? maxX - minX : maxY - minY, across = alongX ? maxY - minY : maxX - minX;
        int count = (int)Math.Floor(across / pitch + 1e-9) + 1;
        double first = (across - (count - 1) * pitch) / 2;
        return Enumerable.Range(0, count).Select(k =>
        {
            double offset = first + k * pitch;
            Point2 start = alongX ? new Point2(minX, minY + offset) : new Point2(minX + offset, minY);
            Point2 toward = alongX ? new Point2(maxX, minY + offset) : new Point2(minX + offset, maxY);
            return YarnPath.Straight(start, toward, length);
        }).ToList();
    }

    // The length of the yarns of a rectangle: its longer side.
    public static double Length(Point2 a, Point2 b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
}

// Yarns in rows and columns, placed as one (Junke, 2026-11-10): a line or a field of lights, for one. Each is a yarn of
// its own, and "Generate wires" joins them. It took the place of the yarn group as the way to place several yarns at
// once in the editor. A group fills a rectangle with long yarns side by side, so all its circuits lie in one row across
// the yarns: a tall, narrow rectangle gave a row of lights across it, not a column along it.
public static class YarnArray
{
    // The distance from circuit to circuit that the editor starts with, in mm: more than the shortest yarn, 30 mm, so
    // the yarns of a row do not lie on each other. PLACEHOLDER, the agent's choice.
    public const double DefaultSpacing = 40;

    // The control points of the yarns of an array around `middle`: `perRow` yarns in each of `perColumn` rows, `spacing`
    // mm from the middle of one to the middle of the next, along a row and from row to row. The rows run along
    // `direction`, a unit vector, and so does every yarn: straight, `length` mm long, with its middle on its place.
    // Row by row, each row from its start.
    public static List<List<Point2>> Layout(Point2 middle, Point2 direction, int perRow, int perColumn, double spacing, double length)
    {
        var yarns = new List<List<Point2>>();
        for (int row = 0; row < perColumn; row++)
            for (int k = 0; k < perRow; k++)
            {
                double along = (k - (perRow - 1) / 2.0) * spacing, across = (row - (perColumn - 1) / 2.0) * spacing;
                var at = new Point2(middle.X + direction.X * along - direction.Y * across, middle.Y + direction.Y * along + direction.X * across);
                yarns.Add(YarnPath.Straight(new Point2(at.X - direction.X * length / 2, at.Y - direction.Y * length / 2), at, length));
            }
        return yarns;
    }
}

public static class YarnLibrary
{
    // Reads YarnLibrary.json, which is embedded in this assembly.
    public static IReadOnlyList<YarnType> Load()
    {
        using Stream stream = typeof(YarnLibrary).Assembly.GetManifestResourceStream("YarnDesignEditor.Core.YarnLibrary.json")!;
        using JsonDocument json = JsonDocument.Parse(stream);
        return json.RootElement.GetProperty("yarnTypes").EnumerateArray()
            .Select(t => new YarnType(
                t.GetProperty("id").GetString()!,
                t.GetProperty("name").GetString()!,
                t.GetProperty("length").GetDouble(),
                t.GetProperty("circuitLength").GetDouble(),
                t.GetProperty("circuitCenter").GetDouble(),
                t.GetProperty("minBendRadius").GetDouble(),
                t.GetProperty("maxStretch").GetDouble(),
                t.GetProperty("circuitMaxStretch").GetDouble(),
                YarnType.ValueNames.ToDictionary(n => n, n => t.GetProperty(n + "Source").GetString()!)))
            .ToList();
    }
}

// The shape of a yarn instance: a smooth curve through control points, cut to the yarn length from the first point.
public static class YarnPath
{
    // Spacing of the points of a sampled path, in millimetres.
    public const double SampleStep = 1.0;

    // Spacing of the control points of a new path along a panel edge, in millimetres.
    public const double ControlSpacing = 40;

    // Distance of a new path from the panel outline, in millimetres. PLACEHOLDER until the fabrication method is known.
    public const double EdgeMargin = 5;

    // Samples the smooth curve through the control points (centripetal Catmull-Rom), about every `step` mm.
    // The curve passes through every control point. Repeated control points are ignored.
    public static List<Point2> Sample(IReadOnlyList<Point2> controls, double step)
    {
        var p = new List<Point2>();
        foreach (Point2 c in controls)
            if (p.Count == 0 || Distance(p[^1], c) > 1e-9)
                p.Add(c);
        if (p.Count < 2)
            return p;

        // Extra end points mirrored through the first and last control points.
        p.Insert(0, new Point2(2 * p[0].X - p[1].X, 2 * p[0].Y - p[1].Y));
        p.Add(new Point2(2 * p[^1].X - p[^2].X, 2 * p[^1].Y - p[^2].Y));

        var samples = new List<Point2> { p[1] };
        for (int i = 1; i + 2 < p.Count; i++)
        {
            Point2 p0 = p[i - 1], p1 = p[i], p2 = p[i + 1], p3 = p[i + 2];
            double t0 = 0;
            double t1 = t0 + Math.Sqrt(Distance(p0, p1));
            double t2 = t1 + Math.Sqrt(Distance(p1, p2));
            double t3 = t2 + Math.Sqrt(Distance(p2, p3));
            int n = Math.Max(1, (int)Math.Ceiling(Distance(p1, p2) / step));
            for (int k = 1; k <= n; k++)
            {
                double t = t1 + (t2 - t1) * k / n;
                Point2 a1 = Lerp(p0, p1, (t - t0) / (t1 - t0));
                Point2 a2 = Lerp(p1, p2, (t - t1) / (t2 - t1));
                Point2 a3 = Lerp(p2, p3, (t - t2) / (t3 - t2));
                Point2 b1 = Lerp(a1, a2, (t - t0) / (t2 - t0));
                Point2 b2 = Lerp(a2, a3, (t - t1) / (t3 - t1));
                samples.Add(Lerp(b1, b2, (t - t1) / (t2 - t1)));
            }
        }
        return samples;
    }

    public static double Length(IReadOnlyList<Point2> path)
    {
        double length = 0;
        for (int i = 0; i + 1 < path.Count; i++)
            length += Distance(path[i], path[i + 1]);
        return length;
    }

    // The part of a path from arc length `from` to arc length `to`. `to` must not exceed the path length,
    // apart from rounding: an end within 1e-9 mm of the path length is taken as the path end.
    public static List<Point2> Slice(IReadOnlyList<Point2> path, double from, double to)
    {
        const double rounding = 1e-9;
        var result = new List<Point2>();
        double walked = 0;
        for (int i = 0; i + 1 < path.Count; i++)
        {
            double segment = Distance(path[i], path[i + 1]);
            double next = walked + segment;
            if (result.Count == 0 && next >= from)
                result.Add(Lerp(path[i], path[i + 1], segment == 0 ? 0 : (from - walked) / segment));
            if (result.Count > 0 && next >= to)
            {
                result.Add(Lerp(path[i], path[i + 1], segment == 0 ? 0 : (to - walked) / segment));
                return result;
            }
            if (result.Count > 0)
                result.Add(path[i + 1]);
            walked = next;
        }
        if (to - walked > rounding || from - walked > rounding)
            throw new ArgumentOutOfRangeException(nameof(to), $"Slice end {to} is beyond the path length {walked}.");
        if (result.Count == 0)
            result.Add(path[^1]);
        result.Add(path[^1]);
        return result;
    }

    // Smallest turning radius along a sampled path and the index of the sample where it occurs,
    // from circles through points `span` samples apart.
    public static (double Radius, int Index) Sharpest(IReadOnlyList<Point2> path, int span = 3)
    {
        (double Radius, int Index) sharpest = (double.PositiveInfinity, 0);
        for (int i = span; i + span < path.Count; i++)
        {
            Point2 a = path[i - span], b = path[i], c = path[i + span];
            double cross = Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X));
            if (cross <= 1e-12)
                continue;
            double radius = Distance(a, b) * Distance(b, c) * Distance(c, a) / (2 * cross);
            if (radius < sharpest.Radius)
                sharpest = (radius, i);
        }
        return sharpest;
    }

    // Control points of a default path for a yarn: it starts at the point of the panel edge nearest to `start`,
    // runs inside the outline at a small distance from it, and goes in the direction of `toward`.
    // The path keeps EdgeMargin from the outline where it can. A yarn cannot bend tightly around a notch such as
    // the bottom of a V-neck, so if that path fails YarnPlacement.Check, 1, 1.5, and 2 times the minimum bend
    // radius are tried in turn. If no distance works, the path at EdgeMargin is returned and its check says why.
    public static List<Point2> AlongEdge(Panel panel, Point2 start, Point2 toward, YarnType type)
    {
        // The boundary loop of the 2D mesh nearest to start.
        List<Point2> outline = OutlineLoops(panel).MinBy(l => l.Min(q => Distance(q, start)))!;
        int n = outline.Count;

        // The loop runs counterclockwise or clockwise. The sign of its area tells which side of each edge is inside.
        double area = 0;
        for (int i = 0; i < n; i++)
            area += outline[i].X * outline[(i + 1) % n].Y - outline[(i + 1) % n].X * outline[i].Y;
        double side = area > 0 ? 1 : -1;

        List<Point2>? atEdgeMargin = null;
        foreach (double margin in new[] { EdgeMargin, type.MinBendRadius, 1.5 * type.MinBendRadius, 2 * type.MinBendRadius })
        {
            List<Point2> controls = PathAt(margin);
            atEdgeMargin ??= controls;
            // The margin is chosen by the shape of the path. The rule of the circuit's stretch (2026-10-28) would reject
            // every margin near a stretched edge and leave the path at EdgeMargin round a notch, so it does not count here.
            if (YarnPlacement.Check(new[] { panel }, type with { CircuitMaxStretch = double.PositiveInfinity }, controls).Problem == null)
                return controls;
        }
        return atEdgeMargin!;

        // Unit normal of edge ab, pointing into the panel.
        (double X, double Y) Inward(Point2 a, Point2 b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, l = Math.Sqrt(dx * dx + dy * dy);
            return (-side * dy / l, side * dx / l);
        }

        List<Point2> PathAt(double margin)
        {
            // Every edge moves `margin` inward. At a convex corner the two moved edges cross, and the path turns
            // at their crossing. At a notch they leave a gap, which an arc of radius `margin` around the corner closes.
            var offset = new List<Point2>();
            for (int i = 0; i < n; i++)
            {
                Point2 before = outline[(i - 1 + n) % n], here = outline[i], after = outline[(i + 1) % n];
                (double px, double py) = Inward(before, here);
                (double qx, double qy) = Inward(here, after);
                Point2 endBefore = new(here.X + px * margin, here.Y + py * margin);
                Point2 startAfter = new(here.X + qx * margin, here.Y + qy * margin);
                double ux = here.X - before.X, uy = here.Y - before.Y, vx = after.X - here.X, vy = after.Y - here.Y;
                double cross = ux * vy - uy * vx;
                if (side * cross >= 0)
                {
                    // Crossing of the two moved edges. Very sharp corners would put it far away, so cut them.
                    Point2 meet = startAfter;
                    if (Math.Abs(cross) > 1e-12)
                    {
                        double t = ((startAfter.X - endBefore.X) * vy - (startAfter.Y - endBefore.Y) * vx) / cross;
                        meet = new Point2(endBefore.X + t * ux, endBefore.Y + t * uy);
                    }
                    offset.Add(Distance(meet, here) <= 4 * margin ? meet : Lerp(endBefore, startAfter, 0.5));
                }
                else
                {
                    double a0 = Math.Atan2(py, px);
                    double sweep = Math.IEEERemainder(Math.Atan2(qy, qx) - a0, 2 * Math.PI);
                    int steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 18)));
                    for (int k = 0; k <= steps; k++)
                    {
                        double angle = a0 + sweep * k / steps;
                        offset.Add(new Point2(here.X + margin * Math.Cos(angle), here.Y + margin * Math.Sin(angle)));
                    }
                }
            }

            // Nearest point of the offset loop to start.
            int m = offset.Count, nearestSegment = 0;
            double nearestT = 0, nearestDistance = double.PositiveInfinity;
            for (int i = 0; i < m; i++)
            {
                Point2 a = offset[i], b = offset[(i + 1) % m];
                double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
                double t = l2 == 0 ? 0 : Math.Clamp(((start.X - a.X) * dx + (start.Y - a.Y) * dy) / l2, 0, 1);
                double d = Distance(start, Lerp(a, b, t));
                if (d < nearestDistance)
                    (nearestSegment, nearestT, nearestDistance) = (i, t, d);
            }

            // Walk along the offset loop both ways, 10 percent further than the yarn, so the smoothed curve is long enough.
            List<Point2> Walk(int direction)
            {
                var walk = new List<Point2> { Lerp(offset[nearestSegment], offset[(nearestSegment + 1) % m], nearestT) };
                int index = direction > 0 ? (nearestSegment + 1) % m : nearestSegment;
                for (int steps = 0; Length(walk) < type.Length * 1.1 && steps < m; steps++)
                {
                    walk.Add(offset[index]);
                    index = (index + direction + m) % m;
                }
                return walk;
            }
            List<Point2> forward = Walk(1), backward = Walk(-1);
            // Pick the way whose first part heads toward the mouse.
            double probe = Math.Min(20, type.Length);
            List<Point2> chosen = Distance(Slice(forward, 0, probe)[^1], toward) <= Distance(Slice(backward, 0, probe)[^1], toward) ? forward : backward;

            var controls = new List<Point2> { chosen[0] };
            double walked = Length(chosen);
            for (double d = ControlSpacing; d < walked; d += ControlSpacing)
                controls.Add(Slice(chosen, 0, d)[^1]);
            controls.Add(chosen[^1]);
            RoundBends(controls, type);
            return CutToLength(controls, type.Length);
        }
    }

    // Control points of a yarn from `start` toward `toward` that stays on the garment (DESIGN.md M3 and M6). It runs
    // straight and crosses every seam it reaches onto the panel sewn there. Where it comes closer than EdgeMargin to an
    // edge that is not sewn, it turns and follows that edge as in AlongEdge for the rest of its length, the way that
    // keeps it going forward, so it bends as little as it can. The bend is rounded. If the straight yarn stays clear
    // of every edge that is not sewn, this is Straight. `start` must be on one of the panels. The control points are in
    // the plane of the start panel, as for every yarn (YarnPlacement.Check).
    public static List<Point2> StraightInside(IReadOnlyList<Panel> panels, IReadOnlyList<Seam> seams, Point2 start, Point2 toward, YarnType type)
    {
        Panel panel = panels.First(p => PanelMapping.Locate2d(p, start) != null);
        double d = Distance(start, toward), ux = (toward.X - start.X) / d, uy = (toward.Y - start.Y) / d;
        Point2 At(double s) => new(start.X + ux * s, start.Y + uy * s);

        // Follow the straight yarn across seams, and find how far it runs before it comes within EdgeMargin of an
        // edge that is not sewn, or leaves a panel at such an edge.
        List<Point2> line = Enumerable.Range(0, (int)(type.Length / SampleStep) + 1).Select(k => At(k * SampleStep)).ToList();
        (List<YarnSection> sections, _) = YarnPlacement.Trace(panels, seams, panel, line);
        var freeEdges = new Dictionary<string, List<(Point2, Point2)>>();
        double clear = -1;
        YarnSection? stop = null;
        foreach (YarnSection section in sections)
        {
            if (!freeEdges.ContainsKey(section.Panel!.Id))
                freeEdges[section.Panel.Id] = FreeEdges(section.Panel, seams);
            double walked = section.Start;
            for (int j = 0; j < section.Points.Count && stop == null; j++)
            {
                if (j > 0)
                    walked += Distance(section.Points[j - 1], section.Points[j]);
                Point2 q = section.Points[j];
                // The first point of a later section is the seam point. As in YarnPlacement.Trace, it lies on the
                // panel's outline only to within rounding, so it is not tested for being on the panel. Tested, it was
                // sometimes just off the panel, and the yarn turned along the edge at the seam it had crossed (Junke's
                // check of 2026-10-15).
                bool seamPoint = j == 0 && section != sections[0];
                bool near = (!seamPoint && PanelMapping.Locate2d(section.Panel, q) == null)
                    || freeEdges[section.Panel.Id].Any(e => DistanceToSegment(q, e.Item1, e.Item2) < EdgeMargin);
                if (near)
                    stop = section;
                else
                    clear = walked;
            }
            if (stop != null)
                break;
        }
        if (stop == null)
            return Straight(start, toward, type.Length);
        if (clear <= 0)
            return AlongEdge(panel, start, toward, type);

        var controls = new List<Point2>();
        for (double s = 0; s < clear; s += ControlSpacing)
            controls.Add(At(s));
        // The edge part is made on the panel where the yarn turns, in that panel's plane, and brought back to the
        // plane of the start panel. Rounding the bend cuts the corner and makes the path shorter, so the edge part gets
        // one control spacing extra. The way along the edge is chosen toward a point far ahead on the straight line,
        // not toward `toward`: where the line meets the edge it can already be past `toward`, and the way back to it
        // would turn the yarn around.
        Transform2 map = stop.Transform;
        List<Point2> edge = AlongEdge(stop.Panel!, map.Apply(At(clear)), map.Apply(At(clear + type.Length)), type with { Length = type.Length - clear + ControlSpacing })
            .Select(map.Invert).ToList();
        // The edge path starts at the edge point nearest to where the straight part stops. Drop a straight control
        // point that is too close to it, so the curve does not kink there.
        if (controls.Count > 1 && Distance(controls[^1], edge[0]) < ControlSpacing / 2)
            controls.RemoveAt(controls.Count - 1);
        controls.AddRange(edge);
        RoundBends(controls, type);
        return CutToLength(controls, type.Length);
    }

    // Control points of a yarn from `start` to `end`, both on `panel`, along the shortest way between them that keeps
    // EdgeMargin from the panel's outline, like a string pulled tight. It runs straight and bends only where the outline
    // turns into the panel, such as at the armhole, and there it follows the outline. It ends at `end`. Used to place a
    // yarn of free length with its end point on its start panel (Junke, 2026-10-15: StraightInside gave the yarn a length
    // first and then turned it along the edge, so its end missed the end point).
    // A shortest way inside an outline bends only at the corners where the outline turns into the panel, so the way is
    // found over the points at the margin around those corners, by A* with straight lines that keep the margin. A yarn
    // cannot bend tightly round a notch such as the bottom of a V-neck, so as in AlongEdge, if the yarn fails
    // YarnPlacement.Check, 1, 1.5, and 2 times the minimum bend radius are tried as the margin in turn. If no margin
    // works, the first way found is returned, or the straight line if there is none, and its check says why.
    public static List<Point2> Inside(Panel panel, Point2 start, Point2 end, YarnType type)
    {
        List<Point2> outline = OutlineLoops(panel).MaxBy(l => l.Count)!;
        int n = outline.Count;
        double area = 0;
        for (int i = 0; i < n; i++)
            area += outline[i].X * outline[(i + 1) % n].Y - outline[(i + 1) % n].X * outline[i].Y;
        double side = area > 0 ? 1 : -1;
        List<(Point2 A, Point2 B)> edges = BoundaryEdges(panel).Select(e => (panel.Vertices2d[e.Item1], panel.Vertices2d[e.Item2])).ToList();
        // An end point nearer the outline than the margin cannot keep it: lines from it keep only what it has.
        double startClearance = edges.Min(e => DistanceToSegment(start, e.A, e.B)), endClearance = edges.Min(e => DistanceToSegment(end, e.A, e.B));

        List<Point2>? first = null;
        foreach (double margin in new[] { EdgeMargin, type.MinBendRadius, 1.5 * type.MinBendRadius, 2 * type.MinBendRadius })
        {
            if (Way(margin) is not List<Point2> way)
                continue;
            List<Point2> controls = ControlsOf(way);
            first ??= controls;
            // As in AlongEdge, the rule of the circuit's stretch does not choose the margin.
            if (YarnPlacement.Check(new[] { panel }, type with { Length = Length(Sample(controls, SampleStep)), CircuitMaxStretch = double.PositiveInfinity }, controls).Problem == null)
                return controls;
        }
        return first ?? new List<Point2> { start, end };

        // True if the straight line pq crosses no edge of the outline and keeps `clearance` from every edge. A line along
        // the margin keeps it only to within rounding, and a chord of the arc round a corner comes a little nearer, so 2
        // percent less is allowed.
        bool Free(Point2 p, Point2 q, double clearance)
        {
            clearance *= 0.98;
            double minX = Math.Min(p.X, q.X) - clearance, maxX = Math.Max(p.X, q.X) + clearance;
            double minY = Math.Min(p.Y, q.Y) - clearance, maxY = Math.Max(p.Y, q.Y) + clearance;
            foreach ((Point2 a, Point2 b) in edges)
            {
                if (Math.Max(a.X, b.X) < minX || Math.Min(a.X, b.X) > maxX || Math.Max(a.Y, b.Y) < minY || Math.Min(a.Y, b.Y) > maxY)
                    continue;
                if (SegmentsMeet(p, q, a, b) != null
                    || Math.Min(Math.Min(DistanceToSegment(p, a, b), DistanceToSegment(q, a, b)), Math.Min(DistanceToSegment(a, p, q), DistanceToSegment(b, p, q))) < clearance)
                    return false;
            }
            return true;
        }

        // The shortest way from start to end at `margin` from the outline, as a polyline, or null if there is none.
        List<Point2>? Way(double margin)
        {
            // Node 0 is start, node 1 is end, then the points at `margin` round each corner where the outline turns into
            // the panel, every 10 degrees, as in AlongEdge.
            var nodes = new List<Point2> { start, end };
            for (int i = 0; i < n; i++)
            {
                Point2 before = outline[(i - 1 + n) % n], here = outline[i], after = outline[(i + 1) % n];
                double ux = here.X - before.X, uy = here.Y - before.Y, vx = after.X - here.X, vy = after.Y - here.Y;
                if (side * (ux * vy - uy * vx) >= 0)
                    continue;
                (double px, double py) = Inward(before, here);
                (double qx, double qy) = Inward(here, after);
                double a0 = Math.Atan2(py, px);
                double sweep = Math.IEEERemainder(Math.Atan2(qy, qx) - a0, 2 * Math.PI);
                int steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 18)));
                for (int k = 0; k <= steps; k++)
                {
                    Point2 q = new(here.X + margin * Math.Cos(a0 + sweep * k / steps), here.Y + margin * Math.Sin(a0 + sweep * k / steps));
                    if (PanelMapping.Locate2d(panel, q) != null)
                        nodes.Add(q);
                }
            }
            double Required(int a, int b) => Math.Min(margin, Math.Min(a == 0 || b == 0 ? startClearance : margin, a == 1 || b == 1 ? endClearance : margin));

            var cost = Enumerable.Repeat(double.PositiveInfinity, nodes.Count).ToArray();
            var previous = new int[nodes.Count];
            var done = new bool[nodes.Count];
            var open = new PriorityQueue<int, double>();
            cost[0] = 0;
            open.Enqueue(0, Distance(start, end));
            while (open.TryDequeue(out int k, out _))
            {
                if (done[k])
                    continue;
                done[k] = true;
                if (k == 1)
                {
                    var way = new List<Point2>();
                    for (int at = 1; at != 0; at = previous[at])
                        way.Add(nodes[at]);
                    way.Add(start);
                    way.Reverse();
                    return way;
                }
                for (int j = 1; j < nodes.Count; j++)
                {
                    double through = cost[k] + Distance(nodes[k], nodes[j]);
                    if (done[j] || through >= cost[j] || !Free(nodes[k], nodes[j], Required(k, j)))
                        continue;
                    (cost[j], previous[j]) = (through, k);
                    open.Enqueue(j, through + Distance(nodes[j], end));
                }
            }
            return null;
        }

        // Control points along a way: its ends and the points where it turns by more than 15 degrees, and between them
        // evenly spaced points at most ControlSpacing apart. Where the way follows a curved outline it turns a little at
        // many points; the curve through the spaced points follows it.
        List<Point2> ControlsOf(List<Point2> way)
        {
            var kept = new List<int> { 0 };
            for (int i = 1; i + 1 < way.Count; i++)
            {
                double ax = way[i].X - way[i - 1].X, ay = way[i].Y - way[i - 1].Y, bx = way[i + 1].X - way[i].X, by = way[i + 1].Y - way[i].Y;
                double turn = Math.Abs(Math.Atan2(ax * by - ay * bx, ax * bx + ay * by));
                if (turn > Math.PI / 12)
                    kept.Add(i);
            }
            kept.Add(way.Count - 1);
            var controls = new List<Point2> { start };
            for (int k = 0; k + 1 < kept.Count; k++)
            {
                List<Point2> piece = way.GetRange(kept[k], kept[k + 1] - kept[k] + 1);
                double length = Length(piece);
                int parts = Math.Max(1, (int)Math.Ceiling(length / ControlSpacing));
                for (int p = 1; p <= parts; p++)
                    controls.Add(Slice(piece, 0, length * p / parts)[^1]);
            }
            return controls;
        }

        (double X, double Y) Inward(Point2 a, Point2 b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, l = Math.Sqrt(dx * dx + dy * dy);
            return (-side * dy / l, side * dx / l);
        }
    }

    // The boundary edges of a panel's 2D mesh that are not part of a seam side: the edges a yarn cannot cross.
    static List<(Point2, Point2)> FreeEdges(Panel panel, IReadOnlyList<Seam> seams)
    {
        // Each seam side of the panel with its bounding box grown by the tolerance, so most edges skip the full test.
        double t = YarnPlacement.SeamTolerance;
        var sides = seams.SelectMany(seam => new[] { seam.A, seam.B }).Where(side => side.PanelId == panel.Id)
            .Select(side => (side.Curve, MinX: side.Curve.Min(p => p.X) - t, MinY: side.Curve.Min(p => p.Y) - t, MaxX: side.Curve.Max(p => p.X) + t, MaxY: side.Curve.Max(p => p.Y) + t))
            .ToList();
        bool OnSeam(Point2 m) => sides.Any(side => m.X >= side.MinX && m.X <= side.MaxX && m.Y >= side.MinY && m.Y <= side.MaxY
            && SeamMapping.Project(side.Curve, m).Distance <= t);
        return BoundaryEdges(panel)
            .Select(e => (panel.Vertices2d[e.Item1], panel.Vertices2d[e.Item2]))
            .Where(e => !OnSeam(Lerp(e.Item1, e.Item2, 0.5)))
            .ToList();
    }

    internal static double DistanceToSegment(Point2 p, Point2 a, Point2 b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
        double t = l2 == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1);
        return Distance(p, Lerp(a, b, t));
    }

    // Where to aim a straight yarn from `start` on panel `from` so that it crosses seams toward `end` on another panel
    // `to` (DESIGN.md M6). Every chain of up to three seams from `from` to `to` is tried. Along a chain, `to` is laid
    // into the plane of `from` across each seam, turned about the crossing point as in YarnPlacement.Trace, and the
    // crossing points are moved to where the straight line to the laid end point meets each seam, until they settle.
    // A chain where this works aims the yarn through `end`, with Miss 0.
    // A yarn cannot always pass through `end`. So each single seam between `from` and `to` is also tried at crossing
    // points 5 mm apart, then 0.5 mm apart near the best, and gives the aim where the yarn, going on straight past the seam, passes nearest to `end`;
    // Miss is how near, in millimetres. Only crossing points count where the straight yarn stays inside `from` up to
    // the seam and inside `to` from the seam to its nearest point to `end`; otherwise it would leave `to`, for example
    // across the back neckline into the ribbing, before it comes near `end`. A first version had no such aim, and the yarn then headed the way the point
    // lies in the canvas, which could be onto another panel (Junke, 2026-10-09).
    // Every aim is checked by following the straight line with YarnPlacement.Trace: a straight line can meet another
    // seam first and take another way than its chain. An aim through `end` must arrive at `end`; a nearest aim must
    // cross onto `to` and stay there up to its nearest point to `end`. The aims through `end` come first, shortest first, then the nearest aims, nearest first.
    // Returns the first aim that passes, in the plane of `from`, or null if none does.
    public static (Point2 Aim, double Miss)? TowardAcross(IReadOnlyList<Panel> panels, IReadOnlyList<Seam> seams, Panel from, Point2 start, Panel to, Point2 end)
    {
        // Each step of a chain is a seam side of the panel the yarn is on, and the side sewn to it.
        var chains = new List<List<(SeamSide From, SeamSide To)>>();
        void Extend(List<(SeamSide From, SeamSide To)> chain, string panelId)
        {
            if (panelId == to.Id && chain.Count > 0)
            {
                chains.Add(chain);
                return;
            }
            if (chain.Count == 3)
                return;
            foreach (Seam seam in seams)
                foreach ((SeamSide a, SeamSide b) in new[] { (seam.A, seam.B), (seam.B, seam.A) })
                    if (a.PanelId == panelId && !chain.Exists(step => step.From == a || step.To == a))
                        Extend(chain.Append((a, b)).ToList(), b.PanelId);
        }
        Extend(new List<(SeamSide, SeamSide)>(), from.Id);

        Dictionary<string, Panel> byId = panels.ToDictionary(p => p.Id);
        // The outline of a panel as segments, found once per panel.
        var edges = new Dictionary<string, List<(Point2, Point2)>>();
        List<(Point2, Point2)> Edges(Panel panel)
        {
            if (!edges.ContainsKey(panel.Id))
                edges[panel.Id] = BoundaryEdges(panel).Select(e => (panel.Vertices2d[e.Item1], panel.Vertices2d[e.Item2])).ToList();
            return edges[panel.Id];
        }
        var through = new List<Point2>();
        var nearest = new List<(Point2 Aim, double Miss)>();
        foreach (List<(SeamSide From, SeamSide To)> chain in chains)
        {
            // The crossing point on each seam side, in the plane of that side's panel. First guess: the middle, or for a
            // single seam the point where the yarn passes nearest to `end`.
            List<Point2> crossings = chain.Select(step => Slice(step.From.Curve, 0, Length(step.From.Curve) / 2)[^1]).ToList();
            if (chain.Count == 1)
            {
                (SeamSide side, SeamSide sewn) = chain[0];
                double sideLength = Length(side.Curve);
                List<(Point2, Point2)> fromEdges = Edges(from), toEdges = Edges(byId[sewn.PanelId]);
                // True if segment pq crosses none of the edges. The 0.5 mm at each end are left out, where pq meets the seam.
                bool Inside(Point2 p, Point2 q, List<(Point2, Point2)> edges)
                {
                    double l = Distance(p, q);
                    if (l <= 1)
                        return true;
                    Point2 a = Lerp(p, q, 0.5 / l), b = Lerp(p, q, 1 - 0.5 / l);
                    return !edges.Any(e => SegmentsMeet(a, b, e.Item1, e.Item2) != null);
                }
                // The yarn crossing the seam `at` mm along the side: its aim, how near it passes to `end`, and the
                // crossing point. Null if the straight yarn leaves `from` before the seam or `to` before it is nearest.
                (Point2 Aim, double Miss, Point2 Crossing)? Try(double at)
                {
                    Point2 x = Slice(side.Curve, 0, at)[^1];
                    double dx = x.X - start.X, dy = x.Y - start.Y, dl = Math.Sqrt(dx * dx + dy * dy);
                    if (dl < 1e-9)
                        return null;
                    double ux = dx / dl, uy = dy / dl;
                    Transform2 hinge = YarnPlacement.Hinge(from, side, x, byId[sewn.PanelId], sewn, SeamMapping.Across(side, sewn, x));
                    Point2 target = hinge.Invert(end);
                    double along = (target.X - start.X) * ux + (target.Y - start.Y) * uy;
                    double miss = along <= dl ? Distance(target, x) : Math.Abs((target.Y - start.Y) * ux - (target.X - start.X) * uy);
                    double reach = Math.Max(along, dl + 1);
                    Point2 closest = new(start.X + ux * reach, start.Y + uy * reach);
                    if (!Inside(start, x, fromEdges) || !Inside(hinge.Apply(x), hinge.Apply(closest), toEdges))
                        return null;
                    return (closest, miss, x);
                }
                // Every 5 mm along the seam, then every 0.5 mm within 5 mm of the best, then every 0.05 mm within 0.5 mm
                // of the best: near a corner of the seam, a crossing point 1 mm away can move the yarn on `to` by
                // several millimetres. The ends of a seam are left out: a yarn crossing exactly there meets a corner,
                // not the next panel.
                (Point2 Aim, double Miss, Point2 Crossing)? best = null;
                double bestAt = 0;
                foreach (double at in Enumerable.Range(0, (int)((sideLength - 6) / 5) + 1).Select(k => 3 + k * 5.0))
                    if (Try(at) is var tried && tried != null && (best == null || tried.Value.Miss < best.Value.Miss))
                        (best, bestAt) = (tried, at);
                if (best != null)
                {
                    foreach (double step in new[] { 0.5, 0.05 })
                        foreach (double at in Enumerable.Range(-10, 21).Select(k => bestAt + k * step).Where(a => a >= 3 && a <= sideLength - 3).ToList())
                            if (Try(at) is var tried && tried != null && tried.Value.Miss < best.Value.Miss)
                                (best, bestAt) = (tried, at);
                    nearest.Add((best.Value.Aim, best.Value.Miss));
                    crossings[0] = best.Value.Crossing;
                }
            }

            Point2? aim = null;
            bool settled = false;
            for (int iteration = 0; iteration < 20 && !settled; iteration++)
            {
                // maps[i] takes the plane of `from` to the plane of the panel after i crossings.
                var maps = new List<Transform2> { Transform2.Identity };
                for (int i = 0; i < chain.Count; i++)
                    maps.Add(maps[i].Then(YarnPlacement.Hinge(byId[chain[i].From.PanelId], chain[i].From, crossings[i],
                        byId[chain[i].To.PanelId], chain[i].To, SeamMapping.Across(chain[i].From, chain[i].To, crossings[i]))));
                Point2 target = maps[^1].Invert(end);

                double moved = 0;
                aim = target;
                for (int i = 0; i < chain.Count && aim != null; i++)
                {
                    List<Point2> side = chain[i].From.Curve.Select(maps[i].Invert).ToList();
                    Point2? hit = null;
                    for (int k = 0; k + 1 < side.Count && hit == null; k++)
                        hit = SegmentsMeet(start, target, side[k], side[k + 1]);
                    if (hit == null)
                        aim = null;
                    else
                    {
                        Point2 onPanel = maps[i].Apply(hit.Value);
                        moved = Math.Max(moved, Distance(onPanel, crossings[i]));
                        crossings[i] = onPanel;
                    }
                }
                if (aim == null)
                    break;
                settled = moved < 0.01;
            }
            // Where the crossings do not settle, the last aim is not through `end`. Taken as one, it was refused when
            // followed, and the yarn went the long way round the body instead (Junke's check of 2026-10-15).
            if (aim != null && settled)
                through.Add(aim.Value);
        }

        // The straight line from start to `aim`, followed across seams, every 2 mm.
        List<YarnSection> Follow(Point2 aim)
        {
            double length = Distance(start, aim);
            int steps = Math.Max(1, (int)Math.Ceiling(length / 2));
            List<Point2> line = Enumerable.Range(0, steps + 1).Select(k => Lerp(start, aim, (double)k / steps)).ToList();
            return YarnPlacement.Trace(panels, seams, from, line).Sections;
        }
        // Each aim is followed, shortest first, and the first that ends within 1 mm of `end` is taken. Before, every aim
        // through `end` came before every nearest aim, so a yarn from the front's right side to the middle of the back
        // went round the other side of the body, 624 mm, when the near way of 369 mm missed `end` only in the model
        // (Junke's check of 2026-10-15). If no aim ends within 1 mm, the one that ends nearest is taken, with that
        // distance as its miss. A nearest aim must cross only its one seam.
        (Point2 Aim, double Miss)? bestAim = null;
        foreach ((Point2 aim, bool single) in through.Select(a => (a, false)).Concat(nearest.Select(n => (n.Aim, true))).OrderBy(c => Distance(start, c.Item1)))
        {
            List<YarnSection> sections = Follow(aim);
            if (sections[^1].Panel != to || (single && sections.Count != 2))
                continue;
            double miss = Distance(sections[^1].Points[^1], end);
            if (miss < 1)
                return (aim, 0);
            if (bestAim == null || miss < bestAim.Value.Miss)
                bestAim = (aim, miss);
        }
        return bestAim;
    }

    // The point where segments pq and ab meet, ends included, or null.
    internal static Point2? SegmentsMeet(Point2 p, Point2 q, Point2 a, Point2 b)
    {
        double rx = q.X - p.X, ry = q.Y - p.Y, sx = b.X - a.X, sy = b.Y - a.Y, denominator = rx * sy - ry * sx;
        if (denominator == 0)
            return null;
        double t = ((a.X - p.X) * sy - (a.Y - p.Y) * sx) / denominator, u = ((a.X - p.X) * ry - (a.Y - p.Y) * rx) / denominator;
        return t >= 0 && t <= 1 && u >= 0 && u <= 1 ? new Point2(p.X + t * rx, p.Y + t * ry) : null;
    }

    // Drops the control points past the end of the yarn, so every control point lies on the yarn and its end is not
    // bent toward a point it never reaches. The last control point is then the end of the yarn. The curve through
    // fewer points can come out a little shorter, so the end point moves out along the yarn until it is long enough.
    static List<Point2> CutToLength(List<Point2> controls, double length)
    {
        List<Point2> curve = Sample(controls, SampleStep);
        if (Length(curve) <= length)
            return controls;

        // The curve passes through every control point in order. Keep those well before the end.
        var cut = new List<Point2> { controls[0] };
        double walked = 0;
        int sample = 0;
        for (int k = 1; k < controls.Count; k++)
        {
            while (sample < curve.Count - 1 && Distance(curve[sample], controls[k]) > 1e-9)
            {
                walked += Distance(curve[sample], curve[sample + 1]);
                sample++;
            }
            if (walked >= length - ControlSpacing / 4)
                break;
            cut.Add(controls[k]);
        }
        cut.Add(Slice(curve, 0, length)[^1]);
        ReachLength(cut, length);
        return cut;
    }

    // The control points of a yarn given a new length: the points past its end are dropped, or its end moves out until
    // the curve is long enough (Junke, 2026-10-15: the length of a placed yarn can be changed).
    public static List<Point2> FitToLength(IReadOnlyList<Point2> controls, double length)
    {
        List<Point2> fitted = CutToLength(controls.ToList(), length);
        ReachLength(fitted, length);
        return fitted;
    }

    // Moves the last control point out along the last segment until the curve through the control points is at least
    // `length` long, so the yarn fits on it. A curve with fewer or other control points, or pulled straighter, can come
    // out shorter than the yarn it held (Junke, 2026-10-15: a yarn dragged straight was reported too short).
    public static void ReachLength(List<Point2> controls, double length)
    {
        for (int i = 0; i < 10; i++)
        {
            double shortBy = length - Length(Sample(controls, SampleStep));
            if (shortBy <= 0)
                break;
            Point2 a = controls[^2], b = controls[^1];
            double d = Distance(a, b);
            controls[^1] = new Point2(b.X + (b.X - a.X) / d * shortBy, b.Y + (b.Y - a.Y) / d * shortBy);
        }
    }

    // Removes the inner control point nearest to the sharpest bend of the yarn until no bend is sharper than the yarn
    // allows. A control point on a corner makes the curve bend sharply there; removing it rounds the corner inward.
    static void RoundBends(List<Point2> controls, YarnType type)
    {
        while (controls.Count > 2)
        {
            List<Point2> curve = Sample(controls, SampleStep);
            List<Point2> yarn = Length(curve) > type.Length ? Slice(curve, 0, type.Length) : curve;
            (double radius, int index) = Sharpest(yarn);
            if (radius >= type.MinBendRadius)
                break;
            int nearest = Enumerable.Range(1, controls.Count - 2).MinBy(i => Distance(controls[i], yarn[index]));
            controls.RemoveAt(nearest);
        }
    }

    // The control points with a new one at the point of the curve nearest to p, between the two control points the
    // curve passes on either side of it. The new point lies on the curve, so the shape barely changes.
    public static List<Point2> InsertControl(IReadOnlyList<Point2> controls, Point2 p)
    {
        List<Point2> curve = Sample(controls, SampleStep);
        // Not the first or last sample: they are the end points, and a second point on an end adds nothing.
        int nearest = Enumerable.Range(1, curve.Count - 2).MinBy(i => Distance(curve[i], p));
        // The curve passes through every control point in order. Count those at or before the nearest sample.
        int before = 0, sample = 0;
        foreach (Point2 c in controls)
        {
            while (sample < curve.Count - 1 && Distance(curve[sample], c) > 1e-9)
                sample++;
            if (sample > nearest)
                break;
            before++;
        }
        var inserted = controls.ToList();
        inserted.Insert(Math.Clamp(before, 1, controls.Count - 1), curve[nearest]);
        return inserted;
    }

    // Control points of a straight yarn of `length` mm from start toward `toward`, ControlSpacing apart,
    // so the yarn can be bent by dragging them like a yarn along an edge.
    public static List<Point2> Straight(Point2 start, Point2 toward, double length)
    {
        double d = Distance(start, toward);
        double ux = (toward.X - start.X) / d, uy = (toward.Y - start.Y) / d;
        int segments = Math.Max(1, (int)Math.Round(length / ControlSpacing));
        return Enumerable.Range(0, segments + 1)
            .Select(k => new Point2(start.X + ux * length * k / segments, start.Y + uy * length * k / segments))
            .ToList();
    }

    // Moves control point `index` toward `target` like pulling a string of fixed length whose far end is held: the
    // distance between neighbouring control points stays the same. Dragging the start holds the end. Dragging any other
    // point holds the start (Junke, 2026-10-15: dragging the end of a yarn moved its start too, sometimes off its
    // panel). The points between the held end and the dragged point bend so it reaches the target, found by reaching
    // back and forth along them (FABRIK). If the string is too short to reach, they line up toward the target and the
    // point stops where the string ends. The points past the dragged point follow it. A pull can make the curve through
    // the points straighter and so shorter than the yarn of `length` mm, so the end that is not held then moves out
    // until the yarn fits again.
    public static List<Point2> Pull(IReadOnlyList<Point2> controls, int index, Point2 target, double length)
    {
        if (index == 0)
        {
            List<Point2> pulled = Pull(controls.Reverse().ToList(), controls.Count - 1, target, length);
            pulled.Reverse();
            return pulled;
        }
        double[] lengths = Enumerable.Range(0, controls.Count - 1).Select(j => Distance(controls[j], controls[j + 1])).ToArray();
        // The point `length` from `from`, in the direction of `toward`.
        static Point2 Toward(Point2 from, Point2 toward, double length)
        {
            double dx = toward.X - from.X, dy = toward.Y - from.Y, d = Math.Sqrt(dx * dx + dy * dy);
            return d == 0 ? new Point2(from.X + length, from.Y) : new Point2(from.X + dx / d * length, from.Y + dy / d * length);
        }

        var moved = controls.ToList();
        Point2 held = controls[0];
        if (Distance(held, target) >= lengths.Take(index).Sum())
            for (int j = 1; j <= index; j++)
                moved[j] = Toward(moved[j - 1], target, lengths[j - 1]);
        else
            for (int iteration = 0; iteration < 50 && Distance(moved[index], target) > 1e-6; iteration++)
            {
                moved[index] = target;
                for (int j = index - 1; j >= 0; j--)
                    moved[j] = Toward(moved[j + 1], moved[j], lengths[j]);
                moved[0] = held;
                for (int j = 1; j <= index; j++)
                    moved[j] = Toward(moved[j - 1], moved[j], lengths[j - 1]);
            }
        for (int j = index + 1; j < moved.Count; j++)
            moved[j] = Toward(moved[j - 1], moved[j], lengths[j - 1]);
        ReachLength(moved, length);
        return moved;
    }

    // The point of a panel's outline nearest to p, and its distance from p.
    public static (Point2 Point, double Distance) NearestOnOutline(Panel panel, Point2 p)
    {
        (Point2 Point, double Distance) best = (p, double.PositiveInfinity);
        foreach ((int ia, int ib) in BoundaryEdges(panel))
        {
            Point2 a = panel.Vertices2d[ia], b = panel.Vertices2d[ib];
            double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
            double t = l2 == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1);
            Point2 q = Lerp(a, b, t);
            double d = Distance(p, q);
            if (d < best.Distance)
                best = (q, d);
        }
        return best;
    }

    // The boundary edges of the panel's 2D mesh, chained into closed loops of points.
    internal static List<List<Point2>> OutlineLoops(Panel panel)
    {
        var neighbours = new Dictionary<int, List<int>>();
        foreach ((int a, int b) in BoundaryEdges(panel))
        {
            neighbours.TryAdd(a, new List<int>());
            neighbours.TryAdd(b, new List<int>());
            neighbours[a].Add(b);
            neighbours[b].Add(a);
        }
        var loops = new List<List<Point2>>();
        var visited = new HashSet<int>();
        foreach (int first in neighbours.Keys)
        {
            if (visited.Contains(first))
                continue;
            var loop = new List<Point2>();
            int previous = -1, current = first;
            while (visited.Add(current))
            {
                loop.Add(panel.Vertices2d[current]);
                int next = neighbours[current][0] == previous ? neighbours[current][1] : neighbours[current][0];
                previous = current;
                current = next;
            }
            loops.Add(loop);
        }
        return loops;
    }

    internal static IEnumerable<(int, int)> BoundaryEdges(Panel panel)
    {
        var edgeUse = new Dictionary<(int, int), int>();
        int[] tri = panel.Triangles;
        for (int t = 0; t < tri.Length; t += 3)
            for (int k = 0; k < 3; k++)
            {
                int a = tri[t + k], b = tri[t + (k + 1) % 3];
                var key = (Math.Min(a, b), Math.Max(a, b));
                edgeUse[key] = edgeUse.GetValueOrDefault(key) + 1;
            }
        return edgeUse.Where(e => e.Value == 1).Select(e => e.Key);
    }

    static double Distance(Point2 a, Point2 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    static Point2 Lerp(Point2 a, Point2 b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
}

// Maps points of one plane to another: (x, y) goes to (Xx x + Yx y + Dx, Xy x + Yy y + Dy).
// A yarn's control points are in the plane of the panel it starts on. The part of the yarn past a seam lies on another
// panel, and a Transform2 maps it from the yarn's plane to that panel's plane (DESIGN.md M6).
public readonly record struct Transform2(double Xx, double Xy, double Yx, double Yy, double Dx, double Dy)
{
    public static readonly Transform2 Identity = new(1, 0, 0, 1, 0, 0);

    public Point2 Apply(Point2 p) => new(Xx * p.X + Yx * p.Y + Dx, Xy * p.X + Yy * p.Y + Dy);

    public Point2 Invert(Point2 q)
    {
        double det = Xx * Yy - Yx * Xy, x = q.X - Dx, y = q.Y - Dy;
        return new Point2((Yy * x - Yx * y) / det, (-Xy * x + Xx * y) / det);
    }

    // This map followed by `next`.
    public Transform2 Then(Transform2 next) => new(
        next.Xx * Xx + next.Yx * Xy, next.Xy * Xx + next.Yy * Xy,
        next.Xx * Yx + next.Yx * Yy, next.Xy * Yx + next.Yy * Yy,
        next.Xx * Dx + next.Yx * Dy + next.Dx, next.Xy * Dx + next.Yy * Dy + next.Dy);
}

// The part of a yarn on one panel. Points are in the panel's plane, from where the yarn comes onto the panel to where
// it leaves it, including the points on the seams. Transform maps the yarn's plane to the panel's plane. Start is the
// length along the yarn where the section begins. Panel is null when the yarn starts off every panel.
public sealed record YarnSection(Panel? Panel, Transform2 Transform, List<Point2> Points, double Start);

// Result of checking a yarn.
// Path is the yarn shape in the yarn's own plane: the first Length mm of the curve through the control points, or the
// whole curve if it is shorter. Sections are the parts of Path on each panel, in order, in the panels' planes; a yarn
// that does not cross a seam has one section. After the yarn leaves a panel at an edge that is not sewn, the rest of
// it stays in the last section, off the panel. Panel is the panel the yarn starts on, or null. Problem says why the
// yarn cannot be made, or is null. Where is the place of the problem in a panel's plane, for a warning marker, or null.
public sealed record YarnCheck(List<Point2> Path, Panel? Panel, string? Problem, Point2? Where, List<YarnSection> Sections);

public static class YarnPlacement
{
    public const string OutsideProblem = "The yarn may leave a panel only through a seam.";

    public const string KeepOutProblem = "The yarn goes into a keep-out region. Move the yarn, or delete the region.";

    // How wide a circuit (FPC) is, in mm. The hardware team said only that it is 1 to 2 mm thicker than the wires
    // (2026-10-22), so this is a PLACEHOLDER (Junke, 2026-10-22). Two circuits whose middle lines come nearer overlap,
    // and a wire keeps this far from a circuit.
    public const double CircuitWidth = 2;

    public const string CircuitOverlapProblem = "Its circuit (FPC) overlaps the circuit of another yarn. Drag one of the circuits along its yarn.";

    // The parts of a yarn's circuit on each panel the yarn lies on, in the panels' planes, as the canvas draws them. A
    // path that is too short may end before or inside the circuit.
    public static List<(Panel? Panel, List<Point2> Points)> CircuitParts(YarnCheck check, YarnType type)
    {
        double length = YarnPath.Length(check.Path), half = type.CircuitLength / 2;
        double from = Math.Min(type.CircuitCenter - half, length), to = Math.Min(type.CircuitCenter + half, length);
        var parts = new List<(Panel?, List<Point2>)>();
        foreach (YarnSection section in check.Sections)
        {
            double a = Math.Max(from - section.Start, 0), b = Math.Min(to - section.Start, YarnPath.Length(section.Points));
            if (b > a)
                parts.Add((section.Panel, YarnPath.Slice(section.Points, a, b)));
        }
        return parts;
    }

    // The check of a yarn with the rule of its circuit (FPC) between yarns: yarns may touch, cross, and overlap, but their
    // circuits may not (hardware team, 2026-10-22). Two circuits overlap where their middle lines come nearer than
    // CircuitWidth on one panel. A yarn that already has a problem keeps it. That the circuit is rigid is part of Check.
    public static YarnCheck CheckCircuit(YarnCheck check, YarnType type, IEnumerable<(YarnType Type, YarnCheck Check)> others)
    {
        if (check.Problem != null)
            return check;
        List<(Panel? Panel, List<Point2> Points)> mine = CircuitParts(check, type).Where(part => part.Panel != null).ToList();
        foreach ((YarnType otherType, YarnCheck otherCheck) in others)
            foreach ((Panel? panel, List<Point2> theirs) in CircuitParts(otherCheck, otherType))
                foreach ((Panel? _, List<Point2> part) in mine.Where(m => m.Panel == panel))
                    for (int i = 0; i + 1 < part.Count; i++)
                        for (int j = 0; j + 1 < theirs.Count; j++)
                        {
                            Point2 a = part[i], b = part[i + 1], c = theirs[j], d = theirs[j + 1];
                            double near = YarnPath.SegmentsMeet(a, b, c, d) != null ? 0 : Math.Min(
                                Math.Min(YarnPath.DistanceToSegment(a, c, d), YarnPath.DistanceToSegment(b, c, d)),
                                Math.Min(YarnPath.DistanceToSegment(c, a, b), YarnPath.DistanceToSegment(d, a, b)));
                            if (near < CircuitWidth)
                                return check with { Problem = CircuitOverlapProblem, Where = a };
                        }
        return check;
    }

    // A point of a panel edge this close (mm) to a seam side is on that seam.
    public const double SeamTolerance = 0.5;

    // A panel narrower than this on average (mm) is a band, such as the neck ribbing. Its average width is twice its
    // area over its perimeter: 15 and 18 mm for the ribbing of the samples, 103 mm or more for every other panel.
    public const double BandWidth = 30;

    // The seams a yarn may cross: every seam that does not join a band. A yarn does not go onto a band; at a band's
    // seam it meets an ordinary edge, so a yarn placed toward the neckline runs along it and not into the ribbing
    // (Junke, 2026-10-09). Bands are found by their shape, not their name: the ribbing of the second sample is named
    // "Pattern_233998".
    public static List<Seam> CrossableSeams(IReadOnlyList<Panel> panels, IReadOnlyList<Seam> seams)
    {
        var bands = new HashSet<string>();
        foreach (Panel panel in panels)
        {
            double area = 0;
            for (int t = 0; t < panel.Triangles.Length; t += 3)
            {
                Point2 a = panel.Vertices2d[panel.Triangles[t]], b = panel.Vertices2d[panel.Triangles[t + 1]], c = panel.Vertices2d[panel.Triangles[t + 2]];
                area += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y)) / 2;
            }
            List<Point2> outline = YarnPath.OutlineLoops(panel).MaxBy(l => l.Count)!;
            double perimeter = YarnPath.Length(outline.Append(outline[0]).ToList());
            if (2 * area / perimeter < BandWidth)
                bands.Add(panel.Id);
        }
        return seams.Where(s => !bands.Contains(s.A.PanelId) && !bands.Contains(s.B.PanelId)).ToList();
    }

    // Checks every rule for a yarn on the garment: it leaves a panel only through a seam (DESIGN.md M6), it is long
    // enough, no bend is sharper than the yarn allows, the fabric under its circuit (FPC) hardly stretches, and the fabric
    // under it is not stretched along it more than the yarn allows (DESIGN.md M8). A yarn that breaks a rule is kept,
    // with a warning.
    // `seams` are the seams the yarn may cross. Without them, the yarn must lie inside the panel it starts on.
    // A yarn that ends on the panel it starts on, in that panel's plane, crosses no seam, as when it is placed with its
    // end point on the start panel (Junke, 2026-10-15). A yarn along the armhole of the front, bent a little past it by a
    // drag, went on onto the sleeve with its control points, and could not be edited back on the front. Now it stays on
    // the front, with a warning where it leaves it.
    public static YarnCheck Check(IEnumerable<Panel> panels, YarnType type, IReadOnlyList<Point2> controls, IReadOnlyList<Seam>? seams = null)
    {
        List<Point2> curve = YarnPath.Sample(controls, YarnPath.SampleStep);
        double available = YarnPath.Length(curve);
        // Summing many short segments can come out a hair under the yarn length, for example 199.9999999 mm for a
        // straight 200 mm yarn. That is not a problem, so the length check allows for rounding.
        const double rounding = 1e-6;
        bool tooShort = available < type.Length - rounding;
        // The circuit (FPC) is rigid (hardware team, 2026-10-22), so the yarn runs straight along it: from its point at the
        // circuit's start to the first point of the curve one circuit length away in a straight line, whatever the curve
        // through the control points does in between. The wires next to it bend instead, and the bend check below judges
        // them. Before, the curve bent the circuit and a check warned, and dragging a control point bent it too easily
        // (Junke, 2026-10-22). The control points do not change. The straight line is shorter than the curve it
        // replaces, so the yarn reaches a little further along the curve; where the curve ends first, its last step goes
        // on straight, as YarnPath.ReachLength does, so the yarn keeps its length.
        static double Distance(Point2 p, Point2 q) => Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y));
        List<Point2> shaped = curve;
        double circuitStart = type.CircuitCenter - type.CircuitLength / 2;
        if (circuitStart < available)
        {
            List<Point2> head = YarnPath.Slice(curve, 0, circuitStart), rest = YarnPath.Slice(curve, circuitStart, available);
            Point2 a = head[^1];
            int k = rest.FindIndex(p => Distance(p, a) >= type.CircuitLength);
            if (k > 0)
            {
                // The point of segment rest[k - 1] to rest[k] at the circuit's length from a.
                Point2 p = rest[k - 1], q = rest[k];
                double dx = q.X - p.X, dy = q.Y - p.Y, fx = p.X - a.X, fy = p.Y - a.Y;
                double qa = dx * dx + dy * dy, qb = 2 * (fx * dx + fy * dy), qc = fx * fx + fy * fy - type.CircuitLength * type.CircuitLength;
                double t = (-qb + Math.Sqrt(qb * qb - 4 * qa * qc)) / (2 * qa);
                Point2 b = new(p.X + t * dx, p.Y + t * dy);
                int steps = Math.Max(1, (int)Math.Ceiling(type.CircuitLength / YarnPath.SampleStep));
                shaped = head.Concat(Enumerable.Range(1, steps).Select(i => new Point2(a.X + (b.X - a.X) * i / steps, a.Y + (b.Y - a.Y) * i / steps)))
                    .Concat(rest.Skip(k)).ToList();
            }
        }
        double shapedLength = YarnPath.Length(shaped);
        if (!tooShort && shapedLength < type.Length)
        {
            Point2 p = shaped[^2], q = shaped[^1];
            double step = Distance(p, q), more = type.Length - shapedLength;
            shaped.Add(new Point2(q.X + (q.X - p.X) / step * more, q.Y + (q.Y - p.Y) / step * more));
        }
        List<Point2> path = YarnPath.Length(shaped) <= type.Length ? shaped : YarnPath.Slice(shaped, 0, type.Length);

        List<Panel> all = panels.ToList();
        Panel? panel = all.FirstOrDefault(p => PanelMapping.Locate2d(p, path[0]) != null);
        if (panel == null)
            return new YarnCheck(path, null, OutsideProblem, path[0], new List<YarnSection> { new(null, Transform2.Identity, path, 0) });
        bool endsOnStart = PanelMapping.Locate2d(panel, path[^1]) != null;
        (List<YarnSection> sections, Point2? exit) = Trace(all, endsOnStart ? Array.Empty<Seam>() : seams ?? Array.Empty<Seam>(), panel, path);
        if (exit != null)
            return new YarnCheck(path, panel, OutsideProblem, exit, sections);
        if (tooShort)
            return new YarnCheck(path, panel, $"The path is {available:F0} mm long, shorter than the {type.Length:F0} mm yarn. Drag its points further apart.", sections[^1].Points[^1], sections);
        (double radius, int index) = YarnPath.Sharpest(path);
        if (radius < type.MinBendRadius)
        {
            double at = YarnPath.Length(path.Take(index + 1).ToList());
            YarnSection section = sections.Last(sec => sec.Start <= at);
            return new YarnCheck(path, panel, $"The yarn bends too sharply: radius {radius:F1} mm, minimum {type.MinBendRadius:F0} mm.", section.Transform.Apply(path[index]), sections);
        }

        // No part of a yarn may lie in a keep-out region the user drew on a panel (Junke, 2026-11-10).
        foreach (YarnSection section in sections)
            if (section.Panel!.KeepOut.Count > 0 && section.Points.FindIndex(section.Panel.InKeepOut) is int inRegion && inRegion >= 0)
                return new YarnCheck(path, panel, KeepOutProblem, section.Points[inRegion], sections);

        (double circuitMost, Point2 circuitAt) = CircuitStretch(sections, type);
        if (circuitMost > type.CircuitMaxStretch)
            return new YarnCheck(path, panel, $"The fabric under the circuit (FPC) stretches {circuitMost:F1}%. A circuit cannot stretch; at most {type.CircuitMaxStretch:0.#}% is allowed. \"Fit circuit\" moves it along the yarn to a place that fits.", circuitAt, sections);

        // The stretch of the fabric along the yarn, at the middle of each step of the yarn, in the draped garment.
        // A step that starts or ends on a seam can have its middle just off the panel by rounding; it is left out.
        double most = double.NegativeInfinity;
        Point2 mostAt = default;
        foreach (YarnSection section in sections)
            for (int i = 0; i + 1 < section.Points.Count; i++)
            {
                Point2 a = section.Points[i], b = section.Points[i + 1];
                Point2 middle = new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
                if (a == b || PanelMapping.Locate2d(section.Panel!, middle) is not MeshPoint located)
                    continue;
                double along = Stretch.Along(section.Panel!, located.Triangle, b.X - a.X, b.Y - a.Y);
                if (along > most)
                    (most, mostAt) = (along, middle);
            }
        if (most > type.MaxStretch)
            return new YarnCheck(path, panel, $"The fabric here stretches {most:F0}% along the yarn. The yarn allows {type.MaxStretch:F0}%.", mostAt, sections);
        return new YarnCheck(path, panel, null, null, sections);
    }

    // How much the fabric under a yarn's circuit (FPC) stretches: the most, and where, in a panel's plane. A circuit cannot
    // stretch at all, while the wires between circuits can (meeting of 2026-10-28). The circuit's footprint,
    // CircuitLength long and CircuitWidth wide, is sampled every half millimetre along its middle line and along both of
    // its sides. The largest stretch in any direction counts, the most over all poses, since a rigid circuit is harmed by
    // stretch in every direction. The triangles are about as long as the circuit, so the footprint can lie on several of
    // them. The circuit is straight (Check), so one direction gives its sides. Parts off every panel are left out; with no
    // part on a panel, the most is negative infinity.
    public static (double Most, Point2 At) CircuitStretch(IReadOnlyList<YarnSection> sections, YarnType type)
    {
        double most = double.NegativeInfinity;
        Point2 at = default;
        double from = type.CircuitCenter - type.CircuitLength / 2, to = type.CircuitCenter + type.CircuitLength / 2;
        foreach (YarnSection section in sections)
        {
            if (section.Panel == null)
                continue;
            double a = Math.Max(from - section.Start, 0), b = Math.Min(to - section.Start, YarnPath.Length(section.Points));
            if (b - a < 1e-9)
                continue;
            List<Point2> line = YarnPath.Slice(section.Points, a, b);
            double lineLength = YarnPath.Length(line);
            if (lineLength < 1e-9)
                continue;
            double nx = -(line[^1].Y - line[0].Y) / lineLength, ny = (line[^1].X - line[0].X) / lineLength;
            int samples = (int)Math.Ceiling(lineLength / 0.5);
            for (int k = 0; k <= samples; k++)
            {
                Point2 middle = YarnPath.Slice(line, 0, lineLength * k / samples)[^1];
                foreach (double side in new[] { -CircuitWidth / 2, 0, CircuitWidth / 2 })
                {
                    if (PanelMapping.Locate2d(section.Panel, new Point2(middle.X + nx * side, middle.Y + ny * side)) is not MeshPoint located)
                        continue;
                    double largest = Stretch.LargestOverPoses(section.Panel, located.Triangle);
                    if (largest > most)
                        (most, at) = (largest, section.Transform.Apply(middle));
                }
            }
        }
        return (most, at);
    }

    // The place of a yarn's circuit, mm from its start, nearest to where it is now, at which the fabric under the circuit
    // stretches no more than the yarn allows; or null if there is none along the whole yarn. Places are tried every
    // whole millimetre. The editor does not move a circuit by itself: the user asks for it with "Fit circuit" (Junke,
    // 2026-10-28). Moving the circuit changes the yarn only where it runs straight along the circuit (Check), so each
    // place is first measured on the yarn as it is, and a place that passes there is checked again with the yarn's shape
    // for that place.
    public static double? CircuitPlaceThatFits(IEnumerable<Panel> panels, YarnType type, IReadOnlyList<Point2> controls, IReadOnlyList<Seam>? seams = null)
    {
        List<Panel> all = panels.ToList();
        List<YarnSection> now = Check(all, type, controls, seams).Sections;
        double low = type.CircuitLength / 2, high = type.Length - type.CircuitLength / 2;
        IEnumerable<double> places = Enumerable.Range(0, (int)Math.Floor(high - low) + 1)
            .Select(i => low + i)
            .OrderBy(c => Math.Abs(c - type.CircuitCenter));
        foreach (double place in places)
        {
            YarnType moved = type.WithCircuitAt(place);
            if (CircuitStretch(now, moved).Most > type.CircuitMaxStretch)
                continue;
            if (CircuitStretch(Check(all, moved, controls, seams).Sections, moved).Most <= type.CircuitMaxStretch)
                return place;
        }
        return null;
    }

    // The yarn moved as a whole, its shape and length kept, by the shortest shift that leaves it with no warning at all
    // (Junke, 2026-10-29): for "Fit circuit" when no place along the yarn fits its circuit (CircuitPlaceThatFits), as
    // along the front's armhole in the run pose. `others` are the other yarns, for the rule between circuits. Shifts are
    // tried on rings around the yarn, 2 mm apart and 2 mm along each ring, up to MaxShift; null if none passes.
    // A full check of every shift would take minutes, so the start panel is first laid on a 1 mm grid with the largest
    // stretch over all poses of the triangle under each grid point. A shift is checked in full only if the grid lets its
    // circuit pass there, and, for a yarn on one panel, if every point of the yarn stays on the panel. Points the grid
    // does not cover, such as a circuit on another panel, are left to the full check.
    public const double MaxShift = 300;

    public static List<Point2>? ShiftToFit(IReadOnlyList<Panel> panels, YarnType type, IReadOnlyList<Point2> controls, IReadOnlyList<Seam>? seams,
        IEnumerable<(YarnType Type, YarnCheck Check)> others)
    {
        const double step = 2, cell = 1;
        List<(YarnType Type, YarnCheck Check)> rest = others.ToList();
        YarnCheck now = Check(panels, type, controls, seams);
        Panel panel = now.Panel ?? throw new ArgumentException("The yarn starts off every panel.", nameof(controls));

        // The grid: the largest stretch at each point of the panel, NaN off it.
        double minX = panel.Vertices2d.Min(v => v.X), minY = panel.Vertices2d.Min(v => v.Y);
        int columns = (int)((panel.Vertices2d.Max(v => v.X) - minX) / cell) + 1, rows = (int)((panel.Vertices2d.Max(v => v.Y) - minY) / cell) + 1;
        var grid = Enumerable.Repeat(double.NaN, columns * rows).ToArray();
        for (int t = 0; t < panel.Triangles.Length / 3; t++)
        {
            Point2 a = panel.Vertices2d[panel.Triangles[3 * t]], b = panel.Vertices2d[panel.Triangles[3 * t + 1]], c = panel.Vertices2d[panel.Triangles[3 * t + 2]];
            double stretch = Stretch.LargestOverPoses(panel, t);
            double det = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            int i0 = (int)Math.Floor((Math.Min(a.X, Math.Min(b.X, c.X)) - minX) / cell), i1 = (int)Math.Ceiling((Math.Max(a.X, Math.Max(b.X, c.X)) - minX) / cell);
            int j0 = (int)Math.Floor((Math.Min(a.Y, Math.Min(b.Y, c.Y)) - minY) / cell), j1 = (int)Math.Ceiling((Math.Max(a.Y, Math.Max(b.Y, c.Y)) - minY) / cell);
            for (int j = Math.Max(0, j0); j <= Math.Min(rows - 1, j1); j++)
                for (int i = Math.Max(0, i0); i <= Math.Min(columns - 1, i1); i++)
                {
                    double x = minX + i * cell, y = minY + j * cell;
                    double u = ((b.X - x) * (c.Y - y) - (c.X - x) * (b.Y - y)) / det, v = ((c.X - x) * (a.Y - y) - (a.X - x) * (c.Y - y)) / det;
                    if (u >= -1e-9 && v >= -1e-9 && u + v <= 1 + 1e-9)
                        grid[j * columns + i] = stretch;
                }
        }
        double At(Point2 p)
        {
            int i = (int)Math.Round((p.X - minX) / cell), j = (int)Math.Round((p.Y - minY) / cell);
            return i < 0 || j < 0 || i >= columns || j >= rows ? double.NaN : grid[j * columns + i];
        }

        // The circuit's footprint and the yarn, in the yarn's own plane, which is the start panel's.
        double from = type.CircuitCenter - type.CircuitLength / 2, to = type.CircuitCenter + type.CircuitLength / 2;
        List<Point2> circuit = YarnPath.Slice(now.Path, Math.Min(from, YarnPath.Length(now.Path)), Math.Min(to, YarnPath.Length(now.Path)));
        double length = YarnPath.Length(circuit);
        var footprint = new List<Point2>();
        if (length > 1e-9)
        {
            double nx = -(circuit[^1].Y - circuit[0].Y) / length, ny = (circuit[^1].X - circuit[0].X) / length;
            for (int k = 0; k <= (int)Math.Ceiling(length / 0.5); k++)
            {
                Point2 m = YarnPath.Slice(circuit, 0, length * k / Math.Ceiling(length / 0.5))[^1];
                foreach (double side in new[] { -CircuitWidth / 2, 0, CircuitWidth / 2 })
                    footprint.Add(new Point2(m.X + nx * side, m.Y + ny * side));
            }
        }
        List<Point2> yarn = now.Sections.Count == 1 ? now.Path.Where((_, i) => i % 5 == 0).Append(now.Path[^1]).ToList() : new List<Point2>();

        for (double r = step; r <= MaxShift; r += step)
        {
            int count = Math.Max(8, (int)Math.Ceiling(2 * Math.PI * r / step));
            for (int k = 0; k < count; k++)
            {
                double dx = r * Math.Cos(2 * Math.PI * k / count), dy = r * Math.Sin(2 * Math.PI * k / count);
                if (footprint.Any(p => At(new Point2(p.X + dx, p.Y + dy)) is double s && s > type.CircuitMaxStretch)
                    || yarn.Any(p => double.IsNaN(At(new Point2(p.X + dx, p.Y + dy)))))
                    continue;
                List<Point2> shifted = controls.Select(c => new Point2(c.X + dx, c.Y + dy)).ToList();
                if (CheckCircuit(Check(panels, type, shifted, seams), type, rest).Problem == null)
                    return shifted;
            }
        }
        return null;
    }

    // The length along a checked yarn to its point nearest to p, a point of the canvas: a yarn being placed ends there,
    // so the end point sets its length (Junke, 2026-10-15). If p is on a panel the yarn lies on, the yarn's parts on that
    // panel count. Otherwise the yarn as it runs on in its start panel's plane counts, which the canvas draws dashed past
    // the seams. The parts on other panels lie elsewhere in the canvas, so with p off the panels the yarn was measured
    // only to where it left the start panel, and stopped at the seam (Junke, 2026-10-15).
    public static double LengthTo(YarnCheck check, Point2 p)
    {
        List<YarnSection> under = check.Sections.Where(s => s.Panel != null && PanelMapping.Locate2d(s.Panel, p) != null).ToList();
        if (under.Count == 0)
            return SeamMapping.Project(check.Path, p).Fraction * YarnPath.Length(check.Path);
        return under
            .Select(section =>
            {
                (double distance, double fraction) = SeamMapping.Project(section.Points, p);
                return (Distance: distance, Length: section.Start + fraction * YarnPath.Length(section.Points));
            })
            .MinBy(s => s.Distance).Length;
    }

    // The length of a yarn being placed toward the end point p, a point of the canvas: along the yarn to its point
    // nearest p (LengthTo), rounded down to whole mm, and at least ShortestLength (Junke, 2026-10-15). `controls` builds the
    // yarn for a length. `straight` is the length of the straight line to p, or across the seams to p. A yarn 20 mm
    // longer than that is built first. If it does not pass p before its end, because it turns along an edge, a longer
    // one is tried, up to 3 times. Before, one yarn much longer than needed was built: from near the front's hem toward
    // a point 370 mm along it, the yarn reached the side, turned down and back along the hem, the tight turn was rounded
    // away point by point, and the yarn was cut short before p, so a farther end point gave a shorter yarn (Junke's
    // check of 2026-10-15).
    public static double LengthToward(IReadOnlyList<Panel> panels, IReadOnlyList<Seam> seams, YarnType type, Func<YarnType, List<Point2>> controls, double straight, Point2 p)
    {
        double length = Math.Max(type.ShortestLength, straight + 20), found = 0;
        for (int tries = 0; tries < 4; tries++)
        {
            YarnType longer = type.WithLength(length);
            YarnCheck check = Check(panels, longer, controls(longer), seams);
            found = LengthTo(check, p);
            if (found < YarnPath.Length(check.Path) - 10)
                break;
            length += straight + 100;
        }
        return Math.Max(type.ShortestLength, Math.Floor(found));
    }

    // For each control point, the section of the yarn it lies in, by its length along the curve. A control point
    // past the end of the yarn belongs to the last section. The canvas shows each control point on its section's panel.
    public static List<YarnSection> ControlSections(YarnCheck check, IReadOnlyList<Point2> controls)
    {
        List<Point2> curve = YarnPath.Sample(controls, YarnPath.SampleStep);
        var result = new List<YarnSection>();
        double walked = 0;
        int sample = 0;
        foreach (Point2 c in controls)
        {
            while (sample < curve.Count - 1 && Math.Abs(curve[sample].X - c.X) + Math.Abs(curve[sample].Y - c.Y) > 1e-9)
            {
                walked += Math.Sqrt(Math.Pow(curve[sample + 1].X - curve[sample].X, 2) + Math.Pow(curve[sample + 1].Y - curve[sample].Y, 2));
                sample++;
            }
            result.Add(check.Sections.Last(sec => sec.Start <= walked));
        }
        return result;
    }

    // Follows a path in its own plane from the start panel across seams (DESIGN.md M6). Where the path leaves a panel
    // through a seam side, it continues on the panel sewn there: the point sewn to the crossing point is found by
    // SeamMapping.Across, and the new panel is turned about it so the seam runs the same way on both sides and the
    // yarn keeps its angle to the seam. Returns the sections, and the point where the path leaves a panel at an edge
    // that is not sewn, or null.
    internal static (List<YarnSection> Sections, Point2? Exit) Trace(IReadOnlyList<Panel> panels, IReadOnlyList<Seam> seams, Panel start, IReadOnlyList<Point2> path)
    {
        static double Distance(Point2 a, Point2 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        var sections = new List<YarnSection>();
        Panel panel = start;
        Transform2 map = Transform2.Identity;
        var points = new List<Point2> { path[0] };
        double sectionStart = 0, walked = 0;
        Point2? exit = null;
        for (int i = 1; i < path.Count; i++)
        {
            walked += Distance(path[i - 1], path[i]);
            Point2 q = map.Apply(path[i]);
            if (exit != null || PanelMapping.Locate2d(panel, q) != null)
            {
                points.Add(q);
                continue;
            }

            // The edge lies between the last point and q. Bisect to find where the path crosses it.
            Point2 inside = map.Apply(path[i - 1]), outside = q;
            for (int k = 0; k < 30; k++)
            {
                Point2 middle = new((inside.X + outside.X) / 2, (inside.Y + outside.Y) / 2);
                if (PanelMapping.Locate2d(panel, middle) != null)
                    inside = middle;
                else
                    outside = middle;
            }
            Point2 crossing = inside;

            // The seam side of this panel at the crossing, and the side sewn to it.
            (SeamSide From, SeamSide To)? hit = null;
            double nearest = SeamTolerance;
            foreach (Seam seam in seams)
                foreach ((SeamSide from, SeamSide to) in new[] { (seam.A, seam.B), (seam.B, seam.A) })
                {
                    if (from.PanelId != panel.Id)
                        continue;
                    double distance = SeamMapping.Project(from.Curve, crossing).Distance;
                    if (distance <= nearest)
                        (hit, nearest) = ((from, to), distance);
                }
            Panel? next = hit == null ? null : panels.FirstOrDefault(p => p.Id == hit.Value.To.PanelId);
            Transform2 nextMap = next == null ? map : map.Then(Hinge(panel, hit!.Value.From, crossing, next, hit.Value.To, SeamMapping.Across(hit.Value.From, hit.Value.To, crossing)));
            // At the end of a seam the path may meet a corner and not land on the next panel. That is not a crossing.
            if (next == null || PanelMapping.Locate2d(next, nextMap.Apply(path[i])) == null)
            {
                exit = crossing;
                points.Add(q);
                continue;
            }

            points.Add(crossing);
            sections.Add(new YarnSection(panel, map, points, sectionStart));
            Point2 across = SeamMapping.Across(hit!.Value.From, hit.Value.To, crossing);
            sectionStart = walked - Distance(map.Invert(crossing), path[i]);
            panel = next;
            map = nextMap;
            points = new List<Point2> { across, map.Apply(path[i]) };
        }
        sections.Add(new YarnSection(panel, map, points, sectionStart));
        if (exit != null)
            return (sections, exit);

        // Every point is on a panel, but a segment can still cut across a sliver of the outside between two points.
        // The segments that start or end at a seam point are left out: the seam point lies on the outline only to
        // within rounding, so such a segment can seem to cross it.
        for (int k = 0; k < sections.Count; k++)
        {
            YarnSection section = sections[k];
            List<(int A, int B)> edges = YarnPath.BoundaryEdges(section.Panel!).ToList();
            for (int i = k > 0 ? 1 : 0; i + 1 < section.Points.Count - (k < sections.Count - 1 ? 1 : 0); i++)
                foreach ((int a, int b) in edges)
                {
                    Point2? crossing = Crossing(section.Points[i], section.Points[i + 1], section.Panel!.Vertices2d[a], section.Panel.Vertices2d[b]);
                    if (crossing != null)
                        return (sections, crossing);
                }
        }
        return (sections, null);
    }

    // Maps the plane of panel `from` to the plane of panel `to` about a crossing point x of seam side `sideFrom`, sewn
    // to point y of side `sideTo`. The seam's direction at x goes to its direction at y, and the inside of `from` goes
    // to the outside of `to`, so a path that crosses the seam at x goes on into `to` at the same angle to the seam.
    internal static Transform2 Hinge(Panel from, SeamSide sideFrom, Point2 x, Panel to, SeamSide sideTo, Point2 y)
    {
        (double ax, double ay) = Direction(sideFrom.Curve, x);
        (double bx, double by) = Direction(sideTo.Curve, y);
        (double nax, double nay) = InsideIsLeft(from, sideFrom) ? (-ay, ax) : (ay, -ax);
        (double nbx, double nby) = InsideIsLeft(to, sideTo) ? (-by, bx) : (by, -bx);
        // x + a tA + b nA goes to y + a tB - b nB: the linear part is tB tA^T - nB nA^T.
        double m11 = bx * ax - nbx * nax, m12 = bx * ay - nbx * nay, m21 = by * ax - nby * nax, m22 = by * ay - nby * nay;
        return new Transform2(m11, m21, m12, m22, y.X - (m11 * x.X + m12 * x.Y), y.Y - (m21 * x.X + m22 * x.Y));
    }

    // Unit direction of a seam side at point p, along the side, from ten points before the segment nearest to p to ten
    // points after it. Seam sides have a point every millimetre (CloImport), so that is about 10 mm each way. With
    // about 3 mm each way, the map across a seam jumped where the seam has a corner, such as the waist of the sample's
    // side seams (6 degrees): a crossing point a few millimetres higher or lower turned the next panel by 6 degrees,
    // and the aim of a yarn toward a point on the back did not settle (Junke's check of 2026-10-15).
    // It walks the side once and copies nothing: aiming a yarn across seams asks for it hundreds of times per mouse move.
    static (double X, double Y) Direction(IReadOnlyList<Point2> curve, Point2 p)
    {
        int nearest = 0;
        double best = double.PositiveInfinity;
        for (int i = 0; i + 1 < curve.Count; i++)
        {
            Point2 a = curve[i], b = curve[i + 1];
            double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
            double t = l2 == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1);
            double ex = a.X + t * dx - p.X, ey = a.Y + t * dy - p.Y, d = ex * ex + ey * ey;
            if (d < best)
                (best, nearest) = (d, i);
        }
        Point2 from = curve[Math.Max(0, nearest - 9)], to = curve[Math.Min(curve.Count - 1, nearest + 10)];
        double ux = to.X - from.X, uy = to.Y - from.Y, length = Math.Sqrt(ux * ux + uy * uy);
        return (ux / length, uy / length);
    }

    // Unit normal of direction (tx, ty) at edge point p that points into the panel.
    // Whether the panel lies to the left of a seam side, looking along the side. That is the same all along the side, so
    // it is found once, at the side's middle, and kept for the side. Finding it costs a search of every triangle, and
    // aiming a yarn across seams (YarnPath.TowardAcross) asks for it hundreds of times on every mouse move.
    static bool InsideIsLeft(Panel panel, SeamSide side) =>
        SideOrientation.GetValue(side, s =>
        {
            const double probe = 0.5; // mm
            Point2 middle = YarnPath.Slice(s.Curve, 0, YarnPath.Length(s.Curve) / 2)[^1];
            (double tx, double ty) = Direction(s.Curve, middle);
            return new StrongBox<bool>(PanelMapping.Locate2d(panel, new Point2(middle.X - ty * probe, middle.Y + tx * probe)) != null);
        }).Value;

    static readonly ConditionalWeakTable<SeamSide, StrongBox<bool>> SideOrientation = new();

    // The point where segments pq and ab cross inside both, or null.
    static Point2? Crossing(Point2 p, Point2 q, Point2 a, Point2 b)
    {
        static double Cross(Point2 o, Point2 u, Point2 v) => (u.X - o.X) * (v.Y - o.Y) - (u.Y - o.Y) * (v.X - o.X);
        double d1 = Cross(p, q, a), d2 = Cross(p, q, b), d3 = Cross(a, b, p), d4 = Cross(a, b, q);
        if (d1 * d2 >= 0 || d3 * d4 >= 0)
            return null;
        double t = d3 / (d3 - d4);
        return new Point2(p.X + t * (q.X - p.X), p.Y + t * (q.Y - p.Y));
    }
}

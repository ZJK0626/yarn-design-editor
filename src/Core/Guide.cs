using System.Text.Json;

namespace YarnDesignEditor.Core;

// The design assistant (Junke, 2026-11-10). It helps a user who does not know circuits, or which yarn to pick, to decide:
// it does not place anything by itself. It works from Guide.json, whose every entry is a PLACEHOLDER until the hardware
// team gives the real rules:
// - the user picks what the garment should do (an Ability), and gets the list of yarns that takes (Parts);
// - for a yarn type, every place of the garment is rated by what can be measured there (a Site) against what the type
//   needs (a PlacementRule), with a reason in plain words (Advice), and the regions that suit it best are marked
//   (BestRegions);
// - a checklist says what a design still lacks (Checklist).

// Something a garment can do: to sense or to respond (Kind), in the user's words, and the yarns of one type it takes.
public sealed record Ability(string Id, string Kind, string Title, string Description, string YarnType, int Count, string Reason);

// Yarns of one type that a design needs, and why.
public sealed record Part(string YarnType, int Count, string Reason);

// What a yarn type needs from its place (the agent's drafts of 2026-11-12, by yarn type; before, a rule had only a gap
// or a facing, and most types were suggested the same places). What names its component at the start of a sentence.
// Each need is null if it does not matter for the type, and has a sentence that says what it is for:
// - Gap: the most the garment may hang off the body there, in mm;
// - Facing: how well each way of facing suits ("front", "back", "side", "up", "down"), from 0 to 1;
// - Limb: whether the type is better on a sleeve or a leg (On) or on the body of the garment (not On);
// - Height: the band of the garment's height it is better in, from 0, the lowest point of the garment, to 1, the highest.
// A facing or a height with BodyOnly counts on the body of the garment only, not on a sleeve or a leg: a pulse sensor
// is good anywhere on an arm, and on the body only on the chest (Junke, 2026-11-12, after the first drafts sent the
// pulse sensor to the sleeves only).
public sealed record PlacementRule(string YarnType, string What, GapNeed? Gap, FacingNeed? Facing, LimbNeed? Limb, HeightNeed? Height);

public sealed record GapNeed(double Max, string Why);

public sealed record FacingNeed(IReadOnlyDictionary<string, double> Scores, string Why, bool BodyOnly = false);

public sealed record LimbNeed(bool On, string Why);

public sealed record HeightNeed(double From, double To, string Why, bool BodyOnly = false);

public sealed record GuideData(IReadOnlyList<Ability> Abilities, IReadOnlyList<Part> Always, IReadOnlyDictionary<string, PlacementRule> Rules);

// What can be measured at one triangle of a panel: the largest stretch of the fabric, the most over all poses, in
// percent; how far the garment is from the body, in mm (BodySurface.Far if further); how sharply the garment bends
// across the triangle, the most over all poses, in degrees; which way it faces; how high it is on the garment, from 0,
// the garment's lowest point, to 1, its highest; and whether its panel is on a limb, a sleeve or a leg, and not on the
// body of the garment.
public readonly record struct Site(double Stretch, double Gap, double Bend, string Facing, double Height, bool Limb);

// A region of a panel that suits a yarn type well: its triangles, by their number in the panel, the mean of their
// scores, its area in mm2, its outline as closed lines in the panel's plane, and a point inside it for its number.
public sealed record GuideRegion(Panel Panel, IReadOnlySet<int> Triangles, double Score, double Area, IReadOnlyList<List<Point2>> Outline, Point2 Label);

// How well a place suits a yarn type, from 0, not at all, to 1, and the reason in a sentence for the user.
public readonly record struct Advice(double Score, string Reason);

// One line of the checklist. Ok is null for a note that is neither met nor missing.
public readonly record struct CheckItem(bool? Ok, string Text);

// The avatar's surface, for the distance from the garment to the body. Its triangles are filed in cubes of Cell mm, so
// a point is compared with the triangles near it only.
public sealed class BodySurface
{
    const double Cell = 30;

    // A point further than this from the body is only known to be far from it.
    public const double Far = 2 * Cell;

    readonly TriangleMesh mesh;
    readonly Dictionary<(int, int, int), List<int>> cells = new();

    public BodySurface(TriangleMesh mesh)
    {
        this.mesh = mesh;
        for (int t = 0; t < mesh.Triangles.Length; t += 3)
        {
            Point3 a = mesh.Vertices[mesh.Triangles[t]], b = mesh.Vertices[mesh.Triangles[t + 1]], c = mesh.Vertices[mesh.Triangles[t + 2]];
            for (int x = Index(Math.Min(a.X, Math.Min(b.X, c.X))); x <= Index(Math.Max(a.X, Math.Max(b.X, c.X))); x++)
                for (int y = Index(Math.Min(a.Y, Math.Min(b.Y, c.Y))); y <= Index(Math.Max(a.Y, Math.Max(b.Y, c.Y))); y++)
                    for (int z = Index(Math.Min(a.Z, Math.Min(b.Z, c.Z))); z <= Index(Math.Max(a.Z, Math.Max(b.Z, c.Z))); z++)
                    {
                        if (!cells.TryGetValue((x, y, z), out List<int>? list))
                            cells[(x, y, z)] = list = new List<int>();
                        list.Add(t);
                    }
        }
    }

    static int Index(double v) => (int)Math.Floor(v / Cell);

    // The point of the body nearest to p, and its distance, or null if the body is further than Far. The cubes round
    // p's cube hold every triangle within Cell of p; if none is that near, the next ring of cubes is searched too.
    public (double Distance, Point3 Point)? Closest(Point3 p)
    {
        double best = double.MaxValue;
        Point3 at = default;
        var seen = new HashSet<int>();
        for (int ring = 1; ring <= 2; ring++)
        {
            for (int x = Index(p.X) - ring; x <= Index(p.X) + ring; x++)
                for (int y = Index(p.Y) - ring; y <= Index(p.Y) + ring; y++)
                    for (int z = Index(p.Z) - ring; z <= Index(p.Z) + ring; z++)
                    {
                        if (!cells.TryGetValue((x, y, z), out List<int>? list))
                            continue;
                        foreach (int t in list)
                        {
                            if (!seen.Add(t))
                                continue;
                            Point3 a = mesh.Vertices[mesh.Triangles[t]], b = mesh.Vertices[mesh.Triangles[t + 1]], c = mesh.Vertices[mesh.Triangles[t + 2]];
                            (double wa, double wb, double wc) = PanelMapping.ClosestOnTriangle(p, a, b, c);
                            Point3 q = PanelMapping.Combine(a, b, c, wa, wb, wc);
                            double d = Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y) + (q.Z - p.Z) * (q.Z - p.Z));
                            if (d < best)
                                (best, at) = (d, q);
                        }
                    }
            if (best <= ring * Cell)
                return (best, at);
        }
        return null;
    }
}

public static class Guide
{
    // Reads Guide.json, which is embedded in this assembly.
    public static GuideData Load()
    {
        using Stream stream = typeof(Guide).Assembly.GetManifestResourceStream("YarnDesignEditor.Core.Guide.json")!;
        using JsonDocument json = JsonDocument.Parse(stream);
        JsonElement root = json.RootElement;
        static Part ReadPart(JsonElement p) => new(p.GetProperty("yarnType").GetString()!, p.GetProperty("count").GetInt32(), p.GetProperty("reason").GetString()!);
        return new GuideData(
            root.GetProperty("abilities").EnumerateArray().Select(a => new Ability(a.GetProperty("id").GetString()!, a.GetProperty("kind").GetString()!,
                a.GetProperty("title").GetString()!, a.GetProperty("description").GetString()!, a.GetProperty("yarnType").GetString()!,
                a.GetProperty("count").GetInt32(), a.GetProperty("reason").GetString()!)).ToList(),
            root.GetProperty("always").EnumerateArray().Select(ReadPart).ToList(),
            root.GetProperty("rules").EnumerateArray().Select(r => new PlacementRule(r.GetProperty("yarnType").GetString()!, r.GetProperty("what").GetString()!,
                Need(r, "gap", n => new GapNeed(n.GetProperty("max").GetDouble(), n.GetProperty("why").GetString()!)),
                Need(r, "facing", n => new FacingNeed(n.GetProperty("scores").EnumerateObject().ToDictionary(f => f.Name, f => f.Value.GetDouble()), n.GetProperty("why").GetString()!, n.GetProperty("bodyOnly").GetBoolean())),
                Need(r, "limb", n => new LimbNeed(n.GetProperty("on").GetBoolean(), n.GetProperty("why").GetString()!)),
                Need(r, "height", n => new HeightNeed(n.GetProperty("from").GetDouble(), n.GetProperty("to").GetDouble(), n.GetProperty("why").GetString()!, n.GetProperty("bodyOnly").GetBoolean()))))
                .ToDictionary(r => r.YarnType));

        static T? Need<T>(JsonElement rule, string name, Func<JsonElement, T> read) where T : class =>
            rule.GetProperty(name).ValueKind == JsonValueKind.Null ? null : read(rule.GetProperty(name));
    }

    // The yarns a design needs for the abilities the user chose: those every design needs, then one entry per ability.
    public static List<Part> Parts(GuideData data, IEnumerable<string> chosen)
    {
        HashSet<string> ids = chosen.ToHashSet();
        return data.Always.Concat(data.Abilities.Where(a => ids.Contains(a.Id)).Select(a => new Part(a.YarnType, a.Count, a.Reason))).ToList();
    }

    // A panel is on a limb if its middle lies further to the side of the garment's middle than this part of half the
    // garment's width. On the T-shirt sample the front, the back, and the neck band are at 0 and the sleeves far out.
    // PLACEHOLDER, the agent's choice. A sleeve cut in one piece with the body is not found this way: the export has
    // no names for the parts of the body.
    const double LimbOffset = 0.3;

    // What can be measured at every triangle of every panel of a garment, by the panel's ID. `up` and `front` are unit
    // vectors of the garment's space: up along the standing body, and the way its front faces. The gap to the body,
    // the facing, the height, and the limbs are those of the pose the garment was imported in; the stretch and the
    // bend are the most over all poses.
    public static Dictionary<string, Site[]> Sites(IReadOnlyList<Panel> panels, BodySurface body, Point3 up, Point3 front)
    {
        // Sideways: across the body, at a right angle to up and front.
        var side = new Point3(up.Y * front.Z - up.Z * front.Y, up.Z * front.X - up.X * front.Z, up.X * front.Y - up.Y * front.X);
        static double Along(Point3 p, Point3 axis) => p.X * axis.X + p.Y * axis.Y + p.Z * axis.Z;
        List<Point3> all = panels.SelectMany(p => p.Vertices3d).ToList();
        double low = all.Min(p => Along(p, up)), high = all.Max(p => Along(p, up));
        double left = all.Min(p => Along(p, side)), right = all.Max(p => Along(p, side));
        return panels.ToDictionary(p => p.Id, p =>
        {
            bool limb = right > left && Math.Abs(p.Vertices3d.Average(v => Along(v, side)) - (left + right) / 2) > LimbOffset * (right - left) / 2;
            return Sites(p, body, up, front, q => high > low ? (Along(q, up) - low) / (high - low) : 0.5, limb);
        });
    }

    static Site[] Sites(Panel panel, BodySurface body, Point3 up, Point3 front, Func<Point3, double> height, bool limb)
    {
        int count = panel.Triangles.Length / 3;
        int[] tri = panel.Triangles;
        (double Largest, double Area)[] stretch = Stretch.MostOverPoses(panel);
        static (double X, double Y, double Z) Cross(Point3 a, Point3 b, Point3 c) =>
            ((b.Y - a.Y) * (c.Z - a.Z) - (b.Z - a.Z) * (c.Y - a.Y), (b.Z - a.Z) * (c.X - a.X) - (b.X - a.X) * (c.Z - a.Z), (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X));

        // The bend: at each vertex, the mean of the normals of the triangles round it, larger triangles counting more;
        // across a triangle, the largest angle between the normals at two of its corners. A triangle is about as long
        // as a circuit, so this is how much the garment bends under one.
        var bend = new double[count];
        foreach (Point3[] pose in panel.OtherPoses.Prepend(panel.Vertices3d))
        {
            var normals = new (double X, double Y, double Z)[pose.Length];
            for (int t = 0; t < count; t++)
            {
                (double x, double y, double z) = Cross(pose[tri[3 * t]], pose[tri[3 * t + 1]], pose[tri[3 * t + 2]]);
                for (int k = 0; k < 3; k++)
                {
                    (double X, double Y, double Z) n = normals[tri[3 * t + k]];
                    normals[tri[3 * t + k]] = (n.X + x, n.Y + y, n.Z + z);
                }
            }
            for (int t = 0; t < count; t++)
                for (int k = 0; k < 3; k++)
                {
                    (double X, double Y, double Z) a = normals[tri[3 * t + k]], b = normals[tri[3 * t + (k + 1) % 3]];
                    double la = Math.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z), lb = Math.Sqrt(b.X * b.X + b.Y * b.Y + b.Z * b.Z);
                    if (la > 0 && lb > 0)
                        bend[t] = Math.Max(bend[t], Math.Acos(Math.Clamp((a.X * b.X + a.Y * b.Y + a.Z * b.Z) / (la * lb), -1, 1)) * 180 / Math.PI);
                }
        }

        var sites = new Site[count];
        for (int t = 0; t < count; t++)
        {
            Point3 a = panel.Vertices3d[tri[3 * t]], b = panel.Vertices3d[tri[3 * t + 1]], c = panel.Vertices3d[tri[3 * t + 2]];
            var middle = new Point3((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3, (a.Z + b.Z + c.Z) / 3);
            (double nx, double ny, double nz) = Cross(a, b, c);
            double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            (nx, ny, nz) = (nx / length, ny / length, nz / length);
            // The side of the fabric that faces away from the body is the outside.
            (double Distance, Point3 Point)? nearest = body.Closest(middle);
            if (nearest is { } near && nx * (middle.X - near.Point.X) + ny * (middle.Y - near.Point.Y) + nz * (middle.Z - near.Point.Z) < 0)
                (nx, ny, nz) = (-nx, -ny, -nz);
            double upward = nx * up.X + ny * up.Y + nz * up.Z, forward = nx * front.X + ny * front.Y + nz * front.Z;
            string facing = upward > 0.6 ? "up" : upward < -0.6 ? "down" : forward > 0.5 ? "front" : forward < -0.5 ? "back" : "side";
            sites[t] = new Site(stretch[t].Largest, nearest?.Distance ?? BodySurface.Far, bend[t], facing, height(middle), limb);
        }
        return sites;
    }

    static readonly Dictionary<string, string> FacingWords = new()
    {
        ["front"] = "the front", ["back"] = "the back", ["side"] = "the side", ["up"] = "up", ["down"] = "down",
    };

    // How well a place suits a yarn type. Each thing the type needs gets a score from 0 to 1, and the weakest decides,
    // so the reason names the one thing to mend:
    // - stretch: 1 up to half of what the type's circuit takes, 0 from what it takes on, where its check would warn;
    // - bend: 1 up to 12 degrees across a triangle, down to 0.1 at 40 degrees;
    // - gap, if the type needs the body near: 1 up to its most, down to 0.1 at four times that;
    // - facing, if the type cares: the score its rule gives;
    // (a facing or a height that counts on the body of the garment only is left out on a limb)
    // - limb, if the type is better on a limb or on the body of the garment: 1 there, OtherPart elsewhere;
    // - height, if the type is better in a band of the garment's height: 1 in the band, down to OtherPart at
    //   HeightFall of the garment's height above or below it.
    // From Good on the place counts as good, and the reason says what is good about it. A place that only misses a
    // limb or a height still fits: it is not among the best regions, and the reason says where the type is better.
    public const double Good = 0.8;
    const double OtherPart = 0.6, HeightFall = 0.25;

    public static Advice Rate(Site site, YarnType type, PlacementRule rule)
    {
        var points = new List<(double Score, string Weak, string Good)>();
        double limit = type.CircuitMaxStretch;
        points.Add((Math.Clamp((limit - site.Stretch) / (limit / 2), 0, 1),
            site.Stretch >= limit ? $"The fabric stretches {site.Stretch:0}% here in some pose. A circuit takes at most {limit:0}%."
                : $"The fabric stretches {site.Stretch:0}% here in some pose, close to the {limit:0}% a circuit takes.",
            "little stretch"));
        points.Add((Math.Clamp(1 - 0.9 * (site.Bend - 12) / 28, 0.1, 1), "The garment folds or curves sharply here. The stiff circuit wants a flatter place.", "flat"));
        if (rule.Gap is { } gap)
            points.Add((Math.Clamp(1 - 0.9 * (site.Gap - gap.Max) / (3 * gap.Max), 0.1, 1),
                (site.Gap >= BodySurface.Far ? "The garment hangs far off the body here. " : $"The garment hangs about {site.Gap:0} mm off the body here. ") + gap.Why,
                "close to the body"));
        if (rule.Facing is { } facing && !(facing.BodyOnly && site.Limb))
            points.Add((facing.Scores[site.Facing], $"This place faces {FacingWords[site.Facing]}. {facing.Why}", $"faces {FacingWords[site.Facing]}"));
        if (rule.Limb is { } limb)
            points.Add((site.Limb == limb.On ? 1 : OtherPart, (site.Limb ? "This is on a sleeve or a leg. " : "This is on the body of the garment. ") + limb.Why,
                site.Limb ? "on a sleeve or a leg" : "on the body of the garment"));
        if (rule.Height is { } height && !(height.BodyOnly && site.Limb))
        {
            double off = Math.Max(Math.Max(height.From - site.Height, site.Height - height.To), 0);
            points.Add((Math.Clamp(1 - (1 - OtherPart) * off / HeightFall, OtherPart, 1),
                (site.Height < height.From ? "This place is low on the garment. " : "This place is high on the garment. ") + height.Why, "at a good height"));
        }
        (double score, string weak, string _) = points.MinBy(p => p.Score);
        return score >= Good ? new Advice(score, "A good place for it: " + string.Join(", ", points.Select(p => p.Good)) + ".") : new Advice(score, weak);
    }

    // A region smaller than this, in mm2, is not marked: a yarn of 30 mm with some room round it does not fit.
    // An opening in a region with an edge shorter than SmallestOpening, in mm, is not drawn. PLACEHOLDERS, the agent's
    // choices.
    const double SmallestRegion = 2500, SmallestOpening = 150;

    // How a region is given a plain shape (Junke, 2026-11-12: the first regions followed every fold of the garment and
    // had long arms and slits). A slit or a hole in the good places narrower than twice FillSlits, in mm, is filled; then
    // a part of the good places narrower than twice DropThin is dropped, which also rounds the corners. PLACEHOLDERS.
    const double FillSlits = 20, DropThin = 30;

    // Up to `count` regions of the garment that suit a yarn of `type` best (Junke, 2026-11-12: regions, not single
    // points; before, up to five points were suggested, and for most types they were the middles of the panels). A
    // region is a patch of triangles of one panel, joined along their edges, outside the panel's keep-out regions, of
    // at least SmallestRegion. It starts from the triangles that rate at least Good and is given a plain shape: slits
    // and holes are filled and thin parts dropped (FillSlits, DropThin), so a filled slit is part of a region though
    // its own triangles rate lower. The detailed colours of the canvas still show every triangle as it rates, and a
    // yarn placed in a region is still checked like any yarn. Regions with a higher mean score come first, counted in
    // steps of 0.2, then larger ones: a small patch does not come before a large one for a few hundredths. The outline is
    // evened out, so it lies within a few mm of the edges of the region's triangles. `sites` has the sites of each
    // panel by its ID. The regions are suggestions: the user may place a yarn anywhere.
    public static List<GuideRegion> BestRegions(IReadOnlyList<Panel> panels, IReadOnlyDictionary<string, Site[]> sites, YarnType type, PlacementRule rule, int count)
    {
        var regions = new List<GuideRegion>();
        foreach (Panel panel in panels)
        {
            int[] tri = panel.Triangles;
            int n = tri.Length / 3;
            Site[] panelSites = sites[panel.Id];
            double[] score = Enumerable.Range(0, n).Select(t => Rate(panelSites[t], type, rule).Score).ToArray();
            Point2 Middle(int t) => new((panel.Vertices2d[tri[3 * t]].X + panel.Vertices2d[tri[3 * t + 1]].X + panel.Vertices2d[tri[3 * t + 2]].X) / 3,
                (panel.Vertices2d[tri[3 * t]].Y + panel.Vertices2d[tri[3 * t + 1]].Y + panel.Vertices2d[tri[3 * t + 2]].Y) / 3);
            double Area(int t)
            {
                Point2 a = panel.Vertices2d[tri[3 * t]], b = panel.Vertices2d[tri[3 * t + 1]], c = panel.Vertices2d[tri[3 * t + 2]];
                return Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
            }

            // The triangles on each edge, and so the neighbours of each triangle.
            var onEdge = new Dictionary<(int, int), List<int>>();
            for (int t = 0; t < n; t++)
                for (int k = 0; k < 3; k++)
                {
                    int a = tri[3 * t + k], b = tri[3 * t + (k + 1) % 3];
                    (int, int) edge = (Math.Min(a, b), Math.Max(a, b));
                    if (!onEdge.TryGetValue(edge, out List<int>? list))
                        onEdge[edge] = list = new List<int>();
                    list.Add(t);
                }
            var neighbours = new List<int>[n];
            for (int t = 0; t < n; t++)
                neighbours[t] = new List<int>();
            foreach (List<int> pair in onEdge.Values.Where(list => list.Count == 2))
            {
                neighbours[pair[0]].Add(pair[1]);
                neighbours[pair[1]].Add(pair[0]);
            }

            // How far each triangle is from the nearest triangle of a set, in mm, from middle to middle through
            // neighbours; 0 in the set, and infinite if the set is empty.
            double[] Away(bool[] set)
            {
                double[] away = Enumerable.Repeat(double.PositiveInfinity, n).ToArray();
                var queue = new PriorityQueue<int, double>();
                for (int t = 0; t < n; t++)
                    if (set[t])
                    {
                        away[t] = 0;
                        queue.Enqueue(t, 0);
                    }
                while (queue.TryDequeue(out int t, out double at))
                {
                    if (at > away[t])
                        continue;
                    foreach (int m in neighbours[t])
                    {
                        double to = at + Math.Sqrt(Math.Pow(Middle(t).X - Middle(m).X, 2) + Math.Pow(Middle(t).Y - Middle(m).Y, 2));
                        if (to < away[m])
                        {
                            away[m] = to;
                            queue.Enqueue(m, to);
                        }
                    }
                }
                return away;
            }
            // A set grown by `by` mm, and shrunk by it. The edge of the panel does not shrink a set.
            bool[] Grow(bool[] set, double by) => Away(set).Select(d => d <= by).ToArray();
            bool[] Shrink(bool[] set, double by) => Away(set.Select(x => !x).ToArray()).Select(d => d > by).ToArray();

            bool[] kept = Enumerable.Range(0, n).Select(t => !(panel.KeepOut.Count > 0 && panel.InKeepOut(Middle(t)))).ToArray();
            bool[] good = Enumerable.Range(0, n).Select(t => score[t] >= Good && kept[t]).ToArray();
            // Slits and holes are filled: grown, then shrunk by as much. Thin parts are dropped: shrunk, then grown.
            good = Shrink(Grow(good, FillSlits), FillSlits);
            good = Grow(Shrink(good, DropThin), DropThin).Select((x, t) => x && good[t] && kept[t]).ToArray();

            var seen = new bool[n];
            for (int first = 0; first < n; first++)
            {
                if (!good[first] || seen[first])
                    continue;
                var patch = new HashSet<int>();
                var open = new Stack<int>();
                open.Push(first);
                seen[first] = true;
                while (open.Count > 0)
                {
                    int t = open.Pop();
                    patch.Add(t);
                    foreach (int m in neighbours[t])
                        if (good[m] && !seen[m])
                        {
                            seen[m] = true;
                            open.Push(m);
                        }
                }
                double area = patch.Sum(Area);
                if (area < SmallestRegion)
                    continue;

                // The outline: the edges with a triangle of the patch on one side only, joined into closed lines.
                var next = new Dictionary<int, List<int>>();
                foreach (int t in patch)
                    for (int k = 0; k < 3; k++)
                    {
                        int a = tri[3 * t + k], b = tri[3 * t + (k + 1) % 3];
                        if (onEdge[(Math.Min(a, b), Math.Max(a, b))].Count(patch.Contains) != 1)
                            continue;
                        foreach ((int from, int to) in new[] { (a, b), (b, a) })
                        {
                            if (!next.TryGetValue(from, out List<int>? ends))
                                next[from] = ends = new List<int>();
                            ends.Add(to);
                        }
                    }
                var outline = new List<List<Point2>>();
                while (next.Count > 0)
                {
                    int start = next.Keys.First(), at = start;
                    var line = new List<Point2> { panel.Vertices2d[start] };
                    while (next.TryGetValue(at, out List<int>? ends))
                    {
                        int to = ends[^1];
                        ends.RemoveAt(ends.Count - 1);
                        if (ends.Count == 0)
                            next.Remove(at);
                        next[to].Remove(at);
                        if (next[to].Count == 0)
                            next.Remove(to);
                        line.Add(panel.Vertices2d[to]);
                        at = to;
                    }
                    if (YarnPath.Length(line) < SmallestOpening)
                        continue;
                    // The line runs along the edges of triangles, in steps. It is evened out four times: each point moves
                    // half way to the middle of the two points next to it.
                    line.RemoveAt(line.Count - 1);
                    for (int pass = 0; pass < 4; pass++)
                        line = line.Select((q, i) =>
                        {
                            Point2 before = line[(i + line.Count - 1) % line.Count], after = line[(i + 1) % line.Count];
                            return new Point2((before.X + 2 * q.X + after.X) / 4, (before.Y + 2 * q.Y + after.Y) / 4);
                        }).ToList();
                    line.Add(line[0]);
                    outline.Add(line);
                }

                // Its number goes on the middle of the triangle nearest to the middle of its area.
                double cx = patch.Sum(t => Middle(t).X * Area(t)) / area, cy = patch.Sum(t => Middle(t).Y * Area(t)) / area;
                Point2 label = Middle(patch.MinBy(t => Math.Pow(Middle(t).X - cx, 2) + Math.Pow(Middle(t).Y - cy, 2)));
                regions.Add(new GuideRegion(panel, patch, patch.Sum(t => score[t] * Area(t)) / area, area, outline, label));
            }
        }
        return regions.OrderByDescending(r => Math.Floor(r.Score * 5)).ThenByDescending(r => r.Area).Take(count).ToList();
    }

    // What a design has and what it still lacks. `placed` has the type ID of every yarn on the garment, `parts` what
    // the design needs (Parts), `names` the name of each yarn type by its ID. `warnings` is how many yarns have a
    // warning, `wires` how many wires there are, `wiresNeeded` how many the chain of the bus needs (0 without a chain),
    // and `wiresCurrent` whether the wires still join the yarns as they lie now.
    public static List<CheckItem> Checklist(IReadOnlyList<string> placed, IReadOnlyList<Part> parts, IReadOnlyDictionary<string, string> names,
        int warnings, int wires, int wiresNeeded, bool wiresCurrent)
    {
        var items = new List<CheckItem>();
        foreach (Part part in parts)
        {
            int have = placed.Count(id => id == part.YarnType);
            string name = names[part.YarnType];
            items.Add(part.YarnType == "microcontroller" && have > 1
                ? new CheckItem(false, $"There are {have} {name}s. The bus starts at one: delete the others.")
                : new CheckItem(have >= part.Count, have >= part.Count ? $"{name}: {have} placed." : $"{name}: {have} of {part.Count} placed."));
        }
        items.Add(new CheckItem(warnings == 0, warnings == 0 ? "No yarn has a warning." : $"{warnings} yarns have a warning. Move the mouse over a red \"!\" to see why."));
        items.Add(wiresNeeded <= 0 ? new CheckItem(null, "Wires: place a microcontroller yarn and one more yarn, then press \"Generate wires\".")
            : new CheckItem(wires == wiresNeeded && wiresCurrent, wires == wiresNeeded && wiresCurrent ? (wires == 1 ? "The wire is generated." : $"All {wires} wires are generated.")
                : "The wires do not match the yarns. Press \"Generate wires\"."));
        items.Add(new CheckItem(null, "Not checked: how many yarns one battery can power, and how long the bus may be. These limits are not known yet."));
        return items;
    }
}

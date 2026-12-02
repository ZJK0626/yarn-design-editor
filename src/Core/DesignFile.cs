using System.Text.Json;

namespace YarnDesignEditor.Core;

// What the design file records about a panel of the garment the design was made on, so a load can tell whether the
// open garment still has that panel unchanged, and can show the panel. Min and Max are the corners of the panel's 2D
// bounding box. Outline is the longest boundary loop of its 2D mesh.
public sealed record DesignPanel(string Id, string Name, int VertexCount, int TriangleCount, Point2 Min, Point2 Max, IReadOnlyList<Point2> Outline);

// One yarn instance. PanelId is the panel the yarn starts on, or null if its start is off every panel. Length is the
// yarn's own length (Junke, 2026-10-15), and CircuitCenter where its circuit is, mm from its start (Junke, 2026-10-22).
// Group is the ID of the yarn group it belongs to, or null, and GroupIndex its number in the group.
public sealed record DesignYarn(string Type, string? PanelId, IReadOnlyList<Point2> Controls, double Length, double CircuitCenter, string? Group = null, int GroupIndex = 0);

public sealed record Design(IReadOnlyList<DesignPanel> Panels, IReadOnlyList<DesignYarn> Yarns);

// The design file (DESIGN.md M5): the yarn instances of a design as JSON, without the garment.
// Points are in the 2D pattern coordinates of CLO, in millimetres, so the file does not depend on where the
// editor lays the flat panels out.
public static class DesignFile
{
    // Version 2 (2026-10-09) adds the panel outline. Version 3 (2026-10-15) adds each yarn's length and yarn group.
    // Version 4 (2026-10-22) adds where each yarn's circuit is. Versions 2 and 3 are still read: their yarns have the
    // circuit in the middle, and those of version 2 the default length of their type and no group.
    public const int FormatVersion = 4;
    const string FormatName = "Yarn Design Editor design";

    // A panel whose 2D bounding box moved by more than this (mm) is not the same panel.
    const double SameTolerance = 0.01;

    public static DesignPanel Describe(Panel panel) => new(
        panel.Id, panel.Name, panel.Vertices2d.Length, panel.Triangles.Length / 3,
        new Point2(panel.Vertices2d.Min(v => v.X), panel.Vertices2d.Min(v => v.Y)),
        new Point2(panel.Vertices2d.Max(v => v.X), panel.Vertices2d.Max(v => v.Y)),
        YarnPath.OutlineLoops(panel).MaxBy(l => l.Count)!);

    public static void Write(string path, Design design)
    {
        var json = new
        {
            format = FormatName,
            formatVersion = FormatVersion,
            unit = "mm",
            panels = design.Panels.Select(p => new
            {
                id = p.Id,
                name = p.Name,
                vertexCount = p.VertexCount,
                triangleCount = p.TriangleCount,
                min = new[] { p.Min.X, p.Min.Y },
                max = new[] { p.Max.X, p.Max.Y },
                outline = p.Outline.Select(q => new[] { q.X, q.Y }),
            }),
            yarns = design.Yarns.Select(y => new
            {
                type = y.Type,
                panel = y.PanelId,
                controls = y.Controls.Select(c => new[] { c.X, c.Y }),
                length = y.Length,
                circuitCenter = y.CircuitCenter,
                group = y.Group,
                groupIndex = y.GroupIndex,
            }),
        };
        File.WriteAllText(path, JsonSerializer.Serialize(json, new JsonSerializerOptions { WriteIndented = true }));
    }

    // Throws InvalidDataException if the file is not a design file of this format version or names a yarn type
    // that is not in `types`.
    public static Design Read(string path, IReadOnlyList<YarnType> types)
    {
        try
        {
            using JsonDocument json = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = json.RootElement;
            if (root.GetProperty("format").GetString() != FormatName)
                throw new InvalidDataException("It is not a Yarn Design Editor design file.");
            int version = root.GetProperty("formatVersion").GetInt32();
            if (version < 2 || version > FormatVersion)
                throw new InvalidDataException($"The file has format version {version}. This plugin reads versions 2 to {FormatVersion}. Open the garment of the design, load the design there with the plugin that saved it, and save it again with this plugin.");
            string? unit = root.GetProperty("unit").GetString();
            if (unit != "mm")
                throw new InvalidDataException($"The file unit is '{unit}'. Expected 'mm'.");

            static Point2 P(JsonElement e) => e.GetArrayLength() == 2
                ? new Point2(e[0].GetDouble(), e[1].GetDouble())
                : throw new InvalidDataException("A point must have two coordinates.");

            List<DesignPanel> panels = root.GetProperty("panels").EnumerateArray().Select(p => new DesignPanel(
                p.GetProperty("id").GetString()!,
                p.GetProperty("name").GetString()!,
                p.GetProperty("vertexCount").GetInt32(),
                p.GetProperty("triangleCount").GetInt32(),
                P(p.GetProperty("min")),
                P(p.GetProperty("max")),
                p.GetProperty("outline").EnumerateArray().Select(P).ToList())).ToList();

            var yarns = new List<DesignYarn>();
            foreach (JsonElement y in root.GetProperty("yarns").EnumerateArray())
            {
                string type = y.GetProperty("type").GetString()!;
                YarnType? known = types.FirstOrDefault(t => t.Id == type);
                if (known == null)
                    throw new InvalidDataException($"Yarn type '{type}' is not in the yarn library.");
                List<Point2> controls = y.GetProperty("controls").EnumerateArray().Select(P).ToList();
                if (controls.Count < 2)
                    throw new InvalidDataException($"A yarn of type '{type}' has {controls.Count} control points. It needs at least two.");
                double length = version == 2 ? known.Length : y.GetProperty("length").GetDouble();
                if (!(length >= known.ShortestLength))
                    throw new InvalidDataException($"A yarn of type '{type}' is {length} mm long. It must be at least {known.ShortestLength} mm long.");
                double center = version < 4 ? length / 2 : y.GetProperty("circuitCenter").GetDouble();
                if (!(center >= known.CircuitLength / 2 && center <= length - known.CircuitLength / 2))
                    throw new InvalidDataException($"A yarn of type '{type}' has its circuit centred {center} mm from its start, so the circuit is not all on the {length} mm yarn.");
                string? group = version == 2 ? null : y.GetProperty("group").GetString();
                int groupIndex = version == 2 ? 0 : y.GetProperty("groupIndex").GetInt32();
                yarns.Add(new DesignYarn(type, y.GetProperty("panel").GetString(), controls, length, center, group, groupIndex));
            }
            return new Design(panels, yarns);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException($"It is not a valid design file: {e.Message}", e);
        }
    }

    // Suggests which panel of the open garment takes the yarns of each panel of the design, when the garment is not
    // the one the design was made on (DESIGN.md M5 step 3). The user confirms or changes the suggestion.
    // An unchanged panel (Unchanged) comes first, then a panel with the same ID. Then the pairs most alike in name, size,
    // and place in the CLO 2D layout: the place tells a left sleeve from a right one, which have the same name and size.
    // Each garment panel is used once. The result has a garment panel ID, or null for none, for every panel of the design.
    public static Dictionary<string, string?> SuggestPairs(Design design, IReadOnlyList<Panel> panels)
    {
        List<DesignPanel> garment = panels.Select(Describe).ToList();
        Dictionary<string, string?> unchanged = design.Panels.ToDictionary(p => p.Id, p => Unchanged(p, panels)?.Id);
        static double Width(DesignPanel p) => p.Max.X - p.Min.X;
        static double Height(DesignPanel p) => p.Max.Y - p.Min.Y;
        // The centre of a panel as a fraction of the bounding box of all panels of its garment.
        static (double X, double Y) Place(DesignPanel p, IReadOnlyList<DesignPanel> all)
        {
            double minX = all.Min(q => q.Min.X), maxX = all.Max(q => q.Max.X), minY = all.Min(q => q.Min.Y), maxY = all.Max(q => q.Max.Y);
            return (((p.Min.X + p.Max.X) / 2 - minX) / (maxX - minX), ((p.Min.Y + p.Max.Y) / 2 - minY) / (maxY - minY));
        }
        double Cost(DesignPanel a, DesignPanel b)
        {
            if (unchanged[a.Id] == b.Id)
                return -20;
            if (a.Id == b.Id)
                return -10;
            double name = a.Name == b.Name ? -1 : b.Name.StartsWith(a.Name) || a.Name.StartsWith(b.Name) ? -0.5 : 0;
            double size = (Math.Abs(Width(a) - Width(b)) + Math.Abs(Height(a) - Height(b))) / (Width(a) + Height(a));
            (double ax, double ay) = Place(a, design.Panels);
            (double bx, double by) = Place(b, garment);
            return name + size + 0.5 * (Math.Abs(ax - bx) + Math.Abs(ay - by));
        }

        var result = design.Panels.ToDictionary(p => p.Id, p => (string?)null);
        var used = new HashSet<string>();
        foreach ((DesignPanel a, DesignPanel b) in design.Panels.SelectMany(a => garment.Select(b => (a, b))).OrderBy(pair => Cost(pair.a, pair.b)))
            if (result[a.Id] == null && used.Add(b.Id))
                result[a.Id] = b.Id;
        return result;
    }

    // A yarn moved onto another panel as a whole, so its shape and length stay the same (DESIGN.md M5 step 3).
    // Its start keeps its distance in millimetres from the nearer side of the panel's 2D bounding box, left or right,
    // and top or bottom. A yarn along the sleeve cap stays at the cap when the sleeve gets shorter. A first version kept
    // the start at the same fraction of the bounding box, and that put such a yarn above the short sleeve.
    // If that start is off the new panel, the place of the yarn no longer exists there, for example the middle of a
    // long sleeve on a short sleeve. Then the start keeps its fraction of the bounding box, so it is on the panel.
    public static List<Point2> MoveWithPanel(IReadOnlyList<Point2> controls, DesignPanel from, Panel to)
    {
        DesignPanel box = Describe(to);
        Point2 start = controls[0];
        Point2 target = new(
            start.X - from.Min.X <= from.Max.X - start.X ? box.Min.X + (start.X - from.Min.X) : box.Max.X - (from.Max.X - start.X),
            start.Y - from.Min.Y <= from.Max.Y - start.Y ? box.Min.Y + (start.Y - from.Min.Y) : box.Max.Y - (from.Max.Y - start.Y));
        if (PanelMapping.Locate2d(to, target) == null)
            target = new Point2(
                box.Min.X + (start.X - from.Min.X) / (from.Max.X - from.Min.X) * (box.Max.X - box.Min.X),
                box.Min.Y + (start.Y - from.Min.Y) / (from.Max.Y - from.Min.Y) * (box.Max.Y - box.Min.Y));
        return controls.Select(c => new Point2(c.X + target.X - start.X, c.Y + target.Y - start.Y)).ToList();
    }

    // Where a yarn of the design goes on panel `to` of the open garment (DESIGN.md M5 steps 2 and 3).
    // On a new version of the same garment, a yarn on a panel that kept its ID keeps its pattern coordinates: CLO kept
    // the unchanged panels exactly, in the step 2 sample. A panel with another ID is a replaced panel, so its yarns
    // move with it, as on a different garment. If it is the same panel under a new ID (Unchanged), its bounding box is
    // the same, so they do not move.
    public static List<Point2> Reapply(DesignYarn yarn, DesignPanel from, Panel to, bool sameGarment) =>
        sameGarment && to.Id == from.Id ? yarn.Controls.ToList() : MoveWithPanel(yarn.Controls, from, to);

    // The panel of the garment that is the design panel `saved` unchanged, or null: the panel with its ID if its 2D mesh
    // is the same, or else the one panel with the same 2D mesh under another ID. CLO gives some panels new IDs in a new
    // export of an unchanged garment: both sleeves, in the pose exports and in a second export of sample/clo
    // (2026-10-15). By the ID alone they were changed panels, so replacing a garment with a new export of itself asked
    // where their yarns go (Junke, 2026-10-15). The 2D mesh is compared by what the design file keeps of it: the vertex
    // and triangle counts, the bounding box, and the outline. The bounding box also tells the left sleeve from the right
    // one, which have the same shape.
    public static Panel? Unchanged(DesignPanel saved, IReadOnlyList<Panel> panels)
    {
        bool Same(Panel panel)
        {
            if (panel.Vertices2d.Length != saved.VertexCount || panel.Triangles.Length / 3 != saved.TriangleCount)
                return false;
            DesignPanel now = Describe(panel);
            return !Far(now.Min, saved.Min) && !Far(now.Max, saved.Max) && now.Outline.Count == saved.Outline.Count
                && saved.Outline.All(p => now.Outline.Any(q => !Far(p, q)));
        }
        Panel? withId = panels.FirstOrDefault(p => p.Id == saved.Id);
        if (withId != null)
            return Same(withId) ? withId : null;
        List<Panel> same = panels.Where(Same).ToList();
        return same.Count == 1 ? same[0] : null;
    }

    static bool Far(Point2 a, Point2 b) => Math.Abs(a.X - b.X) > SameTolerance || Math.Abs(a.Y - b.Y) > SameTolerance;

    // One line per panel of the design that the garment does not have unchanged. Empty if it has all of them. Yarns on
    // a panel that only has a new ID then stay where they were, because the panel has the same 2D mesh at the same place.
    public static List<string> Mismatches(Design design, IReadOnlyList<Panel> panels) => design.Panels
        .Where(saved => Unchanged(saved, panels) == null)
        .Select(saved => panels.Any(p => p.Id == saved.Id) ? $"{saved.Name} ({saved.Id}) has changed." : $"{saved.Name} ({saved.Id}) is not in the garment.")
        .ToList();
}

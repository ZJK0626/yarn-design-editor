using System.Globalization;
using System.Text.Json;

namespace YarnDesignEditor.Core;

// Reads a garment exported from CLO 3D. The file format is described in DESIGN.md Section 9.
// Coordinates stay as CLO writes them: millimetres, Y up in 3D.
public static class CloImport
{
    // The pattern JSON files in the folder of an OBJ export: the .json files there whose top level has a PatternList, as
    // pattern_api.ExportPatternJSON writes it. A design file or any other JSON file in the folder is not one. Sorted by
    // path. The import picks the pattern JSON this way, so the user picks only the OBJ (DESIGN.md Section 9).
    public static List<string> PatternJsonBeside(string objPath)
    {
        var found = new List<string>();
        foreach (string path in Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(objPath))!, "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            JsonDocument json;
            try
            {
                json = JsonDocument.Parse(File.ReadAllText(path));
            }
            catch (JsonException)
            {
                // Not JSON, so not a pattern JSON.
                continue;
            }
            using (json)
                if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("PatternList", out _))
                    found.Add(path);
        }
        return found;
    }

    // objPath: OBJ with the draped garment followed by the avatar.
    // patternJsonPath: file written by pattern_api.ExportPatternJSON.
    public static CloGarment Read(string objPath, string patternJsonPath)
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(patternJsonPath));
        string? unit = json.RootElement.GetProperty("Unit").GetString();
        if (unit != "mm")
            throw new InvalidDataException($"Pattern JSON unit is '{unit}'. Expected 'mm'.");
        List<JsonElement> patterns = json.RootElement.GetProperty("PatternList").EnumerateArray().ToList();
        // CLO writes an empty PatternList, and an OBJ without geometry, when the open project has no garment (seen
        // 2026-10-15 with the first run of tools/clo/export_for_yarn_editor.py).
        if (patterns.Count == 0)
            throw new InvalidDataException("The pattern JSON has no pattern pieces: the CLO project had no garment when it was exported. Open the garment in CLO and export again.");

        var positions = new List<Point3>();
        var uvs = new List<Point2>();
        var groups = new List<List<(int V, int T)>>(); // Face corners per usemtl group, three per triangle.
        static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);
        foreach (string line in File.ReadLines(objPath))
        {
            string[] p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0)
                continue;
            switch (p[0])
            {
                case "v":
                    positions.Add(new Point3(D(p[1]), D(p[2]), D(p[3])));
                    break;
                case "vt":
                    uvs.Add(new Point2(D(p[1]), D(p[2])));
                    break;
                case "usemtl":
                    groups.Add(new List<(int, int)>());
                    break;
                case "f":
                    if (p.Length != 4)
                        throw new InvalidDataException($"OBJ face with {p.Length - 1} corners. Only triangles are supported.");
                    for (int k = 1; k <= 3; k++)
                    {
                        string[] c = p[k].Split('/');
                        groups[^1].Add((int.Parse(c[0]) - 1, int.Parse(c[1]) - 1));
                    }
                    break;
            }
        }

        // The garment groups come first, one per pattern piece, in PatternList order. The avatar follows.
        if (groups.Count <= patterns.Count)
            throw new InvalidDataException(
                $"OBJ has {groups.Count} groups and the pattern JSON has {patterns.Count} pieces. " +
                "Expected one group per piece followed by the avatar. Export the OBJ with the avatar.");

        var panels = new List<Panel>();
        var outlines = new Dictionary<string, List<Point2>>();
        for (int i = 0; i < patterns.Count; i++)
        {
            var local = new Dictionary<int, int>();
            var vertices3d = new List<Point3>();
            var uvLocal = new List<Point2>();
            var triangles = new int[groups[i].Count];
            for (int c = 0; c < groups[i].Count; c++)
            {
                (int v, int t) = groups[i][c];
                if (v != t)
                    throw new InvalidDataException(
                        $"Garment group {i} uses vertex {v + 1} with UV {t + 1}. " +
                        "Vertex and UV indices must be equal, or the 2D and 3D meshes would differ.");
                if (!local.TryGetValue(v, out int index))
                {
                    index = vertices3d.Count;
                    local[v] = index;
                    vertices3d.Add(positions[v]);
                    uvLocal.Add(uvs[t]);
                }
                triangles[c] = index;
            }

            // UVs are local to each piece. Move the piece to its place in the CLO 2D window
            // by matching the bounding box centre of the UVs with that of the JSON outline.
            List<Point2> outline = patterns[i].GetProperty("ShapeInfo").GetProperty("LineList").EnumerateArray()
                .SelectMany(l => l.GetProperty("PointList").EnumerateArray())
                .Select(pt => pt.GetProperty("Position"))
                .Select(pos => new Point2(pos.GetProperty("x").GetDouble(), pos.GetProperty("y").GetDouble()))
                .ToList();
            double dx = (outline.Min(q => q.X) + outline.Max(q => q.X)) / 2 - (uvLocal.Min(q => q.X) + uvLocal.Max(q => q.X)) / 2;
            double dy = (outline.Min(q => q.Y) + outline.Max(q => q.Y)) / 2 - (uvLocal.Min(q => q.Y) + uvLocal.Max(q => q.Y)) / 2;

            outlines[patterns[i].GetProperty("ID").GetString()!] = outline;
            panels.Add(new Panel(
                patterns[i].GetProperty("ID").GetString()!,
                patterns[i].GetProperty("Name").GetString()!,
                vertices3d.ToArray(),
                uvLocal.Select(q => new Point2(q.X + dx, q.Y + dy)).ToArray(),
                triangles));
        }

        var avatarIndex = new Dictionary<int, int>();
        var avatarVertices = new List<Point3>();
        var avatarTriangles = new List<int>();
        foreach ((int v, int _) in groups.Skip(patterns.Count).SelectMany(g => g))
        {
            if (!avatarIndex.TryGetValue(v, out int index))
            {
                index = avatarVertices.Count;
                avatarIndex[v] = index;
                avatarVertices.Add(positions[v]);
            }
            avatarTriangles.Add(index);
        }

        // Seam pairs. LengthParam is a fraction of the whole outline perimeter of a piece, measured from the first
        // point of LineList[0] along LineList, and each side runs from fStart to fEnd (DESIGN.md Section 9).
        // A side is cut from the JSON outline, resampled every millimetre, and moved onto the nearest point of the
        // boundary of the panel's 2D mesh, which lies within half a millimetre of the outline.
        Dictionary<string, Panel> panelById = panels.ToDictionary(pn => pn.Id);
        var boundaries = new Dictionary<string, List<(Point2 A, Point2 B)>>();
        SeamSide Side(JsonElement side)
        {
            string id = side.GetProperty("ShapeID").GetString()!;
            List<Point2> outline = outlines[id];
            double perimeter = YarnPath.Length(outline);
            double start = side.GetProperty("LengthParam").GetProperty("fStart").GetDouble() * perimeter;
            double end = side.GetProperty("LengthParam").GetProperty("fEnd").GetDouble() * perimeter;
            List<Point2> cut = start <= end ? YarnPath.Slice(outline, start, end) : YarnPath.Slice(outline, end, start);
            if (start > end)
                cut.Reverse();

            var dense = new List<Point2> { cut[0] };
            for (int i = 0; i + 1 < cut.Count; i++)
            {
                double length = Math.Sqrt(Math.Pow(cut[i + 1].X - cut[i].X, 2) + Math.Pow(cut[i + 1].Y - cut[i].Y, 2));
                int steps = Math.Max(1, (int)Math.Ceiling(length));
                for (int k = 1; k <= steps; k++)
                    dense.Add(new Point2(cut[i].X + (cut[i + 1].X - cut[i].X) * k / steps, cut[i].Y + (cut[i + 1].Y - cut[i].Y) * k / steps));
            }

            if (!boundaries.ContainsKey(id))
                boundaries[id] = YarnPath.BoundaryEdges(panelById[id])
                    .Select(e => (panelById[id].Vertices2d[e.Item1], panelById[id].Vertices2d[e.Item2])).ToList();
            Point2 Snap(Point2 q)
            {
                Point2 best = q;
                double bestDistance = double.PositiveInfinity;
                foreach ((Point2 a, Point2 b) in boundaries[id])
                {
                    double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
                    double t = l2 == 0 ? 0 : Math.Clamp(((q.X - a.X) * dx + (q.Y - a.Y) * dy) / l2, 0, 1);
                    var onEdge = new Point2(a.X + t * dx, a.Y + t * dy);
                    double d = Math.Pow(q.X - onEdge.X, 2) + Math.Pow(q.Y - onEdge.Y, 2);
                    if (d < bestDistance)
                        (best, bestDistance) = (onEdge, d);
                }
                return best;
            }
            // Joints of the outline lines repeat a point, and snapping can move neighbours onto the same spot.
            // Rhino refuses a polyline with two equal points in a row, so keep only points that move on.
            var curve = new List<Point2>();
            foreach (Point2 q in dense.Select(Snap))
                if (curve.Count == 0 || Math.Abs(q.X - curve[^1].X) + Math.Abs(q.Y - curve[^1].Y) > 1e-3)
                    curve.Add(q);
            return new SeamSide(id, curve.ToArray());
        }

        var seams = new List<Seam>();
        foreach (JsonElement group in json.RootElement.GetProperty("SeamLinePairGroupList").EnumerateArray())
        {
            int k = 0;
            foreach (JsonElement pair in group.GetProperty("PairList").EnumerateArray())
                seams.Add(new Seam($"{group.GetProperty("Name").GetString()}/{k++}", Side(pair.GetProperty("First")), Side(pair.GetProperty("Second"))));
        }

        return new CloGarment(panels, seams, new TriangleMesh(avatarVertices.ToArray(), avatarTriangles.ToArray()));
    }
}

using System.Text.Json;
using Xunit;

namespace YarnDesignEditor.Core.Tests;

// M1 check on the CLO T-shirt sample in sample/clo.
public class CloImportTests
{
    // Test binaries run from tests/Core.Tests/bin/<Configuration>/net8.0/.
    static readonly string SampleDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo"));
    static readonly string ObjPath = Path.Combine(SampleDir, "OBJ.obj");
    static readonly string JsonPath = Path.Combine(SampleDir, "pattern.json");
    static readonly CloGarment Garment = CloImport.Read(ObjPath, JsonPath);

    [Fact]
    public void EveryPatternPieceBecomesOnePanel()
    {
        Assert.Equal(
            new[] { "Body_Front", "Body_Back", "Sleeves", "Sleeves", "Ribbing_1" },
            Garment.Panels.Select(p => p.Name));
    }

    [Fact]
    public void MeshesOfAPanelHaveTheSameVertexCountAndValidTriangles()
    {
        foreach (Panel p in Garment.Panels)
        {
            Assert.Equal(p.Vertices3d.Length, p.Vertices2d.Length);
            Assert.Equal(0, p.Triangles.Length % 3);
            Assert.All(p.Triangles, i => Assert.InRange(i, 0, p.Vertices3d.Length - 1));
        }
    }

    [Fact]
    public void Panel2dIsAtRealSize()
    {
        // The 2D pattern is the true-length reference. The draped 3D area differs only by fabric stretch.
        // Ribbing is stretched around the neck by about 12 percent in the sample.
        foreach (Panel p in Garment.Panels)
        {
            double area2d = 0, area3d = 0;
            for (int t = 0; t < p.Triangles.Length; t += 3)
            {
                Point2 a = p.Vertices2d[p.Triangles[t]], b = p.Vertices2d[p.Triangles[t + 1]], c = p.Vertices2d[p.Triangles[t + 2]];
                area2d += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y)) / 2;
                Point3 d = p.Vertices3d[p.Triangles[t]], e = p.Vertices3d[p.Triangles[t + 1]], f = p.Vertices3d[p.Triangles[t + 2]];
                double ux = e.X - d.X, uy = e.Y - d.Y, uz = e.Z - d.Z, wx = f.X - d.X, wy = f.Y - d.Y, wz = f.Z - d.Z;
                area3d += Math.Sqrt(Math.Pow(uy * wz - uz * wy, 2) + Math.Pow(uz * wx - ux * wz, 2) + Math.Pow(ux * wy - uy * wx, 2)) / 2;
            }
            Assert.InRange(area2d / area3d, 0.85, 1.05);
        }
    }

    [Fact]
    public void Panel2dOutlineMatchesPatternJsonOutline()
    {
        const double tolerance = 0.5; // mm
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(JsonPath));
        List<JsonElement> patterns = json.RootElement.GetProperty("PatternList").EnumerateArray().ToList();

        for (int i = 0; i < Garment.Panels.Count; i++)
        {
            Panel p = Garment.Panels[i];
            List<Point2> outline = patterns[i].GetProperty("ShapeInfo").GetProperty("LineList").EnumerateArray()
                .SelectMany(l => l.GetProperty("PointList").EnumerateArray())
                .Select(pt => pt.GetProperty("Position"))
                .Select(pos => new Point2(pos.GetProperty("x").GetDouble(), pos.GetProperty("y").GetDouble()))
                .ToList();

            // Boundary edges of the 2D mesh are the edges used by exactly one triangle.
            var edgeUse = new Dictionary<(int, int), int>();
            for (int t = 0; t < p.Triangles.Length; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = p.Triangles[t + k], b = p.Triangles[t + (k + 1) % 3];
                    var key = (Math.Min(a, b), Math.Max(a, b));
                    edgeUse[key] = edgeUse.GetValueOrDefault(key) + 1;
                }
            var boundary = edgeUse.Where(e => e.Value == 1).Select(e => (p.Vertices2d[e.Key.Item1], p.Vertices2d[e.Key.Item2])).ToList();
            var outlineSegments = outline.Zip(outline.Skip(1).Append(outline[0])).ToList();

            double outlineToMesh = outline.Max(q => boundary.Min(s => DistanceToSegment(q, s.Item1, s.Item2)));
            double meshToOutline = boundary.Max(s => outlineSegments.Min(o => DistanceToSegment(s.Item1, o.First, o.Second)));
            Assert.True(outlineToMesh < tolerance, $"{p.Name}: outline point {outlineToMesh:F3} mm from mesh boundary");
            Assert.True(meshToOutline < tolerance, $"{p.Name}: mesh boundary vertex {meshToOutline:F3} mm from outline");
        }
    }

    [Fact]
    public void PatternJsonIsFoundBesideTheObj()
    {
        Assert.Equal(new[] { JsonPath }, CloImport.PatternJsonBeside(ObjPath));

        // A design file, a file that is not JSON, and a JSON array next to the OBJ are not taken for the pattern JSON.
        string folder = Path.Combine(Path.GetTempPath(), "YarnEditorTest-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            string obj = Path.Combine(folder, "OBJ.obj");
            File.WriteAllText(obj, "");
            File.WriteAllText(Path.Combine(folder, "design.json"), "{ \"version\": 2, \"panels\": [], \"yarns\": [] }");
            File.WriteAllText(Path.Combine(folder, "notes.json"), "not JSON");
            File.WriteAllText(Path.Combine(folder, "list.json"), "[ 1, 2 ]");
            Assert.Empty(CloImport.PatternJsonBeside(obj));

            File.Copy(JsonPath, Path.Combine(folder, "pattern.json"));
            Assert.Equal(new[] { Path.Combine(folder, "pattern.json") }, CloImport.PatternJsonBeside(obj));

            // An export of a CLO project with no garment: the import says so, instead of failing on the OBJ.
            string empty = Path.Combine(folder, "empty.json");
            File.WriteAllText(empty, "{ \"PatternList\": [], \"Unit\": \"mm\", \"SeamLinePairGroupList\": [] }");
            File.WriteAllText(obj, "mtllib OBJ.mtl\n");
            Assert.Contains("no pattern pieces", Assert.Throws<InvalidDataException>(() => CloImport.Read(obj, empty)).Message);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    static double DistanceToSegment(Point2 q, Point2 a, Point2 b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double lengthSquared = dx * dx + dy * dy;
        double t = lengthSquared == 0 ? 0 : Math.Clamp(((q.X - a.X) * dx + (q.Y - a.Y) * dy) / lengthSquared, 0, 1);
        return Math.Sqrt(Math.Pow(q.X - (a.X + t * dx), 2) + Math.Pow(q.Y - (a.Y + t * dy), 2));
    }
}

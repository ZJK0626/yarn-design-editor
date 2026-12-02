using Xunit;
using Xunit.Abstractions;

namespace YarnDesignEditor.Core.Tests;

// M2 check: points mapped 2D to 3D to 2D return to the start.
public class PanelMappingTests
{
    readonly ITestOutputHelper output;

    public PanelMappingTests(ITestOutputHelper output) => this.output = output;

    // A 200 x 100 mm grid in 2D, rolled into a half cylinder in 3D without stretch.
    static Panel RolledGrid()
    {
        const int nx = 20, ny = 10;
        const double width = 200, height = 100, radius = width / Math.PI;
        var v2 = new List<Point2>();
        var v3 = new List<Point3>();
        for (int j = 0; j <= ny; j++)
            for (int i = 0; i <= nx; i++)
            {
                double x = width * i / nx, y = height * j / ny, angle = x / radius;
                v2.Add(new Point2(x, y));
                v3.Add(new Point3(radius * Math.Sin(angle), y, radius * Math.Cos(angle)));
            }
        var triangles = new List<int>();
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                int a = j * (nx + 1) + i, b = a + 1, c = a + nx + 1, d = c + 1;
                triangles.AddRange(new[] { a, b, d, a, d, c });
            }
        return new Panel("grid", "Grid", v3.ToArray(), v2.ToArray(), triangles.ToArray());
    }

    static double RoundTripError(Panel panel, Point2 p)
    {
        MeshPoint located = PanelMapping.Locate2d(panel, p)!.Value;
        Point3 p3 = PanelMapping.To3d(panel, located);
        Point2 back = PanelMapping.To2d(panel, PanelMapping.Closest3d(panel, p3));
        return Math.Sqrt((back.X - p.X) * (back.X - p.X) + (back.Y - p.Y) * (back.Y - p.Y));
    }

    [Fact]
    public void RoundTripOnRolledGridReturnsToStart()
    {
        Panel panel = RolledGrid();
        double worst = 0;
        for (double x = 0.5; x < 200; x += 3.7)
            for (double y = 0.5; y < 100; y += 3.1)
                worst = Math.Max(worst, RoundTripError(panel, new Point2(x, y)));
        Assert.True(worst < 1e-6, $"worst round trip error {worst} mm");
    }

    [Fact]
    public void MappingPreservesLengthOnRolledGrid()
    {
        // The roll has no stretch, so a straight 2D line keeps its length in 3D (up to the facets of the mesh).
        Panel panel = RolledGrid();
        Point3 previous = PanelMapping.To3d(panel, PanelMapping.Locate2d(panel, new Point2(10, 50))!.Value);
        double length3d = 0;
        for (double x = 11; x <= 190; x += 1)
        {
            Point3 p = PanelMapping.To3d(panel, PanelMapping.Locate2d(panel, new Point2(x, 50))!.Value);
            length3d += Math.Sqrt(Math.Pow(p.X - previous.X, 2) + Math.Pow(p.Y - previous.Y, 2) + Math.Pow(p.Z - previous.Z, 2));
            previous = p;
        }
        Assert.InRange(length3d, 180 * 0.99, 180.0);
    }

    [Fact]
    public void PointOutsidePanelIsNotLocated()
    {
        Assert.Null(PanelMapping.Locate2d(RolledGrid(), new Point2(-1, 50)));
        Assert.Null(PanelMapping.Locate2d(RolledGrid(), new Point2(100, 100.5)));
    }

    [Fact]
    public void RoundTripOnCloSamplePanelsReturnsToStart()
    {
        // Grid of points every 10 mm inside each panel of the CLO T-shirt sample.
        string dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo"));
        CloGarment garment = CloImport.Read(Path.Combine(dir, "OBJ.obj"), Path.Combine(dir, "pattern.json"));
        foreach (Panel panel in garment.Panels)
        {
            double minX = panel.Vertices2d.Min(v => v.X), maxX = panel.Vertices2d.Max(v => v.X);
            double minY = panel.Vertices2d.Min(v => v.Y), maxY = panel.Vertices2d.Max(v => v.Y);
            var errors = new List<double>();
            for (double x = minX; x <= maxX; x += 10)
                for (double y = minY; y <= maxY; y += 10)
                    if (PanelMapping.Locate2d(panel, new Point2(x, y)) is not null)
                        errors.Add(RoundTripError(panel, new Point2(x, y)));
            errors.Sort();
            output.WriteLine($"{panel.Name}: {errors.Count} points, median {errors[errors.Count / 2]:E2} mm, max {errors[^1]:E2} mm, over 0.01 mm: {errors.Count(e => e > 0.01)}");
            Assert.True(errors[^1] < 0.01, $"{panel.Name}: worst round trip error {errors[^1]} mm");
        }
    }
}

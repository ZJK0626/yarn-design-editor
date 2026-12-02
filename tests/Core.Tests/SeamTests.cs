using Xunit;
using Xunit.Abstractions;

namespace YarnDesignEditor.Core.Tests;

// M4 check: a point on a seam edge of panel A maps to the matching point on panel B,
// and both map to the same 3D location within tolerance.
public class SeamTests
{
    static readonly CloGarment Garment = CloImport.Read(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/OBJ.obj")),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/pattern.json")));

    readonly ITestOutputHelper output;

    public SeamTests(ITestOutputHelper output) => this.output = output;

    [Fact]
    public void AcrossMatchesByFractionOfLength()
    {
        // A 100 mm side sewn to a 50 mm side: the middle of one is sewn to the middle of the other.
        var a = new SeamSide("a", new[] { new Point2(0, 0), new Point2(100, 0) });
        var b = new SeamSide("b", new[] { new Point2(0, 10), new Point2(0, 60) });
        Point2 across = SeamMapping.Across(a, b, new Point2(50, 3));
        Assert.Equal(0, across.X, 9);
        Assert.Equal(35, across.Y, 9);
    }

    [Fact]
    public void SampleHasAllSeamsWithSidesOnTheirPanels()
    {
        Assert.Equal(15, Garment.Seams.Count);
        Dictionary<string, Panel> panels = Garment.Panels.ToDictionary(p => p.Id);
        foreach (Seam seam in Garment.Seams)
            foreach (SeamSide side in new[] { seam.A, seam.B })
            {
                Assert.True(YarnPath.Length(side.Curve) > 10, $"{seam.Id}: side on {side.PanelId} is too short");
                Assert.All(side.Curve, p => Assert.NotNull(PanelMapping.Locate2d(panels[side.PanelId], p)));
            }
    }

    [Fact]
    public void SeamSidesHaveNoRepeatedPoints()
    {
        // Rhino refuses a polyline with two equal points in a row, so the seam side would be lost on import.
        foreach (Seam seam in Garment.Seams)
            foreach (SeamSide side in new[] { seam.A, seam.B })
            {
                int repeated = side.Curve.Zip(side.Curve.Skip(1)).Count(pair => Math.Abs(pair.First.X - pair.Second.X) + Math.Abs(pair.First.Y - pair.Second.Y) <= 1e-3);
                Assert.True(repeated == 0, $"{seam.Id}: side on {side.PanelId} has {repeated} repeated points");
            }
    }

    [Fact]
    public void SewnPointsMeetIn3d()
    {
        const double tolerance = 1.0; // mm
        Dictionary<string, Panel> panels = Garment.Panels.ToDictionary(p => p.Id);
        double worst = 0;
        foreach (Seam seam in Garment.Seams)
        {
            Panel panelA = panels[seam.A.PanelId], panelB = panels[seam.B.PanelId];
            double lengthA = YarnPath.Length(seam.A.Curve);
            for (int k = 0; k <= 10; k++)
            {
                Point2 onA = YarnPath.Slice(seam.A.Curve, 0, lengthA * k / 10)[^1];
                Point2 onB = SeamMapping.Across(seam.A, seam.B, onA);
                Point3 a3 = PanelMapping.To3d(panelA, PanelMapping.Closest2d(panelA, onA));
                Point3 b3 = PanelMapping.To3d(panelB, PanelMapping.Closest2d(panelB, onB));
                double distance = Math.Sqrt(Math.Pow(a3.X - b3.X, 2) + Math.Pow(a3.Y - b3.Y, 2) + Math.Pow(a3.Z - b3.Z, 2));
                worst = Math.Max(worst, distance);
                Assert.True(distance < tolerance, $"{seam.Id} at {k * 10}%: sewn points are {distance:F2} mm apart in 3D");
            }
        }
        output.WriteLine($"Worst distance between sewn points in 3D: {worst:F3} mm");
    }
}

using Xunit;

namespace YarnDesignEditor.Core.Tests;

// Keep-out regions drawn by the user, and yarns spread over a region (meeting of 2026-10-28; Junke, 2026-11-10).
public class KeepOutAndFillTests
{
    static readonly YarnType Imu = YarnLibrary.Load().Single(t => t.Id == "imu");

    // A rectangle of `width` by `height` mm with its lower left corner at (0, 0), flat in 3D, with keep-out regions.
    static Panel Rectangle(double width, double height, params Point2[][] keepOut)
    {
        const int n = 20;
        var v2 = new List<Point2>();
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
                v2.Add(new Point2(i * width / n, j * height / n));
        var triangles = new List<int>();
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
                triangles.AddRange(new[] { a, b, d, a, d, c });
            }
        return new Panel("p", "p", v2.Select(p => new Point3(p.X, p.Y, 0)).ToArray(), v2.ToArray(), triangles.ToArray()) { KeepOut = keepOut };
    }

    static Point2[] Box(double minX, double minY, double maxX, double maxY) =>
        new[] { new Point2(minX, minY), new Point2(maxX, minY), new Point2(maxX, maxY), new Point2(minX, maxY) };

    static double Distance(Point2 a, Point2 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    [Fact]
    public void AYarnInAKeepOutRegionWarnsWhereItGoesIn()
    {
        Panel panel = Rectangle(300, 300, Box(100, 100, 200, 200));
        Assert.True(panel.InKeepOut(new Point2(150, 150)));
        Assert.False(panel.InKeepOut(new Point2(99, 150)));
        Assert.False(panel.InKeepOut(new Point2(150, 201)));

        // A 200 mm yarn along x through the region warns at the region's edge. Below the region it has no problem.
        YarnCheck through = YarnPlacement.Check(new[] { panel }, Imu, YarnPath.Straight(new Point2(20, 150), new Point2(30, 150), Imu.Length));
        Assert.Equal(YarnPlacement.KeepOutProblem, through.Problem);
        Assert.InRange(through.Where!.Value.X, 100, 101.5);
        Assert.Equal(150, through.Where.Value.Y, 6);
        Assert.Null(YarnPlacement.Check(new[] { panel }, Imu, YarnPath.Straight(new Point2(20, 50), new Point2(30, 50), Imu.Length)).Problem);

        // Without the region, the same yarn has no problem.
        Assert.Null(YarnPlacement.Check(new[] { Rectangle(300, 300) }, Imu, YarnPath.Straight(new Point2(20, 150), new Point2(30, 150), Imu.Length)).Problem);
    }

    [Fact]
    public void AWireGoesRoundAKeepOutRegion()
    {
        // Two short yarns on one line, 180 mm between their ends, and a region 60 mm wide and 180 mm high between them.
        YarnType type = Imu.WithLength(30);
        List<WireSection>? Wire(Panel panel)
        {
            (Terminal Start, Terminal End) left = Wiring.Terminals(YarnPlacement.Check(new[] { panel }, type, YarnPath.Straight(new Point2(30, 150), new Point2(60, 150), 30)))!.Value;
            (Terminal Start, Terminal End) right = Wiring.Terminals(YarnPlacement.Check(new[] { panel }, type, YarnPath.Straight(new Point2(240, 150), new Point2(270, 150), 30)))!.Value;
            return Wiring.Route(new[] { panel }, Array.Empty<Seam>(), Array.Empty<Obstacle>(), left.End, right.Start);
        }

        List<WireSection> straight = Wire(Rectangle(300, 300))!;
        Assert.InRange(straight.Sum(s => YarnPath.Length(s.Points)), 180, 185);

        Panel blocked = Rectangle(300, 300, Box(120, 60, 180, 240));
        List<WireSection> round = Wire(blocked)!;
        // Round the nearer end of the region: at least 2 * sqrt(60^2 + 90^2) + 60 = 276 mm.
        Assert.InRange(round.Sum(s => YarnPath.Length(s.Points)), 276, 330);
        Assert.All(round, section => Assert.Null(Wiring.InKeepOut(section)));
        Assert.All(round.SelectMany(s => s.Points), p => Assert.False(blocked.InKeepOut(p)));

        // A wire dragged through the region is found.
        var dragged = new WireSection(blocked, new List<Point2> { new(60, 150), new(150, 150), new(240, 150) });
        Assert.Equal(new Point2(150, 150), Wiring.InKeepOut(dragged));

        // A region from edge to edge leaves no way.
        Assert.Null(Wire(Rectangle(300, 300, Box(120, -10, 180, 310))));
    }

    [Fact]
    public void YarnsAreSpreadEvenlyOverARegion()
    {
        YarnType type = Imu.WithLength(30);
        Point2[] region = Box(50, 50, 350, 250);
        Panel panel = Rectangle(400, 300);
        var none = Array.Empty<(YarnType, YarnCheck)>();

        List<List<Point2>> six = RegionFill.Places(new[] { panel }, panel, region, type, 6, none);
        Assert.Equal(6, six.Count);
        List<YarnCheck> checks = six.Select(c => YarnPlacement.Check(new[] { panel }, type, c)).ToList();
        for (int i = 0; i < 6; i++)
        {
            // Each yarn is 30 mm long, along x, the longer side, wholly in the region, and has no problem, also not with the others.
            Assert.Equal(30, Distance(six[i][0], six[i][^1]), 6);
            Assert.Equal(six[i][0].Y, six[i][^1].Y, 6);
            Assert.All(checks[i].Path, p => Assert.True(Panel.Inside(region, p)));
            Assert.Null(YarnPlacement.CheckCircuit(checks[i], type, checks.Where((_, j) => j != i).Select(c => (type, c))).Problem);
        }
        // Six yarns in 300 by 200 mm lie about 100 mm apart: none nearer than 60 mm to another, middle to middle.
        List<Point2> middles = six.Select(c => new Point2((c[0].X + c[^1].X) / 2, (c[0].Y + c[^1].Y) / 2)).ToList();
        for (int i = 0; i < 6; i++)
            for (int j = i + 1; j < 6; j++)
                Assert.True(Distance(middles[i], middles[j]) >= 60, $"Yarns {i} and {j} are {Distance(middles[i], middles[j]):F0} mm apart.");

        // One yarn goes to the middle of the region, to within the grid of places, here 12.25 mm.
        List<Point2> one = RegionFill.Places(new[] { panel }, panel, region, type, 1, none).Single();
        Assert.InRange(Distance(new Point2((one[0].X + one[^1].X) / 2, (one[0].Y + one[^1].Y) / 2), new Point2(200, 150)), 0, 9);

        // With a keep-out region in the middle, no yarn goes into it.
        Panel withHole = Rectangle(400, 300, Box(150, 100, 250, 200));
        List<List<Point2>> around = RegionFill.Places(new[] { withHole }, withHole, region, type, 6, none);
        Assert.Equal(6, around.Count);
        Assert.All(around, c => Assert.Null(YarnPlacement.Check(new[] { withHole }, type, c).Problem));

        // A yarn longer than the region has no place in it, and a small region holds fewer yarns than asked for.
        Assert.Empty(RegionFill.Places(new[] { panel }, panel, region, Imu.WithLength(320), 3, none));
        Assert.InRange(RegionFill.Places(new[] { panel }, panel, Box(100, 100, 140, 104), type, 6, none).Count, 1, 5);
    }
}

using Xunit;

namespace YarnDesignEditor.Core.Tests;

// M8 step 1 check: the stretch of the fabric from each 2D triangle to its 3D triangle.
public class StretchTests
{
    // A 200 by 100 mm grid panel. Its 3D mesh is `to3d` applied to the 2D mesh.
    static Panel Grid(Func<Point2, Point3> to3d)
    {
        const int n = 10;
        var v2 = new List<Point2>();
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
                v2.Add(new Point2(i * 20.0, j * 10.0));
        var triangles = new List<int>();
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
                triangles.AddRange(new[] { a, b, d, a, d, c });
            }
        return new Panel("grid", "Grid", v2.Select(to3d).ToArray(), v2.ToArray(), triangles.ToArray());
    }

    [Theory]
    [InlineData(0)]  // stretched along x
    [InlineData(45)] // stretched along the diagonal
    public void MeshStretchedTenPercentInOneDirectionGivesTenPercent(double degrees)
    {
        // Stretch by 1.1 along the direction at `degrees`, then tilt the result out of the XY plane by 30 degrees.
        double ux = Math.Cos(degrees * Math.PI / 180), uy = Math.Sin(degrees * Math.PI / 180), tilt = 30 * Math.PI / 180;
        Panel panel = Grid(p =>
        {
            double along = p.X * ux + p.Y * uy;
            double x = p.X + 0.1 * along * ux, y = p.Y + 0.1 * along * uy;
            return new Point3(x, y * Math.Cos(tilt), y * Math.Sin(tilt));
        });
        Assert.All(Stretch.OfTriangles(panel), s =>
        {
            Assert.Equal(10, s.Largest, 9);
            Assert.Equal(10, s.Area, 9);
        });
    }

    [Fact]
    public void UnstretchedMeshGivesZero()
    {
        Assert.All(Stretch.OfTriangles(Grid(p => new Point3(p.Y, 5, p.X))), s =>
        {
            Assert.Equal(0, s.Largest, 9);
            Assert.Equal(0, s.Area, 9);
        });
    }

    [Fact]
    public void YarnWarnsWhereTheFabricStretchesAlongItMoreThanItAllows()
    {
        // The grid stretched 10 percent along x. A yarn along x meets 10 percent stretch, a yarn along y none.
        Panel panel = Grid(p => new Point3(1.1 * p.X, p.Y, 0));
        YarnType imu = YarnLibrary.Load().Single(t => t.Id == "imu");
        List<Point2> alongX = YarnPath.Straight(new Point2(20, 50), new Point2(30, 50), 150);
        List<Point2> alongY = YarnPath.Straight(new Point2(100, 10), new Point2(100, 20), 80);
        // The rule of the circuit would warn first on this mesh; it has its own test.
        YarnType strict = imu with { Length = 150, MaxStretch = 9, CircuitMaxStretch = 100 }, loose = strict with { MaxStretch = 11 };

        YarnCheck check = YarnPlacement.Check(new[] { panel }, strict, alongX);
        Assert.Contains("stretches 10%", check.Problem);
        Assert.NotNull(PanelMapping.Locate2d(panel, check.Where!.Value));
        Assert.Null(YarnPlacement.Check(new[] { panel }, loose, alongX).Problem);
        Assert.Null(YarnPlacement.Check(new[] { panel }, strict with { Length = 80 }, alongY).Problem);
        Assert.Equal(0, Stretch.Along(panel, 0, 0, 1), 9);
        Assert.Equal(10, Stretch.Along(panel, 0, 1, 0), 9);
    }

    [Fact]
    public void CircuitWarnsWhereTheFabricUnderItStretchesInAnyDirection()
    {
        // The grid stretched 10 percent along x. A circuit cannot stretch in any direction, so a yarn along y, which the
        // rule along the yarn lets pass, still warns at its circuit.
        Panel stretched = Grid(p => new Point3(1.1 * p.X, p.Y, 0));
        YarnType imu = YarnLibrary.Load().Single(t => t.Id == "imu") with { Length = 80, CircuitCenter = 40, MaxStretch = 100 };
        List<Point2> alongY = YarnPath.Straight(new Point2(100, 10), new Point2(100, 20), 80);

        YarnCheck check = YarnPlacement.Check(new[] { stretched }, imu with { CircuitMaxStretch = 9 }, alongY);
        Assert.Contains("under the circuit (FPC) stretches 10.0%", check.Problem);
        // The marker is on the circuit, 35 to 45 mm from the start.
        Assert.InRange(check.Where!.Value.Y, 10 + 35, 10 + 45);
        Assert.Null(YarnPlacement.Check(new[] { stretched }, imu with { CircuitMaxStretch = 11 }, alongY).Problem);
        Assert.Null(YarnPlacement.Check(new[] { Grid(p => new Point3(p.X, p.Y, 0)) }, imu with { CircuitMaxStretch = 9 }, alongY).Problem);
    }

    [Fact]
    public void CircuitWarnsWhenOnlyAnotherPoseStretchesTheFabricUnderIt()
    {
        // Unstretched as imported, stretched 5 percent along y in another pose. The most over the poses counts.
        Panel flat = Grid(p => new Point3(p.X, p.Y, 0));
        Panel posed = flat with { OtherPoses = new[] { flat.Vertices2d.Select(p => new Point3(p.X, 1.05 * p.Y, 0)).ToArray() } };
        YarnType imu = YarnLibrary.Load().Single(t => t.Id == "imu") with { Length = 80, CircuitCenter = 40, MaxStretch = 100 };
        List<Point2> alongX = YarnPath.Straight(new Point2(20, 50), new Point2(30, 50), 80);
        YarnType strict = imu with { CircuitMaxStretch = 4 };
        Assert.Null(YarnPlacement.Check(new[] { flat }, strict, alongX).Problem);
        Assert.Contains("stretches 5.0%", YarnPlacement.Check(new[] { posed }, strict, alongX).Problem);
    }

    [Fact]
    public void FitCircuitFindsTheNearestPlaceAlongTheYarnWhereTheFabricHardlyStretches()
    {
        // The grid stretched 10 percent along y where x < 100, and not at all from x = 120 on. A yarn along y = 50 from
        // x = 20 to 180 has its circuit at x = 30 to 40, in the stretched part.
        Panel panel = Grid(p => new Point3(p.X, p.X < 100 ? 1.1 * p.Y : p.Y, 0));
        YarnType imu = YarnLibrary.Load().Single(t => t.Id == "imu") with { Length = 160, CircuitCenter = 15, MaxStretch = 100, CircuitMaxStretch = 5 };
        List<Point2> yarn = YarnPath.Straight(new Point2(20, 50), new Point2(30, 50), 160);
        Assert.Contains("Fit circuit", YarnPlacement.Check(new[] { panel }, imu, yarn).Problem);

        double? place = YarnPlacement.CircuitPlaceThatFits(new[] { panel }, imu, yarn);
        Assert.NotNull(place);
        YarnType moved = imu.WithCircuitAt(place!.Value);
        Assert.Null(YarnPlacement.Check(new[] { panel }, moved, yarn).Problem);
        // The circuit lies where the fabric does not stretch, and one millimetre nearer it would not.
        Assert.InRange(20 + place.Value - 5, 100, 120);
        Assert.NotNull(YarnPlacement.Check(new[] { panel }, imu.WithCircuitAt(place.Value - 1), yarn).Problem);

        // Stretched everywhere: there is no place.
        Panel stretched = Grid(p => new Point3(p.X, 1.1 * p.Y, 0));
        Assert.Null(YarnPlacement.CircuitPlaceThatFits(new[] { stretched }, imu, yarn));
    }

    [Fact]
    public void WhenNoPlaceAlongTheYarnFitsTheWholeYarnMovesTheShortestWay()
    {
        // The grid stretched 10 percent along y where x < 100. A yarn along y at x = 40 lies in the stretched part all
        // along, so its circuit fits nowhere on it. The shortest shift that leaves it with no warning is toward +x.
        Panel panel = Grid(p => new Point3(p.X, p.X < 100 ? 1.1 * p.Y : p.Y, 0));
        YarnType imu = YarnLibrary.Load().Single(t => t.Id == "imu") with { Length = 80, CircuitCenter = 40, MaxStretch = 100, CircuitMaxStretch = 5 };
        List<Point2> yarn = YarnPath.Straight(new Point2(40, 10), new Point2(40, 20), 80);
        Assert.Null(YarnPlacement.CircuitPlaceThatFits(new[] { panel }, imu, yarn));

        List<Point2>? shifted = YarnPlacement.ShiftToFit(new[] { panel }, imu, yarn, null, Array.Empty<(YarnType, YarnCheck)>());
        Assert.NotNull(shifted);
        Assert.Null(YarnPlacement.Check(new[] { panel }, imu, shifted!).Problem);
        double dx = shifted![0].X - yarn[0].X, dy = shifted[0].Y - yarn[0].Y, distance = Math.Sqrt(dx * dx + dy * dy);
        // Its shape is kept, it moved toward +x into the part that does not stretch, and 2 mm less of that shift fails.
        Assert.All(Enumerable.Range(0, yarn.Count), i => Assert.Equal(dx, shifted[i].X - yarn[i].X, 9));
        Assert.True(dx > 50 && Math.Abs(dy) < 2, $"moved by ({dx:F1}, {dy:F1})");
        double back = (distance - 2) / distance;
        List<Point2> shorter = yarn.Select(p => new Point2(p.X + dx * back, p.Y + dy * back)).ToList();
        Assert.NotNull(YarnPlacement.Check(new[] { panel }, imu, shorter).Problem);
    }

    [Fact]
    public void RibbingIsTheMostStretchedPanelOfTheSample()
    {
        CloGarment garment = CloImport.Read(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/OBJ.obj")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/pattern.json")));
        var medians = garment.Panels.ToDictionary(p => p, p =>
        {
            (double Largest, double Area)[] stretch = Stretch.OfTriangles(p);
            Assert.All(stretch, s => Assert.True(double.IsFinite(s.Largest) && double.IsFinite(s.Area)));
            return stretch.Select(s => s.Largest).OrderBy(x => x).ElementAt(stretch.Length / 2);
        });
        Assert.Equal("Ribbing_1", medians.MaxBy(m => m.Value).Key.Name);
    }
}

using Xunit;

namespace YarnDesignEditor.Core.Tests;

public class YarnTests
{
    static readonly YarnType Imu = YarnLibrary.Load().Single(t => t.Id == "imu");

    // A panel made of a square grid, `size` mm wide, with the top right quarter removed when `lShape` is true.
    static Panel GridPanel(double size, bool lShape)
    {
        const int n = 20;
        double cell = size / n;
        var v2 = new List<Point2>();
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
                v2.Add(new Point2(i * cell, j * cell));
        var triangles = new List<int>();
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                if (lShape && i >= n / 2 && j >= n / 2)
                    continue;
                int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
                triangles.AddRange(new[] { a, b, d, a, d, c });
            }
        return new Panel("grid", "Grid", v2.Select(p => new Point3(p.X, p.Y, 0)).ToArray(), v2.ToArray(), triangles.ToArray());
    }

    [Fact]
    public void LibraryHasAllNineYarnTypes()
    {
        IReadOnlyList<YarnType> types = YarnLibrary.Load();
        Assert.Equal(9, types.Count);
        // From the hardware team and Junke, 2026-10-22, for every type: a rigid circuit (FPC) of about 10 mm, a bend radius
        // of about 5 mm, and at most 10 percent stretch. None of the values is a placeholder now.
        Assert.All(types, t =>
        {
            Assert.Equal(10, t.CircuitLength);
            Assert.Equal(5, t.MinBendRadius);
            Assert.Equal(10, t.MaxStretch);
            Assert.Equal(t.Length / 2, t.CircuitCenter);
            // Every value says where it comes from (DESIGN.md M8 step 4).
            Assert.All(YarnType.ValueNames, n => Assert.False(string.IsNullOrWhiteSpace(t.Sources[n])));
            Assert.All(YarnType.ValueNames, n => Assert.False(t.IsPlaceholder(n)));
        });
    }

    [Fact]
    public void SampledCurvePassesThroughControlPointsAndIsStraightForCollinearPoints()
    {
        var controls = new[] { new Point2(0, 0), new Point2(50, 0), new Point2(130, 0), new Point2(250, 0) };
        List<Point2> path = YarnPath.Sample(controls, YarnPath.SampleStep);
        Assert.Equal(250, YarnPath.Length(path), 6);
        Assert.All(path, p => Assert.Equal(0, p.Y, 9));
        Assert.Equal(new Point2(0, 0), path[0]);
        Assert.Equal(new Point2(250, 0), path[^1]);
    }

    [Fact]
    public void SliceCutsAtExactArcLength()
    {
        List<Point2> path = YarnPath.Sample(new[] { new Point2(0, 0), new Point2(300, 0) }, YarnPath.SampleStep);
        List<Point2> part = YarnPath.Slice(path, 20.5, 220.5);
        Assert.Equal(200, YarnPath.Length(part), 6);
        Assert.Equal(20.5, part[0].X, 6);
    }

    [Fact]
    public void MinRadiusOfACircleIsItsRadius()
    {
        List<Point2> circle = Enumerable.Range(0, 315).Select(i => new Point2(50 * Math.Cos(i / 50.0), 50 * Math.Sin(i / 50.0))).ToList();
        Assert.Equal(50, YarnPath.Sharpest(circle).Radius, 3);
    }

    [Fact]
    public void NearestOnOutlineFindsTheClosestEdgePoint()
    {
        (Point2 point, double distance) = YarnPath.NearestOnOutline(GridPanel(300, true), new Point2(200, 160));
        // The nearest edge is y = 150, the lower edge of the missing quarter of the L.
        Assert.Equal(new Point2(200, 150), point);
        Assert.Equal(10, distance, 9);
    }

    [Fact]
    public void StraightYarnHasTheYarnLengthTowardTheTarget()
    {
        List<Point2> controls = YarnPath.Straight(new Point2(10, 10), new Point2(13, 14), Imu.Length);
        Assert.Equal(new Point2(10, 10), controls[0]);
        Assert.Equal(10 + 0.6 * Imu.Length, controls[^1].X, 9);
        Assert.Equal(10 + 0.8 * Imu.Length, controls[^1].Y, 9);
        // Control points every 40 mm, so the yarn can be bent like one along an edge.
        Assert.Equal(6, controls.Count);
        // Exactly the yarn length: rounding must not report it as too short.
        YarnCheck check = YarnPlacement.Check(new[] { GridPanel(300, false) }, Imu, YarnPath.Straight(new Point2(20, 20), new Point2(21, 20.5), Imu.Length));
        Assert.Null(check.Problem);
    }

    [Fact]
    public void PullingAControlPointKeepsTheYarnLength()
    {
        List<Point2> controls = YarnPath.Straight(new Point2(0, 0), new Point2(1, 0), Imu.Length);
        double[] before = controls.Zip(controls.Skip(1)).Select(s => Math.Sqrt(Math.Pow(s.Second.X - s.First.X, 2) + Math.Pow(s.Second.Y - s.First.Y, 2))).ToArray();

        // Pull the end point back toward the start, a middle point sideways beyond its reach, and the start.
        foreach ((int index, Point2 target, Point2 expected) in new[]
        {
            (controls.Count - 1, new Point2(120, 30), new Point2(120, 30)),
            // The start is held and the first two segments are 80 mm long, so the point stops 80 mm from the start.
            (2, new Point2(80, 60), new Point2(64, 48)),
            (0, new Point2(30, -40), new Point2(30, -40)),
        })
        {
            List<Point2> pulled = YarnPath.Pull(controls, index, target, Imu.Length);
            Assert.Equal(expected.X, pulled[index].X, 3);
            Assert.Equal(expected.Y, pulled[index].Y, 3);
            // The end away from the dragged point stays where it was (Junke, 2026-10-15).
            if (index == 0)
                Assert.Equal(controls[^1], pulled[^1]);
            else
                Assert.Equal(controls[0], pulled[0]);
            double[] after = pulled.Zip(pulled.Skip(1)).Select(s => Math.Sqrt(Math.Pow(s.Second.X - s.First.X, 2) + Math.Pow(s.Second.Y - s.First.Y, 2))).ToArray();
            Assert.Equal(before, after, new ToleranceComparer(1e-6));
            // The curve through the points is at least as long as the yarn, so the yarn is never too short.
            Assert.True(YarnPath.Length(YarnPath.Sample(pulled, YarnPath.SampleStep)) >= Imu.Length - 1e-6);
        }
    }

    [Fact]
    public void YarnPulledStraightOrWithAPointRemovedStillFits()
    {
        // A bent yarn whose curve is exactly the yarn length. The polyline through its points is shorter than the
        // curve, so pulled straight it was too short (Junke, 2026-10-15).
        var bent = new List<Point2> { new(0, 0), new(40, 30), new(80, 0), new(120, 30), new(160, 0), new(200, 30) };
        YarnPath.ReachLength(bent, 400);
        Assert.True(YarnPath.Length(YarnPath.Sample(bent, YarnPath.SampleStep)) >= 400 - 1e-6);
        int last = bent.Count - 1;

        // Drag the end far away, and the start: the yarn lines up straight and its free end moves out.
        foreach (int index in new[] { last, 0 })
        {
            List<Point2> pulled = YarnPath.Pull(bent, index, index == 0 ? new Point2(-500, -500) : new Point2(900, 500), 400);
            Assert.Equal(index == 0 ? bent[^1] : bent[0], index == 0 ? pulled[^1] : pulled[0]);
            Assert.True(YarnPath.Length(YarnPath.Sample(pulled, YarnPath.SampleStep)) >= 400 - 1e-6);
            Assert.Null(YarnPlacement.Check(new[] { GridPanel(2000, false) }, Imu with { Length = 400 },
                pulled.Select(p => new Point2(p.X + 1000, p.Y + 1000)).ToList()).Problem);
        }

        // Remove a middle point: the end moves out until the yarn fits.
        List<Point2> removed = bent.Where((p, i) => i != 2).ToList();
        YarnPath.ReachLength(removed, 400);
        Assert.Equal(bent[0], removed[0]);
        Assert.True(YarnPath.Length(YarnPath.Sample(removed, YarnPath.SampleStep)) >= 400 - 1e-6);
    }

    sealed class ToleranceComparer : IEqualityComparer<double>
    {
        readonly double tolerance;
        public ToleranceComparer(double tolerance) => this.tolerance = tolerance;
        public bool Equals(double a, double b) => Math.Abs(a - b) <= tolerance;
        public int GetHashCode(double value) => 0;
    }

    [Fact]
    public void YarnInsidePanelIsAccepted()
    {
        Panel panel = GridPanel(300, false);
        YarnCheck check = YarnPlacement.Check(new[] { panel }, Imu, new[] { new Point2(20, 20), new Point2(150, 100), new Point2(280, 150) });
        Assert.Null(check.Problem);
        Assert.Null(check.Where);
        Assert.Same(panel, check.Panel);
        Assert.Equal(Imu.Length, YarnPath.Length(check.Path), 6);
    }

    [Fact]
    public void TooShortPathIsReportedAtItsEnd()
    {
        YarnCheck check = YarnPlacement.Check(new[] { GridPanel(300, false) }, Imu, new[] { new Point2(20, 20), new Point2(100, 20) });
        Assert.Contains("shorter", check.Problem);
        Assert.Equal(80, YarnPath.Length(check.Path), 6);
        Assert.Equal(new Point2(100, 20), check.Where);
    }

    [Fact]
    public void YarnLeavingThePanelIsReportedWhereItLeaves()
    {
        YarnCheck check = YarnPlacement.Check(new[] { GridPanel(300, false) }, Imu, new[] { new Point2(150, 150), new Point2(400, 150) });
        Assert.Equal(YarnPlacement.OutsideProblem, check.Problem);
        Assert.Equal(300, check.Where!.Value.X, 6);
        Assert.Equal(150, check.Where.Value.Y, 6);
    }

    [Fact]
    public void YarnCuttingAcrossTheConcaveCornerIsRejected()
    {
        // Both ends are inside the L, but the straight yarn passes through the missing quarter.
        YarnCheck check = YarnPlacement.Check(new[] { GridPanel(300, true) }, Imu, new[] { new Point2(290, 140), new Point2(140, 290) });
        Assert.Equal(YarnPlacement.OutsideProblem, check.Problem);
        // It leaves the L through the edge y = 150 of the missing quarter, at x = 280.
        Assert.Equal(280, check.Where!.Value.X, 6);
        Assert.Equal(150, check.Where.Value.Y, 6);
    }

    [Fact]
    public void SharpBendIsReportedAtTheBend()
    {
        // A V with a 5 mm wide tip, about 110 mm from the start, so it lies on the 200 mm yarn.
        YarnCheck check = YarnPlacement.Check(new[] { GridPanel(300, false) }, Imu,
            new[] { new Point2(100, 150), new Point2(150, 50), new Point2(155, 50), new Point2(250, 250) });
        Assert.Contains("bends too sharply", check.Problem);
        Assert.InRange(check.Where!.Value.X, 145, 160);
        Assert.InRange(check.Where.Value.Y, 45, 60);
    }

    [Theory]
    [InlineData(250, 320)] // at a shallow angle, as in Junke's screenshot of 2026-10-09
    [InlineData(150, 400)] // straight at the edge
    public void StraightYarnTowardAnEdgeTurnsAlongItInsideThePanel(double towardX, double towardY)
    {
        Panel panel = GridPanel(300, false);
        Point2 start = new(150, 250);
        List<Point2> controls = YarnPath.StraightInside(new[] { panel }, Array.Empty<Seam>(), start, new Point2(towardX, towardY), Imu);
        YarnCheck check = YarnPlacement.Check(new[] { panel }, Imu, controls);
        Assert.Null(check.Problem);
        Assert.Equal(start, controls[0]);
        Assert.Equal(Imu.Length, YarnPath.Length(check.Path), 6);
        // The part along the edge runs EdgeMargin inside it. Where the yarn turns, the smooth curve swings out a little
        // past that line: 3.1 mm when it heads straight at the edge, since the bend radius is 5 mm (2026-10-22; 2.6 mm with
        // 10 mm). It must still keep 1.5 mm from the edge.
        Assert.True(check.Path.Max(p => p.Y) <= 300 - 1.5, $"highest point {check.Path.MaxBy(p => p.Y)}");
    }

    [Fact]
    public void StraightYarnThatMeetsTheEdgePastTheEndPointKeepsGoingForward()
    {
        // Junke's screenshot of 2026-10-09: the end point is just inside the edge, so the straight line meets the edge
        // past it. Heading up and to the right, the yarn must turn right along the top edge, not back to the left.
        Panel panel = GridPanel(300, false);
        // The straight part is about 150 mm long and meets the edge near x = 141, so about 50 mm run along the edge.
        List<Point2> controls = YarnPath.StraightInside(new[] { panel }, Array.Empty<Seam>(), new Point2(100, 150), new Point2(140, 290), Imu);
        YarnCheck check = YarnPlacement.Check(new[] { panel }, Imu, controls);
        Assert.Null(check.Problem);
        Assert.True(check.Path[^1].X > 170, $"the yarn ends at {check.Path[^1]}");
    }

    [Theory]
    [InlineData(30, 50, 10, 290)]   // up along the left edge, toward the top left corner
    [InlineData(150, 250, 250, 320)] // along the top edge
    public void GeneratedControlPointsEndWithTheYarn(double startX, double startY, double towardX, double towardY)
    {
        // Junke's screenshot of 2026-10-09: control points past the end of the yarn bent its end into a hook.
        Panel panel = GridPanel(300, false);
        foreach (List<Point2> controls in new[]
        {
            YarnPath.StraightInside(new[] { panel }, Array.Empty<Seam>(), new Point2(startX, startY), new Point2(towardX, towardY), Imu),
            YarnPath.AlongEdge(panel, new Point2(startX, startY), new Point2(towardX, towardY), Imu),
        })
        {
            YarnCheck check = YarnPlacement.Check(new[] { panel }, Imu, controls);
            Assert.Null(check.Problem);
            double curve = YarnPath.Length(YarnPath.Sample(controls, YarnPath.SampleStep));
            Assert.InRange(curve, Imu.Length - 1e-6, Imu.Length + 1);
        }
    }

    [Fact]
    public void StraightYarnClearOfTheEdgesStaysStraight()
    {
        Panel panel = GridPanel(300, false);
        Assert.Equal(YarnPath.Straight(new Point2(20, 20), new Point2(21, 20.5), Imu.Length),
            YarnPath.StraightInside(new[] { panel }, Array.Empty<Seam>(), new Point2(20, 20), new Point2(21, 20.5), Imu));
    }

    [Fact]
    public void InsertedControlPointLiesOnTheCurveBetweenItsNeighbours()
    {
        List<Point2> straight = YarnPath.Straight(new Point2(0, 0), new Point2(1, 0), Imu.Length);
        List<Point2> inserted = YarnPath.InsertControl(straight, new Point2(90, 3));
        Assert.Equal(straight.Count + 1, inserted.Count);
        Assert.Equal(new Point2(90, 0), inserted[3]);

        // On a bent yarn the curve barely changes.
        var bent = new List<Point2> { new(0, 0), new(40, 20), new(80, 10), new(120, 40), new(160, 30), new(200, 60) };
        List<Point2> before = YarnPath.Sample(bent, YarnPath.SampleStep);
        List<Point2> after = YarnPath.Sample(YarnPath.InsertControl(bent, new Point2(100, 30)), YarnPath.SampleStep);
        double worst = after.Max(a => before.Min(b => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2))));
        Assert.True(worst < 1, $"curve moved {worst} mm");
    }

    [Fact]
    public void DefaultPathFollowsTheEdgeOfTheConcaveCornerAndIsValid()
    {
        // Start near the inner corner of the L, heading up along its inner vertical edge (x = 150).
        Panel panel = GridPanel(300, true);
        List<Point2> controls = YarnPath.AlongEdge(panel, new Point2(140, 200), new Point2(140, 290), Imu);
        YarnCheck check = YarnPlacement.Check(new[] { panel }, Imu, controls);
        Assert.Null(check.Problem);
        // The yarn runs EdgeMargin inside the edge x = 150, within 1 mm, before it turns toward the top edge.
        Assert.Equal(150 - YarnPath.EdgeMargin, controls[0].X, 6);
        double drift = check.Path.Take(50).Max(p => Math.Abs(p.X - (150 - YarnPath.EdgeMargin)));
        Assert.True(drift < 1, $"drift {drift} mm");
    }
}

// The case that started the curved yarns: a yarn along the V-neck of the T-shirt sample.
public class YarnOnSampleTests
{
    // The bottom of the V-neck: walk down the vertical centre line from the top until the point is on the panel.
    static Point2 VBottom(Panel front)
    {
        double centerX = (front.Vertices2d.Min(v => v.X) + front.Vertices2d.Max(v => v.X)) / 2;
        double y = front.Vertices2d.Max(v => v.Y);
        while (PanelMapping.Locate2d(front, new Point2(centerX, y)) == null)
            y -= 0.1;
        return new Point2(centerX, y);
    }

    [Fact]
    public void DefaultPathAlongTheVNeckIsValid()
    {
        string dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo"));
        CloGarment garment = CloImport.Read(Path.Combine(dir, "OBJ.obj"), Path.Combine(dir, "pattern.json"));
        Panel front = garment.Panels.Single(p => p.Name == "Body_Front");
        // These tests are about the shape of yarns on the sample. The rule of the circuit's stretch (2026-10-28) has its own tests in StretchTests.
        YarnType imu = YarnLibrary.Load().Single(t => t.Id == "imu") with { CircuitMaxStretch = 100 };

        Point2 vBottom = VBottom(front);

        // Start on the left side of the V, 40 mm up from its bottom, and head up toward the shoulder.
        Point2 start = new(vBottom.X - 25, vBottom.Y + 35);
        List<Point2> controls = YarnPath.AlongEdge(front, start, new Point2(start.X - 40, start.Y + 60), imu);
        YarnCheck check = YarnPlacement.Check(garment.Panels, imu, controls);
        Assert.Null(check.Problem);
        Assert.Same(front, check.Panel);
    }

    [Fact]
    public void DefaultPathAroundTheBottomOfTheVNeckIsValid()
    {
        // The case found in Rhino: start low on the left side of the V and head down, around the bottom of the V.
        string dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo"));
        CloGarment garment = CloImport.Read(Path.Combine(dir, "OBJ.obj"), Path.Combine(dir, "pattern.json"));
        Panel front = garment.Panels.Single(p => p.Name == "Body_Front");
        // These tests are about the shape of yarns on the sample. The rule of the circuit's stretch (2026-10-28) has its own tests in StretchTests.
        YarnType led = YarnLibrary.Load().Single(t => t.Id == "led") with { CircuitMaxStretch = 100 };
        Point2 vBottom = VBottom(front);

        Point2 start = new(vBottom.X - 15, vBottom.Y + 15);
        List<Point2> controls = YarnPath.AlongEdge(front, start, new Point2(vBottom.X, vBottom.Y - 10), led);
        YarnCheck check = YarnPlacement.Check(garment.Panels, led, controls);
        Assert.Null(check.Problem);
        // The yarn passes below the bottom of the V.
        Assert.True(check.Path.Exists(p => Math.Abs(p.X - vBottom.X) < 2 && p.Y < vBottom.Y),
            $"V bottom {vBottom}; path from {check.Path[0]} to {check.Path[^1]}; lowest {check.Path.MinBy(p => p.Y)}; controls {controls.Count}");
    }
}

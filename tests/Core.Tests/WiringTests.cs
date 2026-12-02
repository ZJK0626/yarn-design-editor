using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace YarnDesignEditor.Core.Tests;

// M7 steps 1 and 2: the terminals of a yarn, the chain of the bus, and the route of a wire.
public class WiringTests
{
    static readonly YarnType Imu = YarnLibrary.Load().Single(t => t.Id == "imu");
    static readonly YarnType Microcontroller = YarnLibrary.Load().Single(t => t.Id == "microcontroller");

    static readonly CloGarment Garment = CloImport.Read(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/OBJ.obj")),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/pattern.json")));

    readonly ITestOutputHelper output;

    public WiringTests(ITestOutputHelper output) => this.output = output;

    // A rectangle of `width` by `height` mm with its lower left corner at (x, y), flat in 3D.
    static Panel Rectangle(string id, double x, double y, double width, double height)
    {
        const int n = 20;
        var v2 = new List<Point2>();
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
                v2.Add(new Point2(x + i * width / n, y + j * height / n));
        var triangles = new List<int>();
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
                triangles.AddRange(new[] { a, b, d, a, d, c });
            }
        return new Panel(id, id, v2.Select(p => new Point3(p.X, p.Y, 0)).ToArray(), v2.ToArray(), triangles.ToArray());
    }

    [Fact]
    public void TerminalsAreTheEndsOfTheYarnOnTheirPanels()
    {
        // As in SeamCrossingTests: the right edge of A is sewn to the bottom edge of B, laid out turned. The yarn starts
        // in A and ends 150 mm into B.
        Panel a = Rectangle("a", 0, 0, 100, 100), b = Rectangle("b", 300, 0, 100, 300);
        var seam = new Seam("s", new SeamSide("a", new[] { new Point2(100, 0), new Point2(100, 100) }),
            new SeamSide("b", new[] { new Point2(300, 0), new Point2(400, 0) }));
        YarnCheck check = YarnPlacement.Check(new[] { a, b }, Imu, YarnPath.Straight(new Point2(50, 50), new Point2(60, 50), Imu.Length), new[] { seam });

        (Terminal start, Terminal end) = Wiring.Terminals(check)!.Value;
        Assert.Same(a, start.Panel);
        Assert.Equal(new Point2(50, 50), start.Point);
        Assert.Equal(50, start.Point3d.X, 6);
        Assert.Same(b, end.Panel);
        Assert.Equal(350, end.Point.X, 6);
        Assert.Equal(150, end.Point.Y, 6);
        Assert.Equal(150, end.Point3d.Y, 6);
        // The yarn runs along x in A and, past the seam, along y in B: it starts going back along x and ends going on along y.
        Assert.Equal(-1, start.Outward.X, 6);
        Assert.Equal(0, start.Outward.Y, 6);
        Assert.Equal(0, end.Outward.X, 6);
        Assert.Equal(1, end.Outward.Y, 6);

        // A yarn that starts off every panel has no terminals.
        Assert.Null(Wiring.Terminals(YarnPlacement.Check(new[] { a, b }, Imu, YarnPath.Straight(new Point2(-500, 50), new Point2(-490, 50), Imu.Length))));
    }

    static readonly Panel Dummy = Rectangle("d", 0, 0, 1, 1);

    static double Distance(Terminal p, Terminal q) =>
        Math.Sqrt(Math.Pow(p.Point3d.X - q.Point3d.X, 2) + Math.Pow(p.Point3d.Y - q.Point3d.Y, 2) + Math.Pow(p.Point3d.Z - q.Point3d.Z, 2));

    static double Length(IReadOnlyList<(Terminal Start, Terminal End)> yarns, IReadOnlyList<ChainLink> chain) =>
        Enumerable.Range(0, chain.Count - 1).Sum(i => Distance(Wiring.Out(yarns[chain[i].Yarn], chain[i].Reversed), Wiring.In(yarns[chain[i + 1].Yarn], chain[i + 1].Reversed)));

    static List<(Terminal Start, Terminal End)> RandomYarns(Random random, int count)
    {
        Terminal At() => new(Dummy, default, new Point3(random.NextDouble() * 500, random.NextDouble() * 500, random.NextDouble() * 300), new Point2(1, 0));
        return Enumerable.Range(0, count).Select(_ => (At(), At())).ToList();
    }

    // The shortest of all chains, found by trying every order and every way through each yarn.
    static double Shortest(IReadOnlyList<(Terminal Start, Terminal End)> yarns, int first)
    {
        List<int> others = Enumerable.Range(0, yarns.Count).Where(i => i != first).ToList();
        double best = double.PositiveInfinity;
        IEnumerable<List<int>> Orders(List<int> left) => left.Count == 0
            ? new[] { new List<int>() }
            : left.SelectMany(y => Orders(left.Where(o => o != y).ToList()).Select(rest => rest.Prepend(y).ToList()));
        foreach (List<int> order in Orders(others))
            for (int ways = 0; ways < 1 << (order.Count + 1); ways++)
            {
                var chain = new List<ChainLink> { new(first, (ways & 1) != 0) };
                chain.AddRange(order.Select((y, i) => new ChainLink(y, (ways & (2 << i)) != 0)));
                best = Math.Min(best, Length(yarns, chain));
            }
        return best;
    }

    [Fact]
    public void ChainIsTheShortestOfAllOrders()
    {
        var random = new Random(7);
        for (int trial = 0; trial < 30; trial++)
        {
            List<(Terminal Start, Terminal End)> yarns = RandomYarns(random, 1 + trial % 6);
            int first = random.Next(yarns.Count);
            List<ChainLink> chain = Wiring.Chain(yarns, first);
            Assert.Equal(first, chain[0].Yarn);
            Assert.Equal(Enumerable.Range(0, yarns.Count), chain.Select(l => l.Yarn).OrderBy(y => y));
            Assert.Equal(Shortest(yarns, first), Length(yarns, chain), 9);
        }
    }

    [Fact]
    public void ManyYarnsAreAllJoinedOnce()
    {
        // More yarns than are tried in every order: the nearest terminal comes next.
        List<(Terminal Start, Terminal End)> yarns = RandomYarns(new Random(3), 16);
        List<ChainLink> chain = Wiring.Chain(yarns, 5);
        Assert.Equal(5, chain[0].Yarn);
        Assert.Equal(Enumerable.Range(0, 16), chain.Select(l => l.Yarn).OrderBy(y => y));
    }

    static double DistanceToSegment(Point2 q, Point2 a, Point2 b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
        double t = l2 == 0 ? 0 : Math.Clamp(((q.X - a.X) * dx + (q.Y - a.Y) * dy) / l2, 0, 1);
        return Math.Sqrt(Math.Pow(q.X - (a.X + t * dx), 2) + Math.Pow(q.Y - (a.Y + t * dy), 2));
    }

    static double DistanceToLine(IReadOnlyList<Point2> line, Point2 q) =>
        Enumerable.Range(0, line.Count - 1).Min(i => DistanceToSegment(q, line[i], line[i + 1]));

    // Points every 0.5 mm along a section.
    static IEnumerable<Point2> Samples(WireSection section) => Enumerable.Range(0, section.Points.Count - 1).SelectMany(i =>
    {
        Point2 a = section.Points[i], b = section.Points[i + 1];
        int steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2)) / 0.5));
        return Enumerable.Range(0, steps + 1).Select(k => new Point2(a.X + (b.X - a.X) * k / steps, a.Y + (b.Y - a.Y) * k / steps));
    });

    // The edges of a panel's 2D mesh used by one triangle only, that is, its outline.
    static List<(Point2 A, Point2 B)> Outline(Panel panel)
    {
        var use = new Dictionary<(int, int), int>();
        for (int t = 0; t < panel.Triangles.Length; t += 3)
            for (int k = 0; k < 3; k++)
            {
                int a = panel.Triangles[t + k], b = panel.Triangles[t + (k + 1) % 3];
                use[(Math.Min(a, b), Math.Max(a, b))] = use.GetValueOrDefault((Math.Min(a, b), Math.Max(a, b))) + 1;
            }
        return use.Where(e => e.Value == 1).Select(e => (panel.Vertices2d[e.Key.Item1], panel.Vertices2d[e.Key.Item2])).ToList();
    }

    // The clearance these tests give a wall to route round.
    const double Clearance = 5;

    [Fact]
    public void WireGoesAroundAYarnAndAcrossASeam()
    {
        // As in TerminalsAreTheEndsOfTheYarnOnTheirPanels: the right edge of A is sewn to the bottom edge of B. A yarn
        // stands up from the bottom of A like a wall, 70 mm high, between the two terminals.
        Panel a = Rectangle("a", 0, 0, 100, 100), b = Rectangle("b", 300, 0, 100, 300);
        var seam = new Seam("s", new SeamSide("a", new[] { new Point2(100, 0), new Point2(100, 100) }),
            new SeamSide("b", new[] { new Point2(300, 0), new Point2(400, 0) }));
        var wall = new List<Point2> { new(60, 0), new(60, 70) };
        // The wire leaves `from` along x and comes to `to` from below, from the seam.
        Terminal from = new(a, new Point2(20, 20), new Point3(20, 20, 0), new Point2(1, 0)), to = new(b, new Point2(350, 100), new Point3(350, 100, 0), new Point2(0, -1));

        List<WireSection> wire = Wiring.Route(new[] { a, b }, new[] { seam }, new[] { new Obstacle(a, wall, Clearance) }, from, to)!;
        Assert.Equal(new[] { "a", "b" }, wire.Select(s => s.Panel.Id));
        Assert.Equal(from.Point, wire[0].Points[0]);
        Assert.Equal(to.Point, wire[^1].Points[^1]);
        // It leaves A on the seam and comes onto B at the point sewn to it.
        Assert.Equal(100, wire[0].Points[^1].X, 6);
        Assert.Equal(wire[0].Points[^1].Y, wire[1].Points[0].X - 300, 6);
        Assert.Equal(0, wire[1].Points[0].Y, 6);
        // Over the wall, keeping 5 mm from it and from the edges of A that are not sewn.
        Assert.Contains(wire[0].Points, p => p.Y > 70);
        foreach (Point2 p in Samples(wire[0]).Where(p => Math.Sqrt(Math.Pow(p.X - 20, 2) + Math.Pow(p.Y - 20, 2)) > 10))
        {
            Assert.True(DistanceToLine(wall, p) >= Clearance - 0.05, $"{p} is {DistanceToLine(wall, p):F2} mm from the yarn");
            Assert.True(p.Y <= 100 - Wiring.EdgeClearance + 0.05 && p.Y >= Wiring.EdgeClearance - 0.05, $"{p} is near an edge of A");
        }

        // No sharp turns within a section: the wire is a smooth curve given every 2 mm (Junke, 2026-10-22).
        foreach (WireSection section in wire)
            for (int i = 1; i + 1 < section.Points.Count; i++)
            {
                Point2 p = section.Points[i - 1], q = section.Points[i], r = section.Points[i + 1];
                double ux = q.X - p.X, uy = q.Y - p.Y, vx = r.X - q.X, vy = r.Y - q.Y;
                double turn = Math.Abs(Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy)) * 180 / Math.PI;
                Assert.True(turn <= 20, $"{section.Panel.Id}: turns {turn:F1} degrees at {q}");
            }
        output.WriteLine($"Around the wall: {string.Join(" | ", wire.Select(s => string.Join(" ", s.Points.Select(p => $"({p.X:F0},{p.Y:F0})"))))}");

        // With the wall up to the top edge of A, there is no way.
        Assert.Null(Wiring.Route(new[] { a, b }, new[] { seam }, new[] { new Obstacle(a, new List<Point2> { new(60, 0), new(60, 100) }, Clearance) }, from, to));
    }

    [Fact]
    public void WireFromTheFrontToASleeveOnTheSampleCrossesASeamAndKeepsItsDistances()
    {
        // The M7 check: a microcontroller yarn on the front and an IMU yarn on a sleeve.
        Panel front = Garment.Panels.Single(p => p.Name == "Body_Front"), sleeve = Garment.Panels.First(p => p.Name == "Sleeves");
        List<Seam> seams = YarnPlacement.CrossableSeams(Garment.Panels, Garment.Seams);
        double fx = (front.Vertices2d.Min(v => v.X) + front.Vertices2d.Max(v => v.X)) / 2, fy = front.Vertices2d.Min(v => v.Y);
        double sx = (sleeve.Vertices2d.Min(v => v.X) + sleeve.Vertices2d.Max(v => v.X)) / 2, sy = (sleeve.Vertices2d.Min(v => v.Y) + sleeve.Vertices2d.Max(v => v.Y)) / 2;
        YarnCheck controller = YarnPlacement.Check(Garment.Panels, Microcontroller, YarnPath.Straight(new Point2(fx, fy + 150), new Point2(fx, fy + 160), Microcontroller.Length), seams);
        YarnCheck imu = YarnPlacement.Check(Garment.Panels, Imu, YarnPath.Straight(new Point2(sx, sy + 100), new Point2(sx, sy + 90), Imu.Length), seams);
        Assert.Same(front, controller.Panel);
        Assert.Same(sleeve, imu.Panel);

        var yarns = new List<(Terminal Start, Terminal End)> { Wiring.Terminals(controller)!.Value, Wiring.Terminals(imu)!.Value };
        List<ChainLink> chain = Wiring.Chain(yarns, 0);
        Terminal from = Wiring.Out(yarns[0], chain[0].Reversed), to = Wiring.In(yarns[1], chain[1].Reversed);
        // Since 2026-10-22 a wire keeps away only from the circuits.
        List<Obstacle> obstacles = new[] { (controller, Microcontroller), (imu, Imu) }
            .SelectMany(c => YarnPlacement.CircuitParts(c.Item1, c.Item2)).Where(part => part.Panel != null)
            .Select(part => new Obstacle(part.Panel!, part.Points, YarnPlacement.CircuitWidth)).ToList();

        var watch = Stopwatch.StartNew();
        List<WireSection> wire = Wiring.Route(Garment.Panels, seams, obstacles, from, to)!;
        output.WriteLine($"Routed in {watch.ElapsedMilliseconds} ms over {string.Join(", ", wire.Select(s => s.Panel.Name))}, " +
            $"{wire.Sum(s => YarnPath.Length(s.Points)):F0} mm, {wire.Sum(s => s.Points.Count)} points.");
        Assert.Same(front, wire[0].Panel);
        Assert.Same(sleeve, wire[^1].Panel);
        Assert.True(wire.Count >= 2);

        // The wire leaves the microcontroller yarn and meets the IMU yarn along them, within 60 degrees.
        static double Along(Point2 from, Point2 to, Point2 outward) =>
            ((to.X - from.X) * outward.X + (to.Y - from.Y) * outward.Y) / Math.Sqrt(Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2));
        Assert.True(Along(wire[0].Points[0], wire[0].Points[1], from.Outward) >= 0.5 - 1e-9);
        Assert.True(Along(wire[^1].Points[^1], wire[^1].Points[^2], to.Outward) >= 0.5 - 1e-9);
        // It leaves and meets each yarn along the yarn, and bends after that: no corner at the yarn's end (Junke,
        // 2026-11-10).
        output.WriteLine($"along the yarn at its ends: {Along(wire[0].Points[0], wire[0].Points[1], from.Outward):F3}, {Along(wire[^1].Points[^1], wire[^1].Points[^2], to.Outward):F3}");
        Assert.True(Along(wire[0].Points[0], wire[0].Points[1], from.Outward) >= 0.95);
        Assert.True(Along(wire[^1].Points[^1], wire[^1].Points[^2], to.Outward) >= 0.95);
        // No step of the curve turns by more than 20 degrees, also not next to the yarns.
        foreach (WireSection section in wire)
            for (int i = 1; i + 1 < section.Points.Count; i++)
            {
                Point2 p = section.Points[i - 1], q = section.Points[i], r = section.Points[i + 1];
                double ux = q.X - p.X, uy = q.Y - p.Y, vx = r.X - q.X, vy = r.Y - q.Y;
                Assert.True(Math.Abs(Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy)) * 180 / Math.PI <= 20, $"{section.Panel.Name}: a sharp turn at {q}");
            }

        // Each section ends on a seam it may cross, and the next one starts where that seam sews it, also in 3D.
        static double Gap(Point3 p, Point3 q) => Math.Sqrt(Math.Pow(p.X - q.X, 2) + Math.Pow(p.Y - q.Y, 2) + Math.Pow(p.Z - q.Z, 2));
        Point3 To3d(Panel panel, Point2 p) => PanelMapping.To3d(panel, PanelMapping.Closest2d(panel, p));
        for (int i = 0; i + 1 < wire.Count; i++)
        {
            Assert.Contains(seams, s => new[] { s.A.PanelId, s.B.PanelId }.OrderBy(id => id).SequenceEqual(new[] { wire[i].Panel.Id, wire[i + 1].Panel.Id }.OrderBy(id => id)));
            double gap = Gap(To3d(wire[i].Panel, wire[i].Points[^1]), To3d(wire[i + 1].Panel, wire[i + 1].Points[0]));
            Assert.True(gap < 0.5, $"{gap:F3} mm apart in 3D between {wire[i].Panel.Name} and {wire[i + 1].Panel.Name}");
        }

        // Away from the terminals, every point is on its panel, CircuitWidth from the circuits, and 5 mm from the edges that
        // are not sewn.
        foreach (WireSection section in wire)
        {
            List<Point2[]> sewn = seams.SelectMany(s => new[] { s.A, s.B }).Where(side => side.PanelId == section.Panel.Id).Select(side => side.Curve).ToList();
            List<(Point2 A, Point2 B)> edges = Outline(section.Panel)
                .Where(e => !sewn.Any(c => DistanceToLine(c, new Point2((e.A.X + e.B.X) / 2, (e.A.Y + e.B.Y) / 2)) <= YarnPlacement.SeamTolerance)).ToList();
            List<Obstacle> here = obstacles.Where(o => o.Panel == section.Panel).ToList();
            foreach (Point2 p in Samples(section))
            {
                bool nearTerminal = new[] { from, to }.Any(t => t.Panel == section.Panel && Math.Sqrt(Math.Pow(p.X - t.Point.X, 2) + Math.Pow(p.Y - t.Point.Y, 2)) < 10);
                Assert.True(PanelMapping.Locate2d(section.Panel, p) != null || sewn.Any(c => DistanceToLine(c, p) <= YarnPlacement.SeamTolerance), $"{p} is off {section.Panel.Name}");
                if (nearTerminal)
                    continue;
                foreach (Obstacle o in here)
                    Assert.True(DistanceToLine(o.Line, p) >= YarnPlacement.CircuitWidth - 0.05, $"{p} on {section.Panel.Name} is {DistanceToLine(o.Line, p):F2} mm from a circuit");
                double edge = edges.Min(e => DistanceToSegment(p, e.A, e.B));
                Assert.True(edge >= Wiring.EdgeClearance - 0.05, $"{p} on {section.Panel.Name} is {edge:F2} mm from an edge");
            }
        }
    }

    [Fact]
    public void AWireLeavesAYarnAlongItAndBendsAway()
    {
        // A yarn ends at (0, 0) pointing along x, and the next control point of the wire is 100 mm away, 60 degrees up.
        var up = new Point2(100 * Math.Cos(Math.PI / 3), 100 * Math.Sin(Math.PI / 3));
        var controls = new List<Point2> { new(0, 0), up, new(200, up.Y) };
        List<Point2> plain = Wiring.Curve(controls), bent = Wiring.Curve(controls, new Point2(1, 0));
        static double Degrees(Point2 a, Point2 b) => Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI;
        // Without the yarn's direction the curve starts towards the control point: a corner of 60 degrees at the yarn.
        Assert.InRange(Degrees(plain[0], plain[1]), 55, 65);
        // With it, the curve starts along the yarn. The bend turns round the corner (5, 0), 5 mm ahead of the yarn's end,
        // and ends 5 mm past it on the line from the corner to the control point.
        Assert.InRange(Degrees(bent[0], bent[1]), 0, 8);
        Assert.Equal(new Point2(0, 0), bent[0]);
        double far = Math.Sqrt(Math.Pow(up.X - 5, 2) + Math.Pow(up.Y, 2));
        Assert.Contains(bent, p => Math.Abs(p.X - (5 + 5 * (up.X - 5) / far)) < 1e-9 && Math.Abs(p.Y - 5 * up.Y / far) < 1e-9);
        // It still passes through the control points, and no step turns by more than 15 degrees.
        Assert.Contains(bent, p => Math.Abs(p.X - up.X) < 1e-9 && Math.Abs(p.Y - up.Y) < 1e-9);
        Assert.Equal(controls[^1], bent[^1]);
        for (int i = 1; i + 1 < bent.Count; i++)
            Assert.True(Math.Abs(Degrees(bent[i], bent[i + 1]) - Degrees(bent[i - 1], bent[i])) <= 15, $"turns at {bent[i]}");

        // The same at the other end: a section that ends at a yarn's end, which points along -x.
        List<Point2> arriving = Wiring.Curve(controls, null, new Point2(-1, 0));
        Assert.InRange(Math.Abs(Degrees(arriving[^2], arriving[^1])), 0, 8);

        // Two yarn ends that face each other, offset sideways, with no control point between them: one bend at each.
        List<Point2> both = Wiring.Curve(new List<Point2> { new(0, 0), new(60, 20) }, new Point2(1, 0), new Point2(-1, 0));
        Assert.InRange(Degrees(both[0], both[1]), 0, 8);
        Assert.InRange(Degrees(both[^2], both[^1]), 0, 8);
        for (int i = 1; i + 1 < both.Count; i++)
            Assert.True(Math.Abs(Degrees(both[i], both[i + 1]) - Degrees(both[i - 1], both[i])) <= 15, $"turns at {both[i]}");
    }

    [Fact]
    public void WiresOfAChainOnTheSampleJoinTheRightEnds()
    {
        // A microcontroller yarn on the front, an IMU yarn on a sleeve, and an LED yarn on the back, each in the middle.
        List<Seam> seams = YarnPlacement.CrossableSeams(Garment.Panels, Garment.Seams);
        YarnType led = YarnLibrary.Load().Single(t => t.Id == "led");
        YarnCheck Middle(string name, YarnType type)
        {
            Panel panel = Garment.Panels.First(p => p.Name == name);
            double x = (panel.Vertices2d.Min(v => v.X) + panel.Vertices2d.Max(v => v.X)) / 2, y = (panel.Vertices2d.Min(v => v.Y) + panel.Vertices2d.Max(v => v.Y)) / 2;
            YarnCheck check = YarnPlacement.Check(Garment.Panels, type, YarnPath.Straight(new Point2(x, y + 100), new Point2(x, y + 90), type.Length), seams);
            Assert.Same(panel, check.Panel);
            return check;
        }
        YarnType[] types = { Microcontroller, Imu, led };
        YarnCheck[] checks = { Middle("Body_Front", Microcontroller), Middle("Sleeves", Imu), Middle("Body_Back", led) };
        var yarns = checks.Select(c => Wiring.Terminals(c)!.Value).ToList();
        List<ChainLink> chain = Wiring.Chain(yarns, 0);
        List<Obstacle> obstacles = checks.SelectMany((c, i) => YarnPlacement.CircuitParts(c, types[i])).Where(part => part.Panel != null)
            .Select(part => new Obstacle(part.Panel!, part.Points, YarnPlacement.CircuitWidth)).ToList();

        var watch = Stopwatch.StartNew();
        List<List<WireSection>?> wires = Wiring.RouteChain(Garment.Panels, seams, obstacles, yarns, chain);
        output.WriteLine($"Routed {wires.Count} wires in {watch.ElapsedMilliseconds} ms: " +
            string.Join("; ", wires.Select(w => $"{string.Join(", ", w!.Select(s => s.Panel.Name))}, {w!.Sum(s => YarnPath.Length(s.Points)):F0} mm")));
        Assert.Equal(2, wires.Count);
        Assert.All(wires, w => Assert.NotNull(w));
        // Wire i joins an end of yarn chain[i] to an end of yarn chain[i + 1], and the next wire leaves that yarn from its
        // other end.
        bool IsEnd(int link, Point2 p) => p == yarns[chain[link].Yarn].Start.Point || p == yarns[chain[link].Yarn].End.Point;
        for (int i = 0; i < wires.Count; i++)
        {
            Assert.True(IsEnd(i, wires[i]![0].Points[0]));
            Assert.True(IsEnd(i + 1, wires[i]![^1].Points[^1]));
        }
        Assert.NotEqual(wires[0]![^1].Points[^1], wires[1]![0].Points[0]);
        // Wires may cross each other since 2026-10-22, so the second wire need not keep away from the first.

        // M7 step 4: each section has control points on its curve, from its first point to its last, at most
        // YarnPath.ControlSpacing apart along it, and the curve through them is the routed curve within 1 mm.
        foreach (WireSection section in wires.SelectMany(w => w!))
        {
            List<Point2> controls = section.Controls!;
            Assert.Equal(section.Points[0], controls[0]);
            Assert.Equal(section.Points[^1], controls[^1]);
            double total = YarnPath.Length(section.Points);
            List<double> at = controls.Select(c => SeamMapping.Project(section.Points, c).Fraction * total).ToList();
            Assert.All(controls, c => Assert.True(SeamMapping.Project(section.Points, c).Distance < 0.01));
            Assert.All(Enumerable.Range(0, at.Count - 1), k => Assert.InRange(at[k + 1] - at[k], 0, YarnPath.ControlSpacing + 1));
            // As the canvas makes it after an edit: with the direction of the yarn that ends at an end of the section.
            Point2? EndAt(Point2 p) => yarns.SelectMany(y => new[] { y.Start, y.End }).Where(t => t.Panel == section.Panel && t.Point == p).Select(t => (Point2?)t.Outward).FirstOrDefault();
            Assert.All(Wiring.Curve(controls, EndAt(controls[0]), EndAt(controls[^1])), p => Assert.True(SeamMapping.Project(section.Points, p).Distance < 1, $"{p} is off the routed curve"));
            Assert.Null(Wiring.Leaves(section));
        }

        // A wire edited by hand stays as it is when the chain is routed again, and the next wire leaves the yarn it
        // reaches from that yarn's other end. Its middle point pushed 2 m away, it leaves its panel.
        WireSection first = wires[0]![0];
        List<Point2> moved = first.Controls!.ToList();
        int middle = moved.Count / 2;
        Assert.True(middle > 0 && middle < moved.Count - 1, $"{moved.Count} control points");
        moved[middle] = new Point2(moved[middle].X + 2000, moved[middle].Y);
        List<WireSection> edited = wires[0]!.ToList();
        edited[0] = first with { Points = Wiring.Curve(moved), Controls = moved };
        Assert.NotNull(Wiring.Leaves(edited[0]));
        List<List<WireSection>?> again = Wiring.RouteChain(Garment.Panels, seams, obstacles, yarns, chain, new List<WireSection>?[] { edited, null });
        Assert.Same(edited, again[0]);
        Assert.True(IsEnd(1, again[1]![0].Points[0]));
        Assert.NotEqual(edited[^1].Points[^1], again[1]![0].Points[0]);
    }

    [Fact]
    public void YarnsInARowAreJoinedEndToEnd()
    {
        // Three yarns along x, the middle one placed backwards: the chain runs through it reversed.
        Terminal At(double x) => new(Dummy, default, new Point3(x, 0, 0), new Point2(1, 0));
        var yarns = new List<(Terminal Start, Terminal End)> { (At(0), At(100)), (At(250), At(150)), (At(300), At(400)) };
        Assert.Equal(new[] { new ChainLink(0, false), new ChainLink(1, true), new ChainLink(2, false) }, Wiring.Chain(yarns, 0));
        Assert.Equal(100, Length(yarns, Wiring.Chain(yarns, 0)), 9);
    }
}

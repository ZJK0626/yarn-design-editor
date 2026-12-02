using Xunit;
using Xunit.Abstractions;

namespace YarnDesignEditor.Core.Tests;

// Each yarn's own length and yarn groups (Junke, 2026-10-15).
public class LengthAndGroupTests
{
    // These tests are about the shape of yarns on the sample. The rule of the circuit's stretch (2026-10-28) has its own tests in StretchTests.
    static readonly IReadOnlyList<YarnType> Types = YarnLibrary.Load().Select(t => t with { CircuitMaxStretch = 100 }).ToList();
    static readonly YarnType Led = Types.Single(t => t.Id == "led"), Microcontroller = Types.Single(t => t.Id == "microcontroller");

    static readonly CloGarment Garment = CloImport.Read(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/OBJ.obj")),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/pattern.json")));

    readonly ITestOutputHelper output;

    public LengthAndGroupTests(ITestOutputHelper output) => this.output = output;

    [Fact]
    public void AnArrayHasItsYarnsInRowsAndColumnsAroundItsMiddle()
    {
        // Two yarns in a row, three rows, 20 mm apart, the rows running along +y: the next row lies toward -x.
        List<List<Point2>> yarns = YarnArray.Layout(new Point2(100, 50), new Point2(0, 1), 2, 3, 20, 30);
        Assert.Equal(6, yarns.Count);
        // Every yarn is straight, 30 mm long, along +y, with its middle on its place.
        List<Point2> middles = yarns.Select(y => new Point2((y[0].X + y[^1].X) / 2, (y[0].Y + y[^1].Y) / 2)).ToList();
        Assert.All(yarns, y =>
        {
            Assert.Equal(30, YarnPath.Length(y), 6);
            Assert.Equal(y[0].X, y[^1].X, 6);
            Assert.Equal(30, y[^1].Y - y[0].Y, 6);
        });
        // Row by row, each row from its start: x from 120 down to 80 in steps of 20, y 40 and then 60.
        var expected = new[] { (120.0, 40.0), (120, 60), (100, 40), (100, 60), (80, 40), (80, 60) };
        for (int i = 0; i < 6; i++)
        {
            Assert.Equal(expected[i].Item1, middles[i].X, 6);
            Assert.Equal(expected[i].Item2, middles[i].Y, 6);
        }
        // One yarn in one row is the yarn at the middle.
        List<Point2> one = Assert.Single(YarnArray.Layout(new Point2(5, 5), new Point2(1, 0), 1, 1, 40, 30));
        Assert.Equal(new Point2(-10, 5), one[0]);
        Assert.Equal(new Point2(20, 5), one[^1]);
    }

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
    public void AYarnOfItsOwnLengthKeepsItsCircuitInTheMiddle()
    {
        YarnType longer = Led.WithLength(300);
        Assert.Equal(300, longer.Length);
        Assert.Equal(150, longer.CircuitCenter);
        Assert.Equal(Led.CircuitLength, longer.CircuitLength);
        Assert.False(longer.IsPlaceholder("length"));
        Assert.Equal(200, Led.Length);
        // At least as long as the circuit.
        // At least 30 mm long (hardware team, 2026-10-22).
        Assert.Equal(30, Led.ShortestLength);
        Assert.Equal(30, Led.WithLength(30).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => Led.WithLength(29));
    }

    [Fact]
    public void ACircuitMovesAlongItsYarnAndStaysOnIt()
    {
        YarnType yarn = Led.WithLength(100);
        Assert.Equal(50, yarn.CircuitCenter);
        YarnType moved = yarn.WithCircuitAt(20);
        Assert.Equal(20, moved.CircuitCenter);
        Assert.False(moved.IsPlaceholder("circuitCenter"));
        // The whole 10 mm circuit stays on the yarn.
        Assert.Equal(5, yarn.WithCircuitAt(5).CircuitCenter);
        Assert.Throws<ArgumentOutOfRangeException>(() => yarn.WithCircuitAt(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => yarn.WithCircuitAt(96));
        Assert.Equal(5, yarn.CircuitWithin(-10));
        Assert.Equal(95, yarn.CircuitWithin(200));
        Assert.Equal(42, yarn.CircuitWithin(42));
    }

    [Fact]
    public void TheYarnRunsStraightAlongItsCircuitWhereverItIs()
    {
        // The circuit (FPC) is rigid (hardware team, 2026-10-22). A yarn straight for 60 mm, then round a curve of
        // radius 30 mm, then straight again. Junke, 2026-10-22: dragging should not bend the circuit.
        Panel panel = Rectangle("p", 0, 0, 300, 300);
        var controls = new List<Point2> { new(20, 100), new(50, 100), new(80, 100) };
        for (int k = 1; k <= 6; k++)
            controls.Add(new Point2(80 + 30 * Math.Sin(k * Math.PI / 12), 130 - 30 * Math.Cos(k * Math.PI / 12)));
        controls.Add(new Point2(110, 160));
        controls.Add(new Point2(110, 200));
        double length = Math.Floor(YarnPath.Length(YarnPath.Sample(controls, YarnPath.SampleStep)));
        YarnType yarn = Led.WithLength(length);
        // The bend is about 60 to 107 mm along the yarn: the curve through the control points bows about 0.4 mm over a
        // circuit there. The yarn runs straight along the circuit anyway, and the yarn next to it still bends gently enough.
        foreach (double center in new[] { 30.0, 80, 95 })
        {
            YarnType placed = yarn.WithCircuitAt(center);
            YarnCheck check = YarnPlacement.Check(new[] { panel }, placed, controls);
            Assert.Null(check.Problem);
            List<Point2> circuit = YarnPlacement.CircuitParts(check, placed).Single().Points;
            Point2 a = circuit[0], b = circuit[^1];
            double chord = Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2));
            Assert.All(circuit, p => Assert.True(Math.Abs((p.X - a.X) * (b.Y - a.Y) - (p.Y - a.Y) * (b.X - a.X)) / chord < 1e-6, $"circuit at {center} mm bows"));
            Assert.Equal(10, YarnPath.Length(circuit), 1);
        }
        // A tighter bend, radius 15 mm, about the bend of Junke's screenshot: the circuit is straight there too, and the
        // wires at its ends turn by about 20 degrees each, which the bend check allows.
        var tight = new List<Point2> { new(20, 100), new(60, 100) };
        for (int k = 1; k <= 6; k++)
            tight.Add(new Point2(60 + 15 * Math.Sin(k * Math.PI / 12), 115 - 15 * Math.Cos(k * Math.PI / 12)));
        tight.Add(new Point2(75, 160));
        YarnType tightYarn = Led.WithLength(Math.Floor(YarnPath.Length(YarnPath.Sample(tight, YarnPath.SampleStep))));
        YarnType onTightBend = tightYarn.WithCircuitAt(52);
        YarnCheck tightCheck = YarnPlacement.Check(new[] { panel }, onTightBend, tight);
        Assert.Null(tightCheck.Problem);
        List<Point2> tightCircuit = YarnPlacement.CircuitParts(tightCheck, onTightBend).Single().Points;
        Assert.Equal(10, Math.Sqrt(Math.Pow(tightCircuit[^1].X - tightCircuit[0].X, 2) + Math.Pow(tightCircuit[^1].Y - tightCircuit[0].Y, 2)), 6);
        Assert.Equal(tightYarn.Length, YarnPath.Length(tightCheck.Path), 6);

        // The control points are not changed, and away from the circuit the yarn follows their curve.
        YarnCheck middle = YarnPlacement.Check(new[] { panel }, yarn.WithCircuitAt(80), controls);
        Assert.Contains(middle.Path, p => Math.Abs(p.X - 110) < 1e-6 && Math.Abs(p.Y - 160) < 1e-6);
    }

    [Fact]
    public void CircuitsMayNotOverlapButYarnsMayCross()
    {
        // Yarns may touch, cross, and overlap, but their circuits may not (hardware team, 2026-10-22). Circuits are 2 mm
        // wide (placeholder): their middle lines must keep 2 mm apart.
        Panel panel = Rectangle("p", 0, 0, 300, 300);
        YarnType yarn = Led.WithLength(100);
        YarnCheck Along(double y) => YarnPlacement.Check(new[] { panel }, yarn, YarnPath.Straight(new Point2(50, y), new Point2(51, y), 100));
        (YarnType, YarnCheck) Other(YarnType type, YarnCheck check) => (type, check);
        YarnCheck a = Along(100);
        Assert.Equal(YarnPlacement.CircuitOverlapProblem, YarnPlacement.CheckCircuit(a, yarn, new[] { Other(yarn, Along(101.5)) }).Problem);
        Assert.Null(YarnPlacement.CheckCircuit(a, yarn, new[] { Other(yarn, Along(102.5)) }).Problem);
        // Side by side 1.5 mm apart with the circuits 12 mm apart along the yarns, as a yarn group puts them: no overlap.
        Assert.Null(YarnPlacement.CheckCircuit(a, yarn, new[] { Other(yarn.WithCircuitAt(62), Along(101.5)) }).Problem);
        // A yarn across this one: crossing its wires is fine, crossing its circuit is not.
        YarnCheck across(double x) => YarnPlacement.Check(new[] { panel }, yarn, YarnPath.Straight(new Point2(x, 60), new Point2(x, 61), 100));
        Assert.Null(YarnPlacement.CheckCircuit(a, yarn, new[] { Other(yarn.WithCircuitAt(20), across(70)) }).Problem);
        Assert.Equal(YarnPlacement.CircuitOverlapProblem, YarnPlacement.CheckCircuit(a, yarn, new[] { Other(yarn.WithCircuitAt(40), across(100)) }).Problem);
    }

    [Fact]
    public void CircuitsOfADenseGroupTakeTurns()
    {
        // Nearer than the circuit width, neighbouring circuits sit one circuit length and 2 mm apart (Junke, 2026-10-22).
        YarnType yarn = Led.WithLength(100);
        Assert.Equal(new[] { 44.0, 56, 44, 56 }, Enumerable.Range(0, 4).Select(i => YarnGroup.CircuitCenter(yarn, 1.5, i)));
        Assert.Equal(new[] { 50.0, 50, 50 }, Enumerable.Range(0, 3).Select(i => YarnGroup.CircuitCenter(yarn, 3, i)));
        // A group 1.5 mm apart then has no overlapping circuits.
        Panel panel = Rectangle("p", 0, 0, 300, 300);
        List<(YarnType Type, YarnCheck Check)> group = YarnGroup.Layout(new Point2(50, 100), new Point2(150, 110), 1.5)
            .Select((c, i) =>
            {
                YarnType member = yarn.WithCircuitAt(YarnGroup.CircuitCenter(yarn, 1.5, i));
                return (member, YarnPlacement.Check(new[] { panel }, member, c));
            }).ToList();
        Assert.Equal(7, group.Count);
        for (int i = 0; i < group.Count; i++)
            Assert.Null(YarnPlacement.CheckCircuit(group[i].Check, group[i].Type, group.Where((_, j) => j != i)).Problem);
    }

    [Fact]
    public void ControlPointsFitANewLength()
    {
        List<Point2> controls = YarnPath.Straight(new Point2(0, 0), new Point2(1, 0), 200);
        List<Point2> shorter = YarnPath.FitToLength(controls, 120);
        Assert.Equal(120, YarnPath.Length(YarnPath.Sample(shorter, YarnPath.SampleStep)), 6);
        Assert.All(shorter, p => Assert.True(p.X <= 120 + 1e-9));
        List<Point2> longer = YarnPath.FitToLength(controls, 260);
        Assert.True(YarnPath.Length(YarnPath.Sample(longer, YarnPath.SampleStep)) >= 260 - 1e-6);
    }

    [Fact]
    public void LengthToIsMeasuredAlongTheYarnToItsPointNearestTheMouse()
    {
        Panel panel = Rectangle("p", 0, 0, 500, 100);
        YarnCheck check = YarnPlacement.Check(new[] { panel }, Led.WithLength(400), YarnPath.Straight(new Point2(20, 50), new Point2(21, 50), 400));
        Assert.Equal(120, YarnPlacement.LengthTo(check, new Point2(140, 60)), 6);
        Assert.Equal(400, YarnPlacement.LengthTo(check, new Point2(480, 50)), 6);
    }

    [Fact]
    public void OffThePanelsLengthToIsMeasuredInTheStartPanelsPlane()
    {
        // Junke's check of 2026-10-15: with the mouse off the panels past a seam, the yarn stopped at the seam. The right
        // edge of A is sewn to the bottom edge of B, which lies elsewhere in the canvas, turned by 90 degrees.
        Panel a = Rectangle("a", 0, 0, 100, 100), b = Rectangle("b", 300, 0, 100, 300);
        var seam = new Seam("s", new SeamSide("a", new[] { new Point2(100, 0), new Point2(100, 100) }),
            new SeamSide("b", new[] { new Point2(300, 0), new Point2(400, 0) }));
        YarnCheck check = YarnPlacement.Check(new[] { a, b }, Led.WithLength(200), YarnPath.Straight(new Point2(50, 50), new Point2(60, 50), 200), new[] { seam });
        Assert.Equal(new[] { a, b }, check.Sections.Select(s => s.Panel));
        // Off the panels, along the yarn as it runs on in A's plane, drawn dashed past the seam.
        Assert.Equal(100, YarnPlacement.LengthTo(check, new Point2(150, 60)), 6);
        // On B, along its part on B: 50 mm on A, then 30 mm up B.
        Assert.Equal(80, YarnPlacement.LengthTo(check, new Point2(345, 30)), 6);
    }

    [Fact]
    public void AYarnPlacedTowardAPointOnTheBackEndsThere()
    {
        // Junke's check of 2026-10-15: from the front near its right side seam, with the end point on the back. Near the
        // middle of the back the yarn turned along the side seam it had crossed, or went round the other side of the
        // body. Here the canvas's steps: aim across the seams, a longer yarn to find the length, then the yarn.
        List<Seam> seams = YarnPlacement.CrossableSeams(Garment.Panels, Garment.Seams);
        Panel front = Garment.Panels.Single(p => p.Name == "Body_Front"), back = Garment.Panels.Single(p => p.Name == "Body_Back");
        double Fraction(Panel panel, Func<Point2, double> axis, double f) => panel.Vertices2d.Min(axis) + f * (panel.Vertices2d.Max(axis) - panel.Vertices2d.Min(axis));
        foreach (double up in new[] { 0.39, 0.4 })
        {
            Point2 start = new(Fraction(front, v => v.X, 0.7), Fraction(front, v => v.Y, up));
            double last = 0;
            foreach (double across in Enumerable.Range(2, 13).Select(k => k * 0.05))
            {
                Point2 end = new(Fraction(back, v => v.X, across), Fraction(back, v => v.Y, up - 0.08));
                Point2 aim = YarnPath.TowardAcross(Garment.Panels, seams, front, start, back, end)!.Value.Aim;
                double straight = Math.Sqrt(Math.Pow(aim.X - start.X, 2) + Math.Pow(aim.Y - start.Y, 2));
                YarnType type = Led.WithLength(YarnPlacement.LengthToward(Garment.Panels, seams, Led, t => YarnPath.StraightInside(Garment.Panels, seams, start, aim, t), straight, end));
                YarnCheck check = YarnPlacement.Check(Garment.Panels, type, YarnPath.StraightInside(Garment.Panels, seams, start, aim, type), seams);

                Assert.Null(check.Problem);
                Assert.Equal(new[] { front, back }, check.Sections.Select(s => s.Panel));
                double miss = check.Sections[1].Points.Min(p => Math.Sqrt(Math.Pow(p.X - end.X, 2) + Math.Pow(p.Y - end.Y, 2)));
                Assert.True(miss < 1.5, $"start {up}, end {across}: passes {miss:F1} mm from the end point");
                // Across the near side seam: the farther the end point, the longer the yarn.
                Assert.True(type.Length > last, $"start {up}, end {across}: {type.Length} mm after {last} mm");
                last = type.Length;
            }
        }
    }

    [Fact]
    public void AYarnPlacedAlongTheHemEndsAtTheEndPoint()
    {
        // Junke's check of 2026-10-15: a battery yarn from 32 mm inside the front's left side and 52 mm above its hem,
        // with the end point on the front, level with the start. From about 300 mm on, the farther the end point, the
        // shorter the yarn: 216 mm for an end point 370 mm away. With the end point 20 mm higher, it worked.
        YarnType battery = Types.Single(t => t.Id == "battery");
        List<Seam> seams = YarnPlacement.CrossableSeams(Garment.Panels, Garment.Seams);
        Panel front = Garment.Panels.Single(p => p.Name == "Body_Front");
        Point2 start = new(front.Vertices2d.Min(v => v.X) + 32, front.Vertices2d.Min(v => v.Y) + 52);
        foreach (double dy in new[] { 0.0, 20 })
            foreach (double dx in Enumerable.Range(2, 17).Select(k => k * 25.0))
            {
                // On the start panel the canvas passes no seams, so the yarn stays on the front and turns along its edges.
                Point2 end = new(start.X + dx, start.Y + dy);
                double straight = Math.Sqrt(dx * dx + dy * dy);
                double length = YarnPlacement.LengthToward(Garment.Panels, seams, battery, t => YarnPath.StraightInside(Garment.Panels, Array.Empty<Seam>(), start, end, t), straight, end);
                // The front's side is 480 mm from the start. Within 20 mm of it the yarn turns along it, rounded, so it
                // can end a few millimetres short of the end point.
                double tolerance = dx > 440 ? 5 : 1.5;
                Assert.True(Math.Abs(length - Math.Max(battery.ShortestLength, straight)) <= tolerance, $"end point {dx}, {dy} mm from the start: {length} mm");
            }
    }

    [Fact]
    public void AYarnOfFreeLengthOnItsStartPanelEndsAtTheEndPointAndBendsOnlyAtTheEdge()
    {
        // Junke's check of 2026-10-15: start below the front's shoulder tip, end point below the underarm, both on the
        // front. The straight line between them passes outside the front, across the armhole. The yarn turned along the
        // armhole and ended away from the end point. It should run like a string pulled tight round the armhole.
        YarnType battery = Types.Single(t => t.Id == "battery");
        List<Seam> seams = YarnPlacement.CrossableSeams(Garment.Panels, Garment.Seams);
        Panel front = Garment.Panels.Single(p => p.Name == "Body_Front");
        Panel sleeve = Garment.Panels.First(p => p.Name == "Sleeves");
        SeamSide armhole = Garment.Seams.Select(s => s.A.PanelId == front.Id && s.B.PanelId == sleeve.Id ? s.A : s.B.PanelId == front.Id && s.A.PanelId == sleeve.Id ? s.B : null)
            .First(side => side != null)!;
        double middle = (front.Vertices2d.Min(v => v.X) + front.Vertices2d.Max(v => v.X)) / 2;
        Point2 low = armhole.Curve[0].Y < armhole.Curve[^1].Y ? armhole.Curve[0] : armhole.Curve[^1];
        Point2 high = armhole.Curve[0].Y < armhole.Curve[^1].Y ? armhole.Curve[^1] : armhole.Curve[0];
        double inward = Math.Sign(middle - low.X);
        // The armhole curves about 41 mm into the front. As in the screenshot: start 20 mm in from the shoulder tip and
        // 8 mm below it, end point 30 mm in from the underarm and 30 mm below it.
        Point2 start = new(high.X + inward * 20, high.Y - 8), end = new(low.X + inward * 30, low.Y - 30);
        Assert.NotNull(PanelMapping.Locate2d(front, start));
        Assert.NotNull(PanelMapping.Locate2d(front, end));
        Assert.Contains(Enumerable.Range(0, 101).Select(k => new Point2(start.X + (end.X - start.X) * k / 100, start.Y + (end.Y - start.Y) * k / 100)),
            p => PanelMapping.Locate2d(front, p) == null);

        List<Point2> controls = YarnPath.Inside(front, start, end, battery);
        List<Point2> curve = YarnPath.Sample(controls, YarnPath.SampleStep);
        double length = YarnPath.Length(curve), straight = Math.Sqrt(Math.Pow(end.X - start.X, 2) + Math.Pow(end.Y - start.Y, 2));
        YarnCheck check = YarnPlacement.Check(Garment.Panels, battery.WithLength(Math.Floor(length)), controls, seams);
        output.WriteLine($"{controls.Count} control points, {length:F1} mm, straight {straight:F1} mm, problem {check.Problem ?? "none"}");
        Assert.Null(check.Problem);
        Assert.Equal(new[] { front }, check.Sections.Select(s => s.Panel));
        Assert.Equal(end, curve[^1]);
        Assert.True(length > straight + 1 && length < 1.2 * straight, $"{length:F1} mm, straight {straight:F1} mm");

        // With nothing in the way, the yarn is the straight line.
        Point2 a = new(middle - 60, low.Y - 150), b = new(middle + 90, low.Y - 40);
        List<Point2> free = YarnPath.Inside(front, a, b, battery);
        Assert.Equal(Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2)), YarnPath.Length(YarnPath.Sample(free, YarnPath.SampleStep)), 6);
    }

    [Fact]
    public void ARectangleIsFilledWithYarnsAlongItsLongerSide()
    {
        // 200 by 30 mm, 4 mm apart: 8 yarns along x, centred across the 30 mm.
        List<List<Point2>> wide = YarnGroup.Layout(new Point2(100, 80), new Point2(300, 50), 4);
        Assert.Equal(8, wide.Count);
        Assert.All(wide, y => { Assert.Equal(100, y[0].X, 9); Assert.Equal(300, y[^1].X, 9); Assert.Equal(y[0].Y, y[^1].Y, 9); });
        Assert.Equal(51, wide[0][0].Y, 9);
        Assert.Equal(79, wide[7][0].Y, 9);
        Assert.Equal(200, YarnGroup.Length(new Point2(100, 80), new Point2(300, 50)));
        // 10 by 150 mm, 5 mm apart: 3 yarns along y.
        List<List<Point2>> tall = YarnGroup.Layout(new Point2(0, 0), new Point2(10, 150), 5);
        Assert.Equal(new[] { 0.0, 5, 10 }, tall.Select(y => Math.Round(y[0].X, 9)));
        Assert.All(tall, y => { Assert.Equal(0, y[0].Y, 9); Assert.Equal(150, y[^1].Y, 9); });
    }

    [Fact]
    public void TheYarnsOfAGroupAreJoinedLikeASnake()
    {
        Panel panel = Rectangle("p", 0, 0, 400, 100);
        // Four yarns from x = 100 to 300, at y = 20, 24, 28, 32.
        List<(Terminal Start, Terminal End)> yarns = YarnGroup.Layout(new Point2(100, 20), new Point2(300, 32), 4)
            .Select(c => Wiring.Terminals(YarnPlacement.Check(new[] { panel }, Led, c))!.Value).ToList();
        (List<WireSection> jumpers, (Terminal start, Terminal end)) = Wiring.Snake(yarns)!.Value;
        void Is(double x, double y, Point2 p)
        {
            Assert.Equal(x, p.X, 6);
            Assert.Equal(y, p.Y, 6);
        }
        Assert.Equal(3, jumpers.Count);
        // Yarns 0 and 1 joined at their ends, 1 and 2 at their starts, 2 and 3 at their ends, each 3 mm past the yarns.
        Is(300, 20, jumpers[0].Points[0]);
        Is(303, 20, jumpers[0].Points[1]);
        Is(303, 24, jumpers[0].Points[2]);
        Is(300, 24, jumpers[0].Points[3]);
        Is(97, 24, jumpers[1].Points[1]);
        Is(97, 28, jumpers[1].Points[2]);
        Is(303, 32, jumpers[2].Points[2]);
        // The bus comes in at the start of yarn 0 and leaves from the start of yarn 3.
        Is(100, 20, start.Point);
        Is(100, 32, end.Point);
        // One yarn alone is not joined to anything.
        Assert.Empty(Wiring.Snake(yarns.Take(1).ToList())!.Value.Jumpers);
    }

    [Fact]
    public void AWireReachesADenseGroupOnTheSample()
    {
        // As the experiment of 2026-10-15: 8 LED yarns 4 mm apart on the chest, and a microcontroller yarn by the left
        // side. Wired yarn by yarn, no wire found a way. As a group, the wire reaches the group's terminal.
        List<Seam> seams = YarnPlacement.CrossableSeams(Garment.Panels, Garment.Seams);
        Panel front = Garment.Panels.Single(p => p.Name == "Body_Front");
        double cx = (front.Vertices2d.Min(v => v.X) + front.Vertices2d.Max(v => v.X)) / 2, minY = front.Vertices2d.Min(v => v.Y);
        double left = front.Vertices2d.Min(v => v.X);
        while (PanelMapping.Locate2d(front, new Point2(left, minY + 160)) == null)
            left += 0.5;
        YarnCheck controller = YarnPlacement.Check(Garment.Panels, Microcontroller, YarnPath.Straight(new Point2(left + 20, minY + 60), new Point2(left + 20, minY + 70), Microcontroller.Length), seams);
        List<YarnCheck> group = YarnGroup.Layout(new Point2(cx - 100, minY + 300), new Point2(cx + 100, minY + 328), 4)
            .Select(c => YarnPlacement.Check(Garment.Panels, Led, c, seams)).ToList();
        Assert.Equal(8, group.Count);
        Assert.All(group, c => Assert.Null(c.Problem));

        (List<WireSection> jumpers, (Terminal Start, Terminal End) ends) = Wiring.Snake(group.Select(c => Wiring.Terminals(c)!.Value).ToList())!.Value;
        var units = new List<(Terminal Start, Terminal End)> { Wiring.Terminals(controller)!.Value, ends };
        // Since 2026-10-22 a wire keeps away only from the circuits, so a wire reaches a group's terminal without the group's
        // exemption too.
        List<Obstacle> obstacles = YarnPlacement.CircuitParts(controller, Microcontroller).Select(part => new Obstacle(part.Panel!, part.Points, YarnPlacement.CircuitWidth))
            .Concat(group.SelectMany(c => YarnPlacement.CircuitParts(c, Led)).Select(part => new Obstacle(part.Panel!, part.Points, YarnPlacement.CircuitWidth, "g"))).ToList();
        List<List<WireSection>?> wires = Wiring.RouteChain(Garment.Panels, seams, obstacles, units, Wiring.Chain(units, 0));
        Assert.NotNull(wires[0]);
        Point2 last = wires[0]![^1].Points[^1];
        Assert.True(last == ends.Start.Point || last == ends.End.Point);
        output.WriteLine($"Wire to the group: {wires[0]!.Sum(s => YarnPath.Length(s.Points)):F0} mm, ending at ({last.X:F0}, {last.Y:F0}).");
    }

    [Fact]
    public void DesignFilesKeepLengthsAndGroupsAndStillReadVersion2()
    {
        var design = new Design(new List<DesignPanel>(), new List<DesignYarn>
        {
            new("led", "p", new List<Point2> { new(0, 0), new(300, 0) }, 300, 120, "g", 1),
        });
        string path = Path.Combine(Path.GetTempPath(), $"design-{Guid.NewGuid()}.json");
        try
        {
            DesignFile.Write(path, design);
            DesignYarn back = DesignFile.Read(path, Types).Yarns.Single();
            Assert.Equal(300, back.Length);
            Assert.Equal(120, back.CircuitCenter);
            Assert.Equal("g", back.Group);
            Assert.Equal(1, back.GroupIndex);

            // A version 2 file has no lengths: its yarns get the default length of their type.
            File.WriteAllText(path, "{ \"format\": \"Yarn Design Editor design\", \"formatVersion\": 2, \"unit\": \"mm\", \"panels\": [], " +
                "\"yarns\": [ { \"type\": \"led\", \"panel\": \"p\", \"controls\": [[0, 0], [200, 0]] } ] }");
            DesignYarn old = DesignFile.Read(path, Types).Yarns.Single();
            Assert.Equal(Led.Length, old.Length);
            Assert.Equal(Led.Length / 2, old.CircuitCenter);
            Assert.Null(old.Group);

            // A version 3 file has the circuits in the middle. A yarn shorter than 30 mm is refused.
            string version3 = File.ReadAllText(path).Replace("\"formatVersion\": 2", "\"formatVersion\": 3");
            File.WriteAllText(path, version3.Replace("[200, 0]] }", "[200, 0]], \"length\": 80, \"group\": null, \"groupIndex\": 0 }"));
            Assert.Equal(40, DesignFile.Read(path, Types).Yarns.Single().CircuitCenter);
            File.WriteAllText(path, version3.Replace("[200, 0]] }", "[200, 0]], \"length\": 20, \"group\": null, \"groupIndex\": 0 }"));
            Assert.Throws<InvalidDataException>(() => DesignFile.Read(path, Types));
            // A circuit that is not all on its yarn is refused.
            File.WriteAllText(path, version3.Replace("\"formatVersion\": 3", "\"formatVersion\": 4")
                .Replace("[200, 0]] }", "[200, 0]], \"length\": 80, \"circuitCenter\": 77, \"group\": null, \"groupIndex\": 0 }"));
            Assert.Throws<InvalidDataException>(() => DesignFile.Read(path, Types));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

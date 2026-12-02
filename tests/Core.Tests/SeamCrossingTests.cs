using Xunit;
using Xunit.Abstractions;

namespace YarnDesignEditor.Core.Tests;

// M6 check: a yarn that reaches a seam continues on the panel sewn there, as one continuous yarn in 3D.
public class SeamCrossingTests
{
    static readonly CloGarment Garment = CloImport.Read(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/OBJ.obj")),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/pattern.json")));

    // These tests are about the shape of yarns on the sample. The rule of the circuit's stretch (2026-10-28) has its own tests in StretchTests.
    static readonly YarnType Imu = YarnLibrary.Load().Single(t => t.Id == "imu") with { CircuitMaxStretch = 100 };

    readonly ITestOutputHelper output;

    public SeamCrossingTests(ITestOutputHelper output) => this.output = output;

    // A rectangle of `width` by `height` mm with its lower left corner at (x, y), as a grid of triangles.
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
    public void YarnCrossesASeamOntoAPanelLaidOutTurned()
    {
        // The right edge of A is sewn to the bottom edge of B. In the layout, B lies elsewhere and turned by 90 degrees.
        Panel a = Rectangle("a", 0, 0, 100, 100), b = Rectangle("b", 300, 0, 100, 300);
        var seam = new Seam("s", new SeamSide("a", new[] { new Point2(100, 0), new Point2(100, 100) }),
            new SeamSide("b", new[] { new Point2(300, 0), new Point2(400, 0) }));
        var controls = YarnPath.Straight(new Point2(50, 50), new Point2(60, 50), Imu.Length);

        YarnCheck check = YarnPlacement.Check(new[] { a, b }, Imu, controls, new[] { seam });
        Assert.Null(check.Problem);
        Assert.Equal(2, check.Sections.Count);
        Assert.Same(b, check.Sections[1].Panel);
        Assert.Equal(50, check.Sections[1].Start, 6);
        // The yarn meets the seam halfway along it, goes on straight into B, and ends 150 mm into B.
        Assert.Equal(350, check.Sections[1].Points[0].X, 6);
        Assert.Equal(0, check.Sections[1].Points[0].Y, 6);
        Assert.Equal(350, check.Sections[1].Points[^1].X, 6);
        Assert.Equal(150, check.Sections[1].Points[^1].Y, 6);

        // Without the seam, the same yarn leaves A at its edge.
        Assert.Equal(YarnPlacement.OutsideProblem, YarnPlacement.Check(new[] { a, b }, Imu, controls).Problem);
    }

    // The shoulder seam: the seam between front and back with its front side highest up the front.
    static (Seam Seam, SeamSide Front, Panel FrontPanel, Panel BackPanel) Shoulder()
    {
        Panel front = Garment.Panels.Single(p => p.Name == "Body_Front"), back = Garment.Panels.Single(p => p.Name == "Body_Back");
        return Garment.Seams
            .Where(s => new[] { s.A.PanelId, s.B.PanelId }.OrderBy(id => id).SequenceEqual(new[] { front.Id, back.Id }.OrderBy(id => id)))
            .Select(s => (s, s.A.PanelId == front.Id ? s.A : s.B, front, back))
            .MaxBy(t => t.Item2.Curve.Average(p => p.Y));
    }

    [Fact]
    public void YarnOverTheShoulderIsContinuousIn3d()
    {
        (Seam seam, SeamSide frontSide, Panel front, Panel back) = Shoulder();
        // Start 40 mm below the middle of the shoulder seam on the front and head straight at it.
        Point2 middle = YarnPath.Slice(frontSide.Curve, 0, YarnPath.Length(frontSide.Curve) / 2)[^1];
        Point2 start = new(middle.X, middle.Y - 40);
        List<Point2> controls = YarnPath.StraightInside(Garment.Panels, Garment.Seams, start, middle, Imu);

        YarnCheck check = YarnPlacement.Check(Garment.Panels, Imu, controls, Garment.Seams);
        Assert.Null(check.Problem);
        Assert.True(check.Sections.Count >= 2, $"{check.Sections.Count} sections");
        Assert.Same(front, check.Sections[0].Panel);
        Assert.Same(back, check.Sections[1].Panel);

        // The two sides of the crossing meet in 3D, and the yarn keeps its direction there.
        Point3 To3d(Panel panel, Point2 p) => PanelMapping.To3d(panel, PanelMapping.Closest2d(panel, p));
        static double Distance(Point3 p, Point3 q) => Math.Sqrt(Math.Pow(p.X - q.X, 2) + Math.Pow(p.Y - q.Y, 2) + Math.Pow(p.Z - q.Z, 2));
        List<Point2> before = check.Sections[0].Points, after = check.Sections[1].Points;
        Point3 end = To3d(front, before[^1]), next = To3d(back, after[0]);
        double gap = Distance(end, next);
        Point3 a = To3d(front, before[^6]), b = To3d(back, after[5]);
        double ux = end.X - a.X, uy = end.Y - a.Y, uz = end.Z - a.Z, vx = b.X - next.X, vy = b.Y - next.Y, vz = b.Z - next.Z;
        double angle = Math.Acos((ux * vx + uy * vy + uz * vz) / Math.Sqrt((ux * ux + uy * uy + uz * uz) * (vx * vx + vy * vy + vz * vz))) * 180 / Math.PI;
        output.WriteLine($"gap {gap:F3} mm, turn {angle:F1} degrees at the shoulder seam");
        Assert.True(gap < 0.2, $"gap {gap:F3} mm");
        Assert.True(angle < 15, $"turn {angle:F1} degrees");
    }

    [Theory]
    [InlineData("Body_Back")] // across the shoulder seam
    [InlineData("Sleeves")]   // across the armhole seam, a curved seam
    public void EndPointOnAnotherPanelIsReachedAcrossTheSeam(string otherName)
    {
        // Start 40 mm inside the middle of a seam of the front, and click the end point 40 mm inside the matching point
        // on the other panel. The yarn must cross the seam and pass through the end point.
        Panel front = Garment.Panels.Single(p => p.Name == "Body_Front");
        Seam seam = Garment.Seams
            .Where(s => (s.A.PanelId == front.Id) != (s.B.PanelId == front.Id) && Garment.Panels.Single(p => p.Id == (s.A.PanelId == front.Id ? s.B : s.A).PanelId).Name == otherName)
            .MaxBy(s => (s.A.PanelId == front.Id ? s.A : s.B).Curve.Average(p => p.Y))!;
        (SeamSide frontSide, SeamSide otherSide) = seam.A.PanelId == front.Id ? (seam.A, seam.B) : (seam.B, seam.A);
        Panel other = Garment.Panels.Single(p => p.Id == otherSide.PanelId);

        Point2 Inside(Panel panel, SeamSide side, double depth)
        {
            Point2 middle = YarnPath.Slice(side.Curve, 0, YarnPath.Length(side.Curve) / 2)[^1];
            Point2 a = YarnPath.Slice(side.Curve, 0, YarnPath.Length(side.Curve) / 2 - 3)[^1], b = YarnPath.Slice(side.Curve, 0, YarnPath.Length(side.Curve) / 2 + 3)[^1];
            double dx = b.X - a.X, dy = b.Y - a.Y, l = Math.Sqrt(dx * dx + dy * dy);
            Point2 left = new(middle.X - dy / l * depth, middle.Y + dx / l * depth);
            return PanelMapping.Locate2d(panel, left) != null ? left : new Point2(middle.X + dy / l * depth, middle.Y - dx / l * depth);
        }
        Point2 start = Inside(front, frontSide, 40);
        Point2 end = Inside(other, otherSide, 40);

        (Point2 Aim, double Miss)? toward = YarnPath.TowardAcross(Garment.Panels, Garment.Seams, front, start, other, end);
        Assert.NotNull(toward);
        Assert.Equal(0, toward!.Value.Miss);
        List<Point2> controls = YarnPath.StraightInside(Garment.Panels, Garment.Seams, start, toward.Value.Aim, Imu);
        YarnCheck check = YarnPlacement.Check(Garment.Panels, Imu, controls, Garment.Seams);
        Assert.Null(check.Problem);
        YarnSection onOther = check.Sections.First(s => s.Panel == other);
        double miss = onOther.Points.Min(p => Math.Sqrt(Math.Pow(p.X - end.X, 2) + Math.Pow(p.Y - end.Y, 2)));
        output.WriteLine($"{otherName}: passes {miss:F3} mm from the end point");
        Assert.True(miss < 1, $"passes {miss:F3} mm from the end point");
    }

    [Theory]
    [InlineData(85)]
    [InlineData(130)]
    public void EndPointNearTheBackNeckIsReachedOverTheShoulder(double towardMiddle)
    {
        // Junke's screenshot of 2026-10-09: start on the front near the end of the shoulder at the armhole, end point on
        // the back near the neckline, past the neck end of the shoulder seam. No straight yarn passes through it. The
        // yarn must still cross the shoulder seam toward the back neck, not head off across the armhole to the sleeve.
        (Seam seam, SeamSide frontSide, Panel front, Panel back) = Shoulder();
        SeamSide backSide = seam.A == frontSide ? seam.B : seam.A;
        // The shoulder seam's two ends: the one nearer the front's middle is the neck end. In the screenshot the start is
        // about 25 mm toward the armhole from the neck end and 60 mm down the front, and the end point about 85 mm from
        // the neck end toward the back's middle, 20 mm below the back neckline.
        double frontMiddle = (front.Vertices2d.Min(v => v.X) + front.Vertices2d.Max(v => v.X)) / 2;
        double backMiddle = (back.Vertices2d.Min(v => v.X) + back.Vertices2d.Max(v => v.X)) / 2;
        bool firstIsNeck = Math.Abs(frontSide.Curve[0].X - frontMiddle) < Math.Abs(frontSide.Curve[^1].X - frontMiddle);
        Point2 neckEnd = firstIsNeck ? frontSide.Curve[0] : frontSide.Curve[^1];
        Point2 neckEndOnBack = firstIsNeck ? backSide.Curve[0] : backSide.Curve[^1];
        Point2 start = new(neckEnd.X + Math.Sign(neckEnd.X - frontMiddle) * 25, neckEnd.Y - 60);
        double endX = neckEndOnBack.X + Math.Sign(backMiddle - neckEndOnBack.X) * towardMiddle, endY = neckEndOnBack.Y;
        while (PanelMapping.Locate2d(back, new Point2(endX, endY)) == null)
            endY -= 0.5;
        Point2 end = new(endX, endY - 20);
        output.WriteLine($"start {start} on front {PanelMapping.Locate2d(front, start) != null}; end {end} on back {PanelMapping.Locate2d(back, end) != null}");
        Assert.NotNull(PanelMapping.Locate2d(front, start));
        Assert.NotNull(PanelMapping.Locate2d(back, end));

        (Point2 Aim, double Miss)? toward = YarnPath.TowardAcross(Garment.Panels, Garment.Seams, front, start, back, end);
        Assert.NotNull(toward);
        List<Point2> controls = YarnPath.StraightInside(Garment.Panels, Garment.Seams, start, toward!.Value.Aim, Imu);
        YarnCheck check = YarnPlacement.Check(Garment.Panels, Imu, controls, Garment.Seams);
        // Over the shoulder onto the back, and it stays there: not across the armhole, not on into the ribbing.
        Assert.Equal(new[] { front, back }, check.Sections.Select(s => s.Panel));
        double miss = check.Sections[1].Points.Min(p => Math.Sqrt(Math.Pow(p.X - end.X, 2) + Math.Pow(p.Y - end.Y, 2)));
        output.WriteLine($"Miss {toward.Value.Miss:F1} mm expected, the yarn passes {miss:F1} mm from the end point; sections {string.Join(" > ", check.Sections.Select(s => s.Panel?.Name))}; problem {check.Problem ?? "none"}");
        Assert.True(miss <= toward.Value.Miss + 1, $"passes {miss:F1} mm from the end point, {toward.Value.Miss:F1} mm expected");
    }

    [Fact]
    public void RibbingSeamsAreNotCrossable()
    {
        // In both samples the only band is the neck ribbing, named "Ribbing_1" in one and "Pattern_233998" in the other.
        CloGarment other = CloImport.Read(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo2/OBJ2.obj")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo2/pattern2.json")));
        foreach ((CloGarment garment, string ribbing) in new[] { (Garment, "Ribbing_1"), (other, "Pattern_233998") })
        {
            string id = garment.Panels.Single(p => p.Name == ribbing).Id;
            List<Seam> crossable = YarnPlacement.CrossableSeams(garment.Panels, garment.Seams);
            Assert.DoesNotContain(crossable, s => s.A.PanelId == id || s.B.PanelId == id);
            Assert.Equal(garment.Seams.Count(s => s.A.PanelId != id && s.B.PanelId != id), crossable.Count);
        }
    }

    [Fact]
    public void YarnTowardTheBackNecklineRunsAlongItAndNotIntoTheRibbing()
    {
        // Junke's screenshots of 2026-10-09: a yarn on the back that reached the back neckline went on into the ribbing.
        Panel back = Garment.Panels.Single(p => p.Name == "Body_Back");
        double middle = (back.Vertices2d.Min(v => v.X) + back.Vertices2d.Max(v => v.X)) / 2, y = back.Vertices2d.Max(v => v.Y);
        while (PanelMapping.Locate2d(back, new Point2(middle, y)) == null)
            y -= 0.5;
        // 40 mm below the middle of the back neckline, heading up and a little to the side, into the neckline.
        Point2 start = new(middle, y - 40);
        List<Seam> crossable = YarnPlacement.CrossableSeams(Garment.Panels, Garment.Seams);
        List<Point2> controls = YarnPath.StraightInside(Garment.Panels, crossable, start, new Point2(middle + 30, y + 60), Imu);
        YarnCheck check = YarnPlacement.Check(Garment.Panels, Imu, controls, crossable);
        // Along the back neckline the fabric stretches 11 percent along the yarn, which warns since the limit is 10 percent
        // (2026-10-22). The yarn still stays on the back.
        Assert.StartsWith("The fabric here stretches", check.Problem);
        Assert.Equal(new[] { back }, check.Sections.Select(s => s.Panel));
        // With every seam crossable, the path goes on into the ribbing instead of along the neckline. Since 2026-10-15 a
        // yarn that ends on its start panel, in that panel's plane, crosses no seam, and this path does: so the check keeps
        // it on the back, with a warning where it leaves the back.
        List<Point2> before = YarnPath.StraightInside(Garment.Panels, Garment.Seams, start, new Point2(middle + 30, y + 60), Imu);
        Assert.NotEqual(controls, before);
        YarnCheck beforeCheck = YarnPlacement.Check(Garment.Panels, Imu, before, Garment.Seams);
        Assert.Equal(new[] { back }, beforeCheck.Sections.Select(s => s.Panel));
        Assert.Equal(YarnPlacement.OutsideProblem, beforeCheck.Problem);
    }

    [Fact]
    public void YarnFromTheUnderarmToTheShoulderOnTheFrontFollowsTheArmhole()
    {
        // Junke's check of 2026-10-15: start at the underarm and end point near the shoulder, both on the front. The
        // straight yarn meets the curve of the armhole, which is sewn to the sleeve. With the end point on the front,
        // the canvas passes no seams, so the yarn turns along the armhole and stays on the front, as before M6.
        Panel front = Garment.Panels.Single(p => p.Name == "Body_Front");
        Panel sleeve = Garment.Panels.First(p => p.Name == "Sleeves");
        SeamSide armhole = Garment.Seams.Select(s => s.A.PanelId == front.Id && s.B.PanelId == sleeve.Id ? s.A : s.B.PanelId == front.Id && s.A.PanelId == sleeve.Id ? s.B : null)
            .First(side => side != null)!;
        double middle = (front.Vertices2d.Min(v => v.X) + front.Vertices2d.Max(v => v.X)) / 2;
        Point2 low = armhole.Curve[0].Y < armhole.Curve[^1].Y ? armhole.Curve[0] : armhole.Curve[^1];
        Point2 high = armhole.Curve[0].Y < armhole.Curve[^1].Y ? armhole.Curve[^1] : armhole.Curve[0];
        double inward = Math.Sign(middle - low.X);
        // Start 20 mm below the underarm, where the side seam begins, as in the screenshot; end point below the shoulder tip.
        Point2 start = new(low.X + inward * 15, low.Y - 20), end = new(high.X + inward * 15, high.Y - 10);
        Assert.NotNull(PanelMapping.Locate2d(front, start));
        Assert.NotNull(PanelMapping.Locate2d(front, end));

        List<Point2> controls = YarnPath.StraightInside(Garment.Panels, Array.Empty<Seam>(), start, end, Imu);
        YarnCheck check = YarnPlacement.Check(Garment.Panels, Imu, controls, YarnPlacement.CrossableSeams(Garment.Panels, Garment.Seams));
        Assert.Null(check.Problem);
        Assert.Equal(new[] { front }, check.Sections.Select(s => s.Panel));
        // It goes up toward the shoulder, more than half the height of the armhole.
        Assert.True(check.Path[^1].Y - start.Y > (high.Y - low.Y) / 2, $"from {start} to {check.Path[^1]}, armhole from {low} to {high}");
        // With the seams crossable, the straight path runs on past the armhole. It ends on the front, in the front's plane,
        // so since 2026-10-15 the check keeps it on the front, with a warning where it leaves the front, and does not take
        // it onto the sleeve.
        List<Point2> crossing = YarnPath.StraightInside(Garment.Panels, YarnPlacement.CrossableSeams(Garment.Panels, Garment.Seams), start, end, Imu);
        YarnCheck crossingCheck = YarnPlacement.Check(Garment.Panels, Imu, crossing, Garment.Seams);
        Assert.Equal(new[] { front }, crossingCheck.Sections.Select(s => s.Panel));
        Assert.Equal(YarnPlacement.OutsideProblem, crossingCheck.Problem);
    }

    [Fact]
    public void YarnEndingOnItsStartPanelStaysOnIt()
    {
        // Junke's check of 2026-10-15: a yarn along the armhole of the front, a middle point dragged so the yarn bulged
        // just past the armhole. The yarn went on onto the sleeve, with its control points, and could not be edited back
        // on the front. Here: six control points 8 mm inside the armhole, the third pushed 4 mm outside it.
        Panel front = Garment.Panels.Single(p => p.Name == "Body_Front");
        List<Seam> crossable = YarnPlacement.CrossableSeams(Garment.Panels, Garment.Seams);
        SeamSide armhole = crossable
            .Select(s => s.A.PanelId == front.Id && Garment.Panels.Single(p => p.Id == s.B.PanelId).Name == "Sleeves" ? s.A
                : s.B.PanelId == front.Id && Garment.Panels.Single(p => p.Id == s.A.PanelId).Name == "Sleeves" ? s.B : null)
            .First(side => side != null)!;
        double length = YarnPath.Length(armhole.Curve);
        Point2 Off(double fraction, double inward)
        {
            Point2 at = YarnPath.Slice(armhole.Curve, 0, fraction * length)[^1];
            Point2 a = YarnPath.Slice(armhole.Curve, 0, fraction * length - 3)[^1], b = YarnPath.Slice(armhole.Curve, 0, fraction * length + 3)[^1];
            double dx = b.X - a.X, dy = b.Y - a.Y, l = Math.Sqrt(dx * dx + dy * dy);
            Point2 left = new(at.X - dy / l * 8, at.Y + dx / l * 8);
            double sign = PanelMapping.Locate2d(front, left) != null ? 1 : -1;
            return new Point2(at.X - sign * dy / l * inward, at.Y + sign * dx / l * inward);
        }
        List<Point2> controls = new[] { 0.15, 0.3, 0.45, 0.6, 0.75, 0.9 }.Select((f, i) => Off(f, i == 2 ? -4 : 8)).ToList();
        Assert.Null(PanelMapping.Locate2d(front, controls[2]));
        Assert.NotNull(PanelMapping.Locate2d(front, controls[^1]));
        YarnType type = Imu.WithLength(Math.Floor(YarnPath.Length(YarnPath.Sample(controls, YarnPath.SampleStep))));

        YarnCheck check = YarnPlacement.Check(Garment.Panels, type, controls, crossable);
        output.WriteLine($"sections {string.Join(" > ", check.Sections.Select(s => s.Panel?.Name))}; problem {check.Problem ?? "none"}");
        Assert.Equal(new[] { front }, check.Sections.Select(s => s.Panel));
        Assert.Equal(YarnPlacement.OutsideProblem, check.Problem);
        Assert.All(YarnPlacement.ControlSections(check, controls), section => Assert.Same(front, section.Panel));
    }

    [Fact]
    public void YarnLeavingAtAnEdgeThatIsNotSewnStillWarns()
    {
        // Straight down through the hem of the front, which is not sewn to anything.
        Panel front = Garment.Panels.Single(p => p.Name == "Body_Front");
        double bottom = front.Vertices2d.Min(v => v.Y), centre = (front.Vertices2d.Min(v => v.X) + front.Vertices2d.Max(v => v.X)) / 2;
        List<Point2> controls = YarnPath.Straight(new Point2(centre, bottom + 30), new Point2(centre, bottom), Imu.Length);
        YarnCheck check = YarnPlacement.Check(Garment.Panels, Imu, controls, Garment.Seams);
        Assert.Equal(YarnPlacement.OutsideProblem, check.Problem);
        Assert.Single(check.Sections);
        Assert.Equal(bottom, check.Where!.Value.Y, 0);
    }
}

using Xunit;
using Xunit.Abstractions;

namespace YarnDesignEditor.Core.Tests;

// The design assistant (Junke, 2026-11-10): what a design needs, how places are rated, and the checklist.
public class GuideTests
{
    static readonly IReadOnlyList<YarnType> Types = YarnLibrary.Load();
    static readonly GuideData Data = Guide.Load();

    readonly ITestOutputHelper output;

    public GuideTests(ITestOutputHelper output) => this.output = output;

    static YarnType Type(string id) => Types.Single(t => t.Id == id).WithLength(30);

    // A flat square of `size` mm in the plane z = `z`, as a mesh of n by n squares. Its normal is +z, or -z if flipped.
    static (Point3[] Vertices, Point2[] Flat, int[] Triangles) Square(double size, double z, bool flipped = false, int n = 10)
    {
        var v3 = new List<Point3>();
        var v2 = new List<Point2>();
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                v3.Add(new Point3(i * size / n, j * size / n, z));
                v2.Add(new Point2(i * size / n, j * size / n));
            }
        var triangles = new List<int>();
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
                triangles.AddRange(flipped ? new[] { a, d, b, a, c, d } : new[] { a, b, d, a, d, c });
            }
        return (v3.ToArray(), v2.ToArray(), triangles.ToArray());
    }

    static Panel SquarePanel(double z, bool flipped = false)
    {
        (Point3[] v3, Point2[] v2, int[] triangles) = Square(200, z, flipped);
        return new Panel("p", "p", v3, v2, triangles);
    }

    // A body that is the plane z = 0, and a garment space in which y is up and +z the front.
    static readonly BodySurface Body = new(new TriangleMesh(Square(200, 0).Vertices, Square(200, 0).Triangles));
    static readonly Point3 Up = new(0, 1, 0), Front = new(0, 0, 1);

    // The sites of a garment of one panel.
    static Site[] SitesOf(Panel panel, Point3 up, Point3 front) => Guide.Sites(new[] { panel }, Body, up, front)[panel.Id];

    [Fact]
    public void EveryYarnTypeHasARuleAndEveryAbilityAYarnType()
    {
        Assert.All(Types, t => Assert.True(Data.Rules.ContainsKey(t.Id), $"No rule for {t.Id}."));
        Assert.All(Data.Abilities, a => Assert.Contains(Types, t => t.Id == a.YarnType));
        Assert.Equal(new[] { "microcontroller", "battery" }, Data.Always.Select(p => p.YarnType));
        Assert.All(Data.Rules.Values.Where(r => r.Facing != null), r => Assert.Equal(new[] { "back", "down", "front", "side", "up" }, r.Facing!.Scores.Keys.OrderBy(k => k)));
        // The drafts of 2026-11-12 tell the types apart: no two types have the same needs.
        Assert.Equal(Types.Count, Data.Rules.Values.Select(r => (r.Gap?.Max, r.Facing == null ? "" : string.Join(" ", r.Facing.Scores.OrderBy(f => f.Key).Select(f => $"{f.Key}{f.Value}")),
            r.Limb?.On, r.Height?.From, r.Height?.To)).Distinct().Count());

        // Lights and a motion sensor take a microcontroller, a battery, an IMU yarn, and three LED yarns.
        List<Part> parts = Guide.Parts(Data, new[] { "glow", "movement" });
        Assert.Equal(new[] { ("microcontroller", 1), ("battery", 1), ("imu", 1), ("led", 3) }, parts.Select(p => (p.YarnType, p.Count)));
    }

    [Fact]
    public void TheBodyIsFoundNearAndNotFar()
    {
        (double distance, Point3 point) = Body.Closest(new Point3(50, 50, 7))!.Value;
        Assert.Equal(7, distance, 9);
        Assert.Equal(new Point3(50, 50, 0), point);
        // Beyond the first ring of cubes, and beyond the edge of the body.
        Assert.Equal(45, Body.Closest(new Point3(50, 50, -45))!.Value.Distance, 9);
        Assert.Equal(Math.Sqrt(10 * 10 + 5 * 5), Body.Closest(new Point3(210, 100, 5))!.Value.Distance, 9);
        Assert.Null(Body.Closest(new Point3(50, 50, 100)));
    }

    [Fact]
    public void APlaceIsRatedByItsGapItsFacingItsBendAndItsStretch()
    {
        // 5 mm in front of the body, flat, not stretched: whichever way its triangles wind, its outside faces the front.
        foreach (bool flipped in new[] { false, true })
        {
            Site[] near = SitesOf(SquarePanel(5, flipped), Up, Front);
            Assert.All(near, s => Assert.Equal(new Site(0, 5, 0, "front", 0, false), s with { Stretch = Math.Round(s.Stretch, 6), Gap = Math.Round(s.Gap, 6), Bend = Math.Round(s.Bend, 6), Height = 0 }));
        }
        Site front = SitesOf(SquarePanel(5), Up, Front)[0], back = SitesOf(SquarePanel(-5), Up, Front)[0];
        Assert.Equal("back", back.Facing);
        Assert.Equal("up", SitesOf(SquarePanel(5), Front, Up)[0].Facing);
        Assert.Equal("down", SitesOf(SquarePanel(-5), Front, Up)[0].Facing);

        // A pulse sensor wants the body within 5 mm: on a sleeve, good at 5 mm, poor at 30 mm, and the reason says so.
        Advice close = Guide.Rate(front with { Limb = true }, Type("ppg"), Data.Rules["ppg"]);
        Assert.True(close.Score >= Guide.Good);
        Assert.Equal("A good place for it: little stretch, flat, close to the body.", close.Reason);
        Advice loose = Guide.Rate(SitesOf(SquarePanel(30), Up, Front)[0], Type("ppg"), Data.Rules["ppg"]);
        Assert.InRange(loose.Score, 0.1, 0.3);
        Assert.Equal("The garment hangs about 30 mm off the body here. A pulse sensor must press on the skin.", loose.Reason);
        // A light does not mind the gap, but minds the facing.
        Assert.True(Guide.Rate(SitesOf(SquarePanel(30), Up, Front)[0], Type("led"), Data.Rules["led"]).Score >= 0.8);
        Advice down = Guide.Rate(front with { Facing = "down" }, Type("led"), Data.Rules["led"]);
        Assert.Equal(0.2, down.Score);
        Assert.Equal("This place faces down. A light should face where people can see it.", down.Reason);

        // Stretch at the circuit's limit, and a sharp fold, spoil any place.
        Advice stretched = Guide.Rate(front with { Stretch = 12 }, Type("led"), Data.Rules["led"]);
        Assert.Equal(0, stretched.Score);
        Assert.Equal("The fabric stretches 12% here in some pose. A circuit takes at most 10%.", stretched.Reason);
        Assert.Equal(1, Guide.Rate(front with { Stretch = 5 }, Type("led"), Data.Rules["led"]).Score);
        Assert.InRange(Guide.Rate(front with { Bend = 40 }, Type("microcontroller"), Data.Rules["microcontroller"]).Score, 0.09, 0.11);
    }

    [Fact]
    public void ABentGarmentIsNotFlat()
    {
        // A square folded by 60 degrees along its middle: the triangles at the fold are bent, the others flat.
        (Point3[] v3, Point2[] v2, int[] triangles) = Square(200, 5);
        Point3[] folded = v3.Select(p => p.X <= 100 ? p : new Point3(100 + (p.X - 100) * 0.5, p.Y, 5 + (p.X - 100) * Math.Sqrt(3) / 2)).ToArray();
        var panel = new Panel("p", "p", folded, v2, triangles);
        Site[] sites = SitesOf(panel, Up, Front);
        Assert.InRange(sites.Max(s => s.Bend), 25, 61);
        Assert.Equal(0, sites.Min(s => s.Bend), 6);
        // The same fold in another pose only counts as well.
        Assert.InRange(SitesOf(new Panel("p", "p", v3, v2, triangles) { OtherPoses = new[] { folded } }, Up, Front).Max(s => s.Bend), 25, 61);
    }

    [Fact]
    public void APlaceIsRatedByTheLimbAndTheHeightItsTypeIsBetterAt()
    {
        Site trunk = new(0, 5, 0, "back", 0.7, false), sleeve = trunk with { Limb = true };
        // A temperature and humidity sensor is better on the body of the garment. On a sleeve it still fits, but not well.
        YarnType climate = Type("temperature_humidity");
        Assert.True(Guide.Rate(trunk, climate, Data.Rules[climate.Id]).Score >= Guide.Good);
        Advice onSleeve = Guide.Rate(sleeve, climate, Data.Rules[climate.Id]);
        Assert.Equal(0.6, onSleeve.Score, 9);
        Assert.Equal("This is on a sleeve or a leg. The body's warmth and moisture are read on the chest or the back, not on an arm or a leg.", onSleeve.Reason);
        // A motion sensor is good on either, where the garment lies on the body.
        Assert.All(new[] { trunk, sleeve }, site => Assert.True(Guide.Rate(site, Type("imu"), Data.Rules["imu"]).Score >= Guide.Good));

        // A pulse sensor (Junke, 2026-11-12): anywhere on an arm, and on the body of the garment on the chest, not on
        // the back and not on the belly. Its facing and its height count on the body only.
        YarnType pulse = Type("ppg");
        Site chest = trunk with { Facing = "front" };
        Assert.Equal("A good place for it: little stretch, flat, close to the body, faces the front, at a good height.", Guide.Rate(chest, pulse, Data.Rules["ppg"]).Reason);
        Assert.Equal("This place faces the back. On the body of the garment the pulse is read on the chest.", Guide.Rate(trunk, pulse, Data.Rules["ppg"]).Reason);
        Assert.Equal("This place is low on the garment. On the body of the garment the pulse is read on the chest, not on the belly.", Guide.Rate(chest with { Height = 0.3 }, pulse, Data.Rules["ppg"]).Reason);
        Assert.All(new[] { sleeve, sleeve with { Height = 0.2 }, sleeve with { Facing = "down" } }, site => Assert.True(Guide.Rate(site, pulse, Data.Rules["ppg"]).Score >= Guide.Good));

        // The microcontroller is better high on the back of the body of the garment.
        YarnType controller = Type("microcontroller");
        PlacementRule rule = Data.Rules["microcontroller"];
        Assert.Equal("A good place for it: little stretch, flat, faces the back, on the body of the garment, at a good height.", Guide.Rate(trunk, controller, rule).Reason);
        Assert.Equal(0.6, Guide.Rate(sleeve, controller, rule).Score, 9);
        Assert.Equal(0.7, Guide.Rate(trunk with { Facing = "front" }, controller, rule).Score, 9);

        // The battery is better low, up to 0.3 of the garment's height: the score falls to 0.6 over the next 0.25.
        YarnType battery = Type("battery");
        Advice high = Guide.Rate(trunk, battery, Data.Rules["battery"]);
        Assert.Equal(0.6, high.Score, 9);
        Assert.StartsWith("This place is high on the garment. The battery is better low on the garment", high.Reason);
        Assert.Equal(1, Guide.Rate(trunk with { Height = 0.2 }, battery, Data.Rules["battery"]).Score, 9);
        Assert.Equal(0.84, Guide.Rate(trunk with { Height = 0.4 }, battery, Data.Rules["battery"]).Score, 9);
        // A light sensor is better high on the body of the garment: low is said there, and not on a sleeve.
        Assert.StartsWith("This place is low on the garment. ", Guide.Rate(trunk with { Facing = "up", Height = 0.05 }, Type("light_sensor"), Data.Rules["light_sensor"]).Reason);
        Assert.True(Guide.Rate(sleeve with { Facing = "up", Height = 0.05 }, Type("light_sensor"), Data.Rules["light_sensor"]).Score >= Guide.Good);
    }

    [Fact]
    public void ASiteKnowsItsHeightAndWhetherItsPanelIsOnALimb()
    {
        // Three squares side by side, 5 mm in front of the body, 200 mm apart: a body between two sleeves.
        static Panel At(string id, double x)
        {
            (Point3[] v3, Point2[] v2, int[] triangles) = Square(200, 5);
            return new Panel(id, id, v3.Select(p => new Point3(p.X + x, p.Y, p.Z)).ToArray(), v2, triangles);
        }
        Dictionary<string, Site[]> sites = Guide.Sites(new[] { At("left", 0), At("body", 400), At("right", 800) }, Body, Up, Front);
        Assert.All(sites["left"].Concat(sites["right"]), s => Assert.True(s.Limb));
        Assert.All(sites["body"], s => Assert.False(s.Limb));
        // The height runs from 0 at the lowest point of the garment to 1 at its highest: the squares stand along y.
        Assert.InRange(sites["body"].Min(s => s.Height), 0, 0.05);
        Assert.InRange(sites["body"].Max(s => s.Height), 0.95, 1);
    }

    [Fact]
    public void TheBestRegionsOnTheSampleDifferByYarnType()
    {
        CloGarment garment = CloImport.Read(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/OBJ.obj")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/pattern.json")));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var body = new BodySurface(garment.Avatar);
        // CLO's space: y is up, and the avatar faces +z.
        Dictionary<string, Site[]> sites = Guide.Sites(garment.Panels, body, new Point3(0, 1, 0), new Point3(0, 0, 1));
        output.WriteLine($"Sites of {sites.Values.Sum(s => s.Length)} triangles in {watch.ElapsedMilliseconds} ms.");
        foreach (Panel panel in garment.Panels)
        {
            Site[] s = sites[panel.Id];
            double[] gaps = s.Select(x => x.Gap).OrderBy(g => g).ToArray(), bends = s.Select(x => x.Bend).OrderBy(b => b).ToArray();
            output.WriteLine($"{panel.Name}: gap {gaps[gaps.Length / 20]:F1}, {gaps[gaps.Length / 2]:F1}, {gaps[gaps.Length * 19 / 20]:F1} mm; " +
                $"bend {bends[bends.Length / 2]:F0}, {bends[bends.Length * 19 / 20]:F0} deg; " +
                string.Join(", ", s.GroupBy(x => x.Facing).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {100 * g.Count() / s.Length}%")));
        }
        // The front panel mostly faces the front and the back panel the back, and the garment lies on or near the body.
        Panel front = garment.Panels.Single(p => p.Name == "Body_Front"), back = garment.Panels.Single(p => p.Name == "Body_Back");
        Assert.True(sites[front.Id].Count(s => s.Facing == "front") > sites[front.Id].Length / 2);
        Assert.True(sites[back.Id].Count(s => s.Facing == "back") > sites[back.Id].Length / 2);
        Assert.All(garment.Panels, p => Assert.InRange(sites[p.Id].Select(s => s.Gap).OrderBy(g => g).ElementAt(sites[p.Id].Length / 2), 0, 40));

        // The sleeves are on limbs. The front, the back, and the neck band are not.
        Assert.All(garment.Panels, p => Assert.Equal(p.Name == "Sleeves", sites[p.Id][0].Limb));
        foreach (Panel panel in garment.Panels)
            output.WriteLine($"{panel.Name}: height {sites[panel.Id].Min(x => x.Height):F2} to {sites[panel.Id].Max(x => x.Height):F2}, limb {sites[panel.Id][0].Limb}");

        var best = new Dictionary<string, List<GuideRegion>>();
        foreach (YarnType type in Types)
        {
            watch.Restart();
            List<GuideRegion> regions = best[type.Id] = Guide.BestRegions(garment.Panels, sites, Type(type.Id), Data.Rules[type.Id], 5);
            output.WriteLine($"{type.Id}: {regions.Count} regions in {watch.ElapsedMilliseconds} ms: " + string.Join("; ", regions.Select(r =>
                $"{r.Panel.Name} {r.Area / 100:0} cm2 score {r.Score:0.00} height {r.Triangles.Average(t => sites[r.Panel.Id][t].Height):0.00} lines {r.Outline.Count} shape {Math.Pow(r.Outline.Sum(YarnPath.Length), 2) / r.Area:0}")));
            Assert.All(regions, r =>
            {
                // A filled slit rates lower than the rest of its region, so the mean can be a little under Good.
                Assert.True(r.Score >= 0.7);
                Assert.True(r.Area >= 2500);
                // A plain shape: no long arms and slits. For a circle the square of the edge's length over the area
                // is 12.6, for a square 16, for a strip ten times as long as wide 48.
                double edge = r.Outline.Sum(YarnPath.Length);
                Assert.True(edge * edge / r.Area <= 60, $"{type.Id} on {r.Panel.Name}: its edge is {edge:0} mm for {r.Area:0} mm2");
                // Its number sits on one of its triangles, and its outline is closed lines.
                Assert.Contains(PanelMapping.Locate2d(r.Panel, r.Label)!.Value.Triangle, r.Triangles);
                Assert.All(r.Outline, line => Assert.True(line.Count >= 4 && line[0] == line[^1]));
            });
            // Better regions first: by their score in steps of 0.2, then the larger ones.
            Assert.Equal(regions.OrderByDescending(r => Math.Floor(r.Score * 5)).ThenByDescending(r => r.Area), regions);
        }

        // The drafts of the rules send the types to different parts of the T-shirt.
        double Height(GuideRegion r) => r.Triangles.Average(t => sites[r.Panel.Id][t].Height);
        // The microcontroller: high on the back.
        Assert.NotEmpty(best["microcontroller"]);
        Assert.All(best["microcontroller"], r => Assert.True(r.Panel.Name == "Body_Back" && Height(r) > 0.5));
        // The battery: low on the front or the back.
        Assert.NotEmpty(best["battery"]);
        Assert.All(best["battery"], r => Assert.True(r.Panel.Name is "Body_Front" or "Body_Back" && Height(r) < 0.4));
        // A pulse sensor: on the sleeves and on the chest, not on the back and not low on the front.
        Assert.Contains(best["ppg"], r => r.Panel.Name == "Sleeves");
        Assert.Contains(best["ppg"], r => r.Panel.Name == "Body_Front");
        Assert.All(best["ppg"], r => Assert.True(r.Panel.Name == "Sleeves" || (r.Panel.Name == "Body_Front" && Height(r) > 0.45)));
        Assert.Contains(best["ppg"], r => r.Panel.Name == "Body_Front" && Height(r) > 0.7);
        // A motion sensor: on the sleeves and on the body of the garment, where it lies on the body.
        Assert.Contains(best["imu"], r => r.Panel.Name == "Sleeves");
        Assert.Contains(best["imu"], r => r.Panel.Name is "Body_Front" or "Body_Back");
        // A temperature and humidity sensor: not on the sleeves. A light: on the front and on the back, among others.
        Assert.NotEmpty(best["temperature_humidity"]);
        Assert.All(best["temperature_humidity"], r => Assert.NotEqual("Sleeves", r.Panel.Name));
        Assert.Contains(best["led"], r => r.Panel.Name == "Body_Front");
        Assert.Contains(best["led"], r => r.Panel.Name == "Body_Back");
        // A light sensor on the body of the garment: in the upper half. A touch pad: on the front first.
        Assert.All(best["light_sensor"].Where(r => r.Panel.Name != "Sleeves"), r => Assert.True(Height(r) > 0.5));
        Assert.Equal("Body_Front", best["capacitive_touch"][0].Panel.Name);
    }

    [Fact]
    public void TheChecklistSaysWhatIsThereAndWhatIsMissing()
    {
        Dictionary<string, string> names = Types.ToDictionary(t => t.Id, t => t.Name);
        List<Part> parts = Guide.Parts(Data, new[] { "glow" });

        // Nothing placed: the three kinds of yarn are missing, and there is nothing to wire yet.
        List<CheckItem> empty = Guide.Checklist(Array.Empty<string>(), parts, names, 0, 0, 0, true);
        Assert.Equal(new CheckItem(false, "Microcontroller Yarn: 0 of 1 placed."), empty[0]);
        Assert.Equal(new CheckItem(false, "Battery Yarn: 0 of 1 placed."), empty[1]);
        Assert.Equal(new CheckItem(false, "LED Yarn: 0 of 3 placed."), empty[2]);
        Assert.Equal(new CheckItem(true, "No yarn has a warning."), empty[3]);
        Assert.Null(empty[4].Ok);
        Assert.Null(empty[5].Ok);

        // All placed and wired.
        string[] all = { "microcontroller", "battery", "led", "led", "led" };
        List<CheckItem> done = Guide.Checklist(all, parts, names, 0, 4, 4, true);
        Assert.All(done.Take(5), item => Assert.True(item.Ok));
        Assert.Equal("All 4 wires are generated.", done[4].Text);

        // Two microcontrollers, a warning, and wires that no longer match.
        List<CheckItem> wrong = Guide.Checklist(all.Append("microcontroller").ToArray(), parts, names, 2, 4, 0, false);
        Assert.Equal(new CheckItem(false, "There are 2 Microcontroller Yarns. The bus starts at one: delete the others."), wrong[0]);
        Assert.Equal(new CheckItem(false, "2 yarns have a warning. Move the mouse over a red \"!\" to see why."), wrong[3]);
        Assert.Null(wrong[4].Ok);
        Assert.Equal(new CheckItem(false, "The wires do not match the yarns. Press \"Generate wires\"."), Guide.Checklist(all, parts, names, 0, 3, 4, true)[4]);
    }
}

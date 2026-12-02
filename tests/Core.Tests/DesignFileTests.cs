using Xunit;

namespace YarnDesignEditor.Core.Tests;

// M5 step 1 check without Rhino: save a design with several yarns, one of them with a warning, load it again,
// and get every yarn back with the same type, panel, and control points.
public class DesignFileTests
{
    static readonly CloGarment Garment = CloImport.Read(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/OBJ.obj")),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo/pattern.json")));

    static readonly IReadOnlyList<YarnType> Types = YarnLibrary.Load();

    static Design SampleDesign()
    {
        Panel front = Garment.Panels.Single(p => p.Name == "Body_Front");
        Panel sleeve = Garment.Panels.First(p => p.Name == "Sleeves");
        YarnType imu = Types.Single(t => t.Id == "imu");
        YarnType led = Types.Single(t => t.Id == "led");

        // The bottom of the V-neck, as in YarnOnSampleTests.
        double centerX = (front.Vertices2d.Min(v => v.X) + front.Vertices2d.Max(v => v.X)) / 2;
        double y = front.Vertices2d.Max(v => v.Y);
        while (PanelMapping.Locate2d(front, new Point2(centerX, y)) == null)
            y -= 0.1;
        Point2 vBottom = new(centerX, y);

        Point2 neck = new(vBottom.X - 25, vBottom.Y + 35);
        Point2 sleeveMiddle = new((sleeve.Vertices2d.Min(v => v.X) + sleeve.Vertices2d.Max(v => v.X)) / 2,
            (sleeve.Vertices2d.Min(v => v.Y) + sleeve.Vertices2d.Max(v => v.Y)) / 2);
        var controls = new List<(YarnType Type, List<Point2> Controls)>
        {
            (imu, YarnPath.AlongEdge(front, neck, new Point2(neck.X - 40, neck.Y + 60), imu)),
            (led, YarnPath.Straight(sleeveMiddle, new Point2(sleeveMiddle.X, sleeveMiddle.Y - 100), led.Length)),
            // Straight up from below the V into the neck opening: it leaves the panel and gets a warning.
            (imu, YarnPath.Straight(new Point2(vBottom.X, vBottom.Y - 20), new Point2(vBottom.X, vBottom.Y + 100), imu.Length)),
        };

        var yarns = new List<DesignYarn>();
        foreach ((YarnType type, List<Point2> c) in controls)
            yarns.Add(new DesignYarn(type.Id, YarnPlacement.Check(Garment.Panels, type, c).Panel?.Id, c, type.Length, type.Length / 2));
        return new Design(Garment.Panels.Select(DesignFile.Describe).ToList(), yarns);
    }

    [Fact]
    public void SavedDesignLoadsBackTheSame()
    {
        Design design = SampleDesign();
        YarnType imu = Types.Single(t => t.Id == "imu");
        Assert.NotNull(YarnPlacement.Check(Garment.Panels, imu, design.Yarns[2].Controls).Problem);

        string path = Path.Combine(Path.GetTempPath(), $"design-{Guid.NewGuid()}.json");
        try
        {
            DesignFile.Write(path, design);
            Design loaded = DesignFile.Read(path, Types);

            Assert.Empty(DesignFile.Mismatches(loaded, Garment.Panels));
            Assert.Equal(design.Panels.Count, loaded.Panels.Count);
            for (int i = 0; i < design.Panels.Count; i++)
            {
                Assert.Equal(design.Panels[i] with { Outline = Array.Empty<Point2>() }, loaded.Panels[i] with { Outline = Array.Empty<Point2>() });
                Assert.Equal(design.Panels[i].Outline, loaded.Panels[i].Outline);
            }
            Assert.Equal(design.Yarns.Count, loaded.Yarns.Count);
            for (int i = 0; i < design.Yarns.Count; i++)
            {
                DesignYarn saved = design.Yarns[i], back = loaded.Yarns[i];
                Assert.Equal(saved.Type, back.Type);
                Assert.Equal(saved.PanelId, back.PanelId);
                Assert.NotNull(back.PanelId);
                Assert.Equal(saved.Controls.Count, back.Controls.Count);
                for (int k = 0; k < saved.Controls.Count; k++)
                {
                    Assert.True(Math.Abs(saved.Controls[k].X - back.Controls[k].X) <= 0.01);
                    Assert.True(Math.Abs(saved.Controls[k].Y - back.Controls[k].Y) <= 0.01);
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ChangedOrMissingPanelsAreNamed()
    {
        Design design = SampleDesign();
        Panel back = Garment.Panels.Single(p => p.Name == "Body_Back");
        Panel front = Garment.Panels.Single(p => p.Name == "Body_Front");
        var garment = Garment.Panels
            .Where(p => p != back)
            .Select(p => p != front ? p : p with { Vertices2d = p.Vertices2d.Select(v => new Point2(v.X + 1, v.Y)).ToArray() })
            .ToList();

        List<string> problems = DesignFile.Mismatches(design, garment);
        Assert.Equal(2, problems.Count);
        Assert.Contains($"Body_Back ({back.Id}) is not in the garment.", problems);
        Assert.Contains($"Body_Front ({front.Id}) has changed.", problems);
    }

    // M5 step 3: sample/clo2 is a T-shirt made as a new project. No pattern ID is the same, and two names changed.
    static readonly CloGarment Other = CloImport.Read(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo2/OBJ2.obj")),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo2/pattern2.json")));

    [Fact]
    public void PanelsOfADifferentGarmentArePairedByNameSizeAndPlace()
    {
        Dictionary<string, string?> pairs = DesignFile.SuggestPairs(SampleDesign(), Other.Panels);
        // In both layouts the first sleeve in the pattern list is the left one.
        Assert.Equal("OlG4Rr", pairs["DMssMQ"]); // Body_Front to Body_Front_1
        Assert.Equal("KEDGix", pairs["3M47m7"]); // Body_Back to Body_Back
        Assert.Equal("RLpQCz", pairs["yH9u81"]); // left sleeve
        Assert.Equal("JkrOsE", pairs["8AkKKz"]); // right sleeve
        Assert.Equal("3EZ0Vu", pairs["C6AeRK"]); // Ribbing_1 to Pattern_233998
    }

    [Fact]
    public void SamePanelIdIsPairedFirst()
    {
        Design design = SampleDesign();
        Dictionary<string, string?> pairs = DesignFile.SuggestPairs(design, Garment.Panels);
        Assert.All(design.Panels, p => Assert.Equal(p.Id, pairs[p.Id]));
    }

    [Fact]
    public void YarnsMovedToADifferentGarmentStartOnTheirPanelAndKeepTheirShape()
    {
        Design design = SampleDesign();
        Dictionary<string, string?> pairs = DesignFile.SuggestPairs(design, Other.Panels);
        foreach (DesignYarn yarn in design.Yarns)
        {
            DesignPanel from = design.Panels.Single(p => p.Id == yarn.PanelId);
            Panel to = Other.Panels.Single(p => p.Id == pairs[yarn.PanelId!]);
            List<Point2> moved = DesignFile.MoveWithPanel(yarn.Controls, from, to);
            Assert.NotNull(PanelMapping.Locate2d(to, moved[0]));
            for (int k = 1; k < moved.Count; k++)
            {
                Assert.Equal(yarn.Controls[k].X - yarn.Controls[0].X, moved[k].X - moved[0].X, 9);
                Assert.Equal(yarn.Controls[k].Y - yarn.Controls[0].Y, moved[k].Y - moved[0].Y, 9);
            }
        }
    }

    // M5 step 2: sample/clo-short-sleeve is the original project with the sleeves replaced by short ones from the CLO
    // library. Front, back, and ribbing keep their IDs and their 2D meshes. The sleeves have new IDs and places.
    static readonly CloGarment ShortSleeve = CloImport.Read(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo-short-sleeve/OBJ.obj")),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo-short-sleeve/pattern.json")));

    [Fact]
    public void NewVersionKeepsYarnsOnUnchangedPanelsAndMovesThoseOnReplacedPanels()
    {
        Design design = SampleDesign();
        List<string> problems = DesignFile.Mismatches(design, ShortSleeve.Panels);
        Assert.Equal(2, problems.Count);
        Assert.All(problems, p => Assert.StartsWith("Sleeves", p));

        Dictionary<string, string?> pairs = DesignFile.SuggestPairs(design, ShortSleeve.Panels);
        Assert.Equal("ooWMMU", pairs["yH9u81"]); // left sleeve
        Assert.Equal("OVn8gT", pairs["8AkKKz"]); // right sleeve
        foreach (DesignYarn yarn in design.Yarns)
        {
            DesignPanel from = design.Panels.Single(p => p.Id == yarn.PanelId);
            Panel to = ShortSleeve.Panels.Single(p => p.Id == pairs[yarn.PanelId!]);
            List<Point2> placed = DesignFile.Reapply(yarn, from, to, sameGarment: true);
            if (to.Id == from.Id)
                Assert.Equal(yarn.Controls, placed);
            else
            {
                // The LED yarn starts in the middle of the long sleeve, a place the short sleeve does not have. It
                // starts on the short sleeve all the same. It is longer than the short sleeve, so its check warns.
                Assert.NotNull(PanelMapping.Locate2d(to, placed[0]));
                Assert.Equal(YarnPlacement.OutsideProblem, YarnPlacement.Check(ShortSleeve.Panels, Types.Single(t => t.Id == yarn.Type), placed).Problem);
            }
        }
    }

    // sample/clo-run is the sample garment exported again (in another pose): the same 2D meshes at the same places, but
    // the two sleeves have new IDs and the ribbing is third in the pattern list.
    static readonly CloGarment Run = CloImport.Read(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo-run/OBJ.obj")),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/clo-run/pattern.json")));

    [Fact]
    public void PanelWithANewIdButTheSame2dMeshIsUnchanged()
    {
        Design design = SampleDesign();
        Assert.Contains(design.Panels, p => !Run.Panels.Any(r => r.Id == p.Id));

        // No panel counts as changed, so the yarns load where they were, without the dialog (Junke, 2026-10-15).
        Assert.Empty(DesignFile.Mismatches(design, Run.Panels));
        // Each design panel finds the panel that Pose.Match finds by comparing the whole 2D mesh, the left sleeve the
        // left one and the right sleeve the right one.
        Dictionary<string, Panel> byMesh = Pose.Match(Garment.Panels.ToList(), Run.Panels.ToList());
        Assert.All(design.Panels, p => Assert.Equal(byMesh[p.Id].Id, DesignFile.Unchanged(p, Run.Panels)?.Id));
        Dictionary<string, string?> pairs = DesignFile.SuggestPairs(design, Run.Panels);
        Assert.All(design.Panels, p => Assert.Equal(byMesh[p.Id].Id, pairs[p.Id]));
    }

    [Fact]
    public void YarnAlongTheSleeveCapStaysAtTheCapOfTheShortSleeve()
    {
        // Junke's check of 2026-10-09: an LED yarn along the cap of the long left sleeve, loaded onto the short sleeve.
        // The cap is sewn to the armhole, which did not change, so the yarn must lie along the cap again.
        Panel longSleeve = Garment.Panels.Single(p => p.Id == "yH9u81");
        Panel shortSleeve = ShortSleeve.Panels.Single(p => p.Id == "ooWMMU");
        // These tests are about the shape of yarns on the sample. The rule of the circuit's stretch (2026-10-28) has its own tests in StretchTests.
        YarnType led = Types.Single(t => t.Id == "led") with { CircuitMaxStretch = 100 };
        DesignPanel from = DesignFile.Describe(longSleeve);
        Point2 top = longSleeve.Vertices2d.MaxBy(v => v.Y);
        List<Point2> controls = YarnPath.AlongEdge(longSleeve, new Point2(top.X - 80, top.Y - 20), new Point2(top.X + 100, top.Y), led);
        Assert.Null(YarnPlacement.Check(new[] { longSleeve }, led, controls).Problem);

        var yarn = new DesignYarn(led.Id, longSleeve.Id, controls, led.Length, led.Length / 2);
        List<Point2> placed = DesignFile.Reapply(yarn, from, shortSleeve, sameGarment: true);
        Assert.Null(YarnPlacement.Check(new[] { shortSleeve }, led, placed).Problem);
        // It keeps its distance from the edge.
        double before = YarnPath.NearestOnOutline(longSleeve, controls[1]).Distance;
        double after = YarnPath.NearestOnOutline(shortSleeve, placed[1]).Distance;
        Assert.True(Math.Abs(before - after) < 2, $"{before:F1} mm from the edge before, {after:F1} mm after");
    }

    [Fact]
    public void UnknownYarnTypeIsRefused()
    {
        Design design = SampleDesign();
        string path = Path.Combine(Path.GetTempPath(), $"design-{Guid.NewGuid()}.json");
        try
        {
            DesignFile.Write(path, design with { Yarns = new[] { design.Yarns[0] with { Type = "no-such-yarn" } } });
            Assert.Throws<InvalidDataException>(() => DesignFile.Read(path, Types));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

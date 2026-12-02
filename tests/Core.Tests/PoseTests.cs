using Xunit;

namespace YarnDesignEditor.Core.Tests;

// M8 step 3: other poses of the same garment.
public class PoseTests
{
    static CloGarment Read(string folder) => CloImport.Read(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, $"../../../../../sample/{folder}/OBJ.obj")),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, $"../../../../../sample/{folder}/pattern.json")));

    static readonly CloGarment Standing = Read("clo");

    [Theory]
    [InlineData("clo-run")]
    [InlineData("clo-stand")]
    public void PoseExportsMatchTheGarmentByTheir2dMesh(string folder)
    {
        // In both pose exports the sleeves have new IDs and the ribbing comes third.
        Dictionary<string, Panel> match = Pose.Match(Standing.Panels, Read(folder).Panels);
        Assert.Equal(5, match.Count);
        Assert.Equal("2ZFa0E", match["yH9u81"].Id);
        Assert.Equal("seRrjf", match["8AkKKz"].Id);
        Assert.Equal("DMssMQ", match["DMssMQ"].Id);
        Assert.Equal("C6AeRK", match["C6AeRK"].Id);
    }

    [Fact]
    public void AnotherGarmentIsNotAPose()
    {
        // The short sleeve export has other sleeves, so it is not a pose of the long sleeve T-shirt.
        var error = Assert.Throws<InvalidDataException>(() => Pose.Match(Standing.Panels, Read("clo-short-sleeve").Panels));
        Assert.Contains("Sleeves (yH9u81)", error.Message);
        Assert.Contains("Sleeves (8AkKKz)", error.Message);
        Assert.DoesNotContain("Body_Front", error.Message);
    }

    [Fact]
    public void StretchAlongAYarnIsTheMostOverAllPoses()
    {
        // A flat 100 mm square, unstretched as imported, and stretched 10 percent along x in another pose.
        var v2 = new[] { new Point2(0, 0), new Point2(100, 0), new Point2(100, 100), new Point2(0, 100) };
        var panel = new Panel("p", "P", v2.Select(p => new Point3(p.X, p.Y, 0)).ToArray(), v2, new[] { 0, 1, 2, 0, 2, 3 })
        {
            OtherPoses = new[] { v2.Select(p => new Point3(1.1 * p.X, p.Y, 0)).ToArray() },
        };
        Assert.Equal(10, Stretch.Along(panel, 0, 1, 0), 9);
        Assert.Equal(0, Stretch.Along(panel, 0, 0, 1), 9);
        Assert.Equal(0, Stretch.OfTriangles(panel)[0].Largest, 9);
        Assert.Equal(10, Stretch.MostOverPoses(panel)[0].Largest, 9);
    }

    [Fact]
    public void RunPoseStretchesTheSleevesFarMoreThanStanding()
    {
        // With the run pose added, many more triangles of each sleeve stretch above the 17 percent limit.
        Dictionary<string, Panel> run = Pose.Match(Standing.Panels, Read("clo-run").Panels);
        foreach (Panel panel in Standing.Panels.Where(p => p.Name == "Sleeves"))
        {
            Panel both = panel with { OtherPoses = new[] { run[panel.Id].Vertices3d } };
            int standing = Stretch.OfTriangles(panel).Count(s => s.Largest > 17), most = Stretch.MostOverPoses(both).Count(s => s.Largest > 17);
            Assert.True(most > 10 * Math.Max(1, standing), $"{standing} triangles above 17 percent standing, {most} over both poses");
        }
    }
}

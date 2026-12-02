namespace YarnDesignEditor.Core;

// Other poses of a garment (DESIGN.md M8 step 3): the same garment exported from CLO with the avatar in another pose.
// Every panel then has the same vertices, triangles, and 2D positions, and only its 3D vertices differ.
public static class Pose
{
    // A panel whose 2D vertices are within this (mm) of another's, after moving the whole panel, has the same 2D mesh.
    const double SameTolerance = 0.01;

    // For each panel of the garment, by ID, the panel of the pose export with the same 2D mesh: the same triangles and
    // the same 2D vertices, up to a move of the whole panel. IDs and order cannot be used: in the sample poses CLO gave
    // the sleeves new IDs and put the ribbing third. If several pose panels have the same shape, the one at the same
    // place in the pattern wins, so pass the garment in pattern coordinates. Each pose panel is used once.
    // Throws InvalidDataException that names every garment panel without exactly one match.
    public static Dictionary<string, Panel> Match(IReadOnlyList<Panel> garment, IReadOnlyList<Panel> pose)
    {
        static bool Close(Point2 a, Point2 b) => Math.Abs(a.X - b.X) <= SameTolerance && Math.Abs(a.Y - b.Y) <= SameTolerance;
        static bool SameShape(Panel a, Panel b) =>
            a.Vertices2d.Length == b.Vertices2d.Length && a.Triangles.SequenceEqual(b.Triangles)
            && a.Vertices2d.Zip(b.Vertices2d).All(v => Close(
                new Point2(v.First.X - a.Vertices2d[0].X, v.First.Y - a.Vertices2d[0].Y),
                new Point2(v.Second.X - b.Vertices2d[0].X, v.Second.Y - b.Vertices2d[0].Y)));

        var result = new Dictionary<string, Panel>();
        var used = new HashSet<Panel>();
        var problems = new List<string>();
        foreach (Panel panel in garment)
        {
            List<Panel> candidates = pose.Where(p => !used.Contains(p) && SameShape(panel, p)).ToList();
            if (candidates.Count > 1)
                candidates = candidates.Where(p => Close(p.Vertices2d[0], panel.Vertices2d[0])).ToList();
            if (candidates.Count != 1)
            {
                problems.Add(candidates.Count == 0
                    ? $"{panel.Name} ({panel.Id}) has no panel with the same 2D mesh in the pose."
                    : $"{panel.Name} ({panel.Id}) has {candidates.Count} panels with the same 2D mesh in the pose, at the same place.");
                continue;
            }
            result[panel.Id] = candidates[0];
            used.Add(candidates[0]);
        }
        if (problems.Count > 0)
            throw new InvalidDataException("The pose is not the same garment: " + string.Join(" ", problems));
        return result;
    }
}

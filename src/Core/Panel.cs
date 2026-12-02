namespace YarnDesignEditor.Core;

public readonly record struct Point2(double X, double Y);

public readonly record struct Point3(double X, double Y, double Z);

// One pattern piece. Vertex i of Vertices3d and Vertices2d is the same point of the fabric.
// Both meshes share one triangle list, so their topology is identical.
// Triangles holds three vertex indices per triangle.
public sealed record Panel(string Id, string Name, Point3[] Vertices3d, Point2[] Vertices2d, int[] Triangles)
{
    // The panel's 3D vertices in other poses of the garment, each with the same vertices and triangles as Vertices3d
    // (DESIGN.md M8 step 3). Empty if the garment has one pose.
    public IReadOnlyList<Point3[]> OtherPoses { get; init; } = Array.Empty<Point3[]>();

    // The keep-out regions the user drew on this panel (meeting of 2026-10-28; Junke, 2026-11-10): closed polygons in the
    // panel's plane, without the first point repeated. No yarn and no wire may go into one.
    public IReadOnlyList<Point2[]> KeepOut { get; init; } = Array.Empty<Point2[]>();

    // Whether p, a point of the panel's plane, lies in one of the panel's keep-out regions.
    public bool InKeepOut(Point2 p) => KeepOut.Any(region => Inside(region, p));

    // Whether p lies inside a closed polygon: a ray from p toward +x crosses its outline an odd number of times.
    public static bool Inside(IReadOnlyList<Point2> polygon, Point2 p)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            Point2 a = polygon[i], b = polygon[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < a.X + (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y))
                inside = !inside;
        }
        return inside;
    }
}

public sealed record TriangleMesh(Point3[] Vertices, int[] Triangles);

// One side of a seam: the sewn part of a panel's edge, as a polyline on the boundary of the panel's 2D mesh.
public sealed record SeamSide(string PanelId, Point2[] Curve);

// Two panel edges that are sewn together. The first point of A is sewn to the first point of B. Points in between
// match by the fraction of length along each side, because the two sides can differ in length (eased seams).
public sealed record Seam(string Id, SeamSide A, SeamSide B);

public sealed record CloGarment(IReadOnlyList<Panel> Panels, IReadOnlyList<Seam> Seams, TriangleMesh Avatar);

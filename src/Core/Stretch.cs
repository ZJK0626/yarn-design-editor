namespace YarnDesignEditor.Core;

// How much the fabric is stretched in the draped garment (DESIGN.md M8). Each triangle maps linearly from its 2D
// triangle in the pattern to its 3D triangle on the garment. The two singular values of that map are the principal
// stretches: how much longer the fabric got in its most and in its least stretched direction. Their product is how much
// its area grew.
public static class Stretch
{
    // For each triangle of the panel, in percent: the largest principal stretch, and the change of area.
    // 0 means the 3D triangle has the size of the 2D one. A negative value means the fabric got shorter or smaller.
    public static (double Largest, double Area)[] OfTriangles(Panel panel)
    {
        var result = new (double, double)[panel.Triangles.Length / 3];
        for (int t = 0; t < result.Length; t++)
            result[t] = Principal(panel, panel.Vertices3d, t);
        return result;
    }

    // The largest principal stretch of one triangle, the most over all poses of the panel, in percent. The check of a
    // circuit (FPC) uses it for the few triangles under the circuit (meeting of 2026-10-28).
    public static double LargestOverPoses(Panel panel, int triangle) =>
        panel.OtherPoses.Prepend(panel.Vertices3d).Max(pose => Principal(panel, pose, triangle).Largest);

    // Both measures of triangle t in the pose `vertices3d`. The singular values of its map are the square roots of the
    // eigenvalues of [u v]^T [u v].
    static (double Largest, double Area) Principal(Panel panel, Point3[] vertices3d, int t)
    {
        (double ux, double uy, double uz, double vx, double vy, double vz) = Map(panel, vertices3d, t);
        double uu = ux * ux + uy * uy + uz * uz, vv = vx * vx + vy * vy + vz * vz, uv = ux * vx + uy * vy + uz * vz;
        double half = (uu + vv) / 2, spread = Math.Sqrt((uu - vv) * (uu - vv) / 4 + uv * uv);
        double largest = Math.Sqrt(half + spread), smallest = Math.Sqrt(Math.Max(0, half - spread));
        return (100 * (largest - 1), 100 * (largest * smallest - 1));
    }

    // For each triangle, the most of each measure over all poses of the panel: Vertices3d and OtherPoses (M8 step 3).
    public static (double Largest, double Area)[] MostOverPoses(Panel panel)
    {
        (double Largest, double Area)[] most = OfTriangles(panel);
        foreach (Point3[] pose in panel.OtherPoses)
        {
            (double Largest, double Area)[] other = OfTriangles(panel with { Vertices3d = pose, OtherPoses = Array.Empty<Point3[]>() });
            for (int t = 0; t < most.Length; t++)
                most[t] = (Math.Max(most[t].Largest, other[t].Largest), Math.Max(most[t].Area, other[t].Area));
        }
        return most;
    }

    // How much the fabric of a triangle is stretched in the 2D direction (dx, dy), in percent (DESIGN.md M8 step 2):
    // the most over all poses of the panel (step 3). A yarn is only harmed by stretch along it, so its check uses this
    // and not the largest stretch.
    public static double Along(Panel panel, int triangle, double dx, double dy)
    {
        double length = Math.Sqrt(dx * dx + dy * dy), x = dx / length, y = dy / length;
        double most = double.NegativeInfinity;
        foreach (Point3[] pose in panel.OtherPoses.Prepend(panel.Vertices3d))
        {
            (double ux, double uy, double uz, double vx, double vy, double vz) = Map(panel, pose, triangle);
            double sx = ux * x + vx * y, sy = uy * x + vy * y, sz = uz * x + vz * y;
            most = Math.Max(most, 100 * (Math.Sqrt(sx * sx + sy * sy + sz * sz) - 1));
        }
        return most;
    }

    // The linear map of triangle t from its 2D triangle to its 3D triangle in the pose `vertices3d`, as the 3D vectors
    // u and v that the 2D directions x and y go to. It takes the 2D edges e1 = b - a and e2 = c - a to the 3D edges f1
    // and f2: [u v] = [f1 f2] [e1 e2]^-1.
    static (double, double, double, double, double, double) Map(Panel panel, Point3[] vertices3d, int t)
    {
        int[] tri = panel.Triangles;
        Point2 a = panel.Vertices2d[tri[3 * t]], b = panel.Vertices2d[tri[3 * t + 1]], c = panel.Vertices2d[tri[3 * t + 2]];
        Point3 a3 = vertices3d[tri[3 * t]], b3 = vertices3d[tri[3 * t + 1]], c3 = vertices3d[tri[3 * t + 2]];
        double e11 = b.X - a.X, e21 = b.Y - a.Y, e12 = c.X - a.X, e22 = c.Y - a.Y, det = e11 * e22 - e12 * e21;
        double i11 = e22 / det, i12 = -e12 / det, i21 = -e21 / det, i22 = e11 / det;
        double f1x = b3.X - a3.X, f1y = b3.Y - a3.Y, f1z = b3.Z - a3.Z, f2x = c3.X - a3.X, f2y = c3.Y - a3.Y, f2z = c3.Z - a3.Z;
        return (f1x * i11 + f2x * i21, f1y * i11 + f2y * i21, f1z * i11 + f2z * i21,
                f1x * i12 + f2x * i22, f1y * i12 + f2y * i22, f1z * i12 + f2z * i22);
    }
}

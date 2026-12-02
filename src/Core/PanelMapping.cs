namespace YarnDesignEditor.Core;

// A location on a panel: a triangle and the barycentric weights of its three corners.
// The same location is valid on the 2D and the 3D mesh, because both share the triangle list.
public readonly record struct MeshPoint(int Triangle, double A, double B, double C);

// Barycentric mapping between the 2D and 3D mesh of a panel. See DESIGN.md Section 5.
public static class PanelMapping
{
    // Finds the triangle of the 2D mesh that contains p. Returns null if p is outside the panel.
    // If p lies on an edge shared by two triangles, the one with the lower index is returned.
    public static MeshPoint? Locate2d(Panel panel, Point2 p)
    {
        const double eps = 1e-9;
        int[] tri = panel.Triangles;
        Grid grid = Grids.GetValue(panel, BuildGrid);
        int cx = (int)Math.Floor((p.X - grid.MinX) / grid.Cell), cy = (int)Math.Floor((p.Y - grid.MinY) / grid.Cell);
        if (cx < 0 || cy < 0 || cx >= grid.Columns || cy >= grid.Rows)
            return null;
        foreach (int t in grid.Cells[cy * grid.Columns + cx])
        {
            Point2 a = panel.Vertices2d[tri[t]], b = panel.Vertices2d[tri[t + 1]], c = panel.Vertices2d[tri[t + 2]];
            double d = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            if (d == 0)
                continue;
            double wb = ((p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y)) / d;
            double wc = ((b.X - a.X) * (p.Y - a.Y) - (p.X - a.X) * (b.Y - a.Y)) / d;
            double wa = 1 - wb - wc;
            if (wa >= -eps && wb >= -eps && wc >= -eps)
                return new MeshPoint(t / 3, wa, wb, wc);
        }
        return null;
    }

    // A grid over the 2D mesh. Each cell lists, in index order, the triangles whose bounding box touches it, so
    // Locate2d tests a few triangles instead of all of them. Checking and placing a yarn locate thousands of points on
    // every mouse move, and a panel has up to about 12,000 triangles; testing them all made placing slow (DESIGN.md M6).
    // `Cells` holds the start index of each triangle in Panel.Triangles. The bounding boxes are grown by 1e-6 mm, so a
    // point that Locate2d accepts within its rounding tolerance is still in the cell of its triangle.
    sealed record Grid(double MinX, double MinY, double Cell, int Columns, int Rows, List<int>[] Cells);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Panel, Grid> Grids = new();

    static Grid BuildGrid(Panel panel)
    {
        const double grow = 1e-6;
        int[] tri = panel.Triangles;
        double minX = panel.Vertices2d.Min(v => v.X) - grow, minY = panel.Vertices2d.Min(v => v.Y) - grow;
        double maxX = panel.Vertices2d.Max(v => v.X) + grow, maxY = panel.Vertices2d.Max(v => v.Y) + grow;
        // About two triangles per cell.
        double cell = Math.Sqrt((maxX - minX) * (maxY - minY) / Math.Max(1, tri.Length / 3 / 2));
        int columns = Math.Max(1, (int)Math.Ceiling((maxX - minX) / cell)), rows = Math.Max(1, (int)Math.Ceiling((maxY - minY) / cell));
        var cells = new List<int>[columns * rows];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = new List<int>();
        for (int t = 0; t < tri.Length; t += 3)
        {
            Point2 a = panel.Vertices2d[tri[t]], b = panel.Vertices2d[tri[t + 1]], c = panel.Vertices2d[tri[t + 2]];
            int x0 = (int)Math.Floor((Math.Min(a.X, Math.Min(b.X, c.X)) - grow - minX) / cell), x1 = (int)Math.Floor((Math.Max(a.X, Math.Max(b.X, c.X)) + grow - minX) / cell);
            int y0 = (int)Math.Floor((Math.Min(a.Y, Math.Min(b.Y, c.Y)) - grow - minY) / cell), y1 = (int)Math.Floor((Math.Max(a.Y, Math.Max(b.Y, c.Y)) + grow - minY) / cell);
            for (int y = Math.Max(0, y0); y <= Math.Min(rows - 1, y1); y++)
                for (int x = Math.Max(0, x0); x <= Math.Min(columns - 1, x1); x++)
                    cells[y * columns + x].Add(t);
        }
        return new Grid(minX, minY, cell, columns, rows, cells);
    }

    // Finds the point of the 2D mesh closest to p. Use it for points on the panel edge, such as seam points,
    // which rounding can put just outside every triangle.
    public static MeshPoint Closest2d(Panel panel, Point2 p)
    {
        if (Locate2d(panel, p) is MeshPoint inside)
            return inside;
        int[] tri = panel.Triangles;
        MeshPoint best = default;
        double bestDistance = double.MaxValue;
        var q = new Point3(p.X, p.Y, 0);
        for (int t = 0; t < tri.Length; t += 3)
        {
            Point2 a = panel.Vertices2d[tri[t]], b = panel.Vertices2d[tri[t + 1]], c = panel.Vertices2d[tri[t + 2]];
            (double wa, double wb, double wc) = ClosestOnTriangle(q, new Point3(a.X, a.Y, 0), new Point3(b.X, b.Y, 0), new Point3(c.X, c.Y, 0));
            double x = wa * a.X + wb * b.X + wc * c.X, y = wa * a.Y + wb * b.Y + wc * c.Y;
            double distance = (x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = new MeshPoint(t / 3, wa, wb, wc);
            }
        }
        return best;
    }

    // Finds the point of the 3D mesh closest to p.
    public static MeshPoint Closest3d(Panel panel, Point3 p)
    {
        int[] tri = panel.Triangles;
        MeshPoint best = default;
        double bestDistance = double.MaxValue;
        for (int t = 0; t < tri.Length; t += 3)
        {
            (double wa, double wb, double wc) = ClosestOnTriangle(p, panel.Vertices3d[tri[t]], panel.Vertices3d[tri[t + 1]], panel.Vertices3d[tri[t + 2]]);
            Point3 q = Combine(panel.Vertices3d[tri[t]], panel.Vertices3d[tri[t + 1]], panel.Vertices3d[tri[t + 2]], wa, wb, wc);
            double distance = (q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y) + (q.Z - p.Z) * (q.Z - p.Z);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = new MeshPoint(t / 3, wa, wb, wc);
            }
        }
        return best;
    }

    public static Point3 To3d(Panel panel, MeshPoint m)
    {
        int t = m.Triangle * 3;
        return Combine(panel.Vertices3d[panel.Triangles[t]], panel.Vertices3d[panel.Triangles[t + 1]], panel.Vertices3d[panel.Triangles[t + 2]], m.A, m.B, m.C);
    }

    public static Point2 To2d(Panel panel, MeshPoint m)
    {
        int t = m.Triangle * 3;
        Point2 a = panel.Vertices2d[panel.Triangles[t]], b = panel.Vertices2d[panel.Triangles[t + 1]], c = panel.Vertices2d[panel.Triangles[t + 2]];
        return new Point2(m.A * a.X + m.B * b.X + m.C * c.X, m.A * a.Y + m.B * b.Y + m.C * c.Y);
    }

    internal static Point3 Combine(Point3 a, Point3 b, Point3 c, double wa, double wb, double wc) =>
        new(wa * a.X + wb * b.X + wc * c.X, wa * a.Y + wb * b.Y + wc * c.Y, wa * a.Z + wb * b.Z + wc * c.Z);

    static double Dot(Point3 u, Point3 v) => u.X * v.X + u.Y * v.Y + u.Z * v.Z;

    static Point3 Sub(Point3 u, Point3 v) => new(u.X - v.X, u.Y - v.Y, u.Z - v.Z);

    // Closest point on triangle abc to p, as barycentric weights.
    // Ericson, Real-Time Collision Detection, Section 5.1.5.
    internal static (double, double, double) ClosestOnTriangle(Point3 p, Point3 a, Point3 b, Point3 c)
    {
        Point3 ab = Sub(b, a), ac = Sub(c, a), ap = Sub(p, a);
        double d1 = Dot(ab, ap), d2 = Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0)
            return (1, 0, 0);

        Point3 bp = Sub(p, b);
        double d3 = Dot(ab, bp), d4 = Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3)
            return (0, 1, 0);

        double vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
        {
            double v = d1 / (d1 - d3);
            return (1 - v, v, 0);
        }

        Point3 cp = Sub(p, c);
        double d5 = Dot(ab, cp), d6 = Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6)
            return (0, 0, 1);

        double vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
        {
            double w = d2 / (d2 - d6);
            return (1 - w, 0, w);
        }

        double va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
        {
            double w = (d4 - d3) / (d4 - d3 + (d5 - d6));
            return (0, 1 - w, w);
        }

        double denom = 1 / (va + vb + vc);
        double vv = vb * denom, ww = vc * denom;
        return (1 - vv - ww, vv, ww);
    }
}

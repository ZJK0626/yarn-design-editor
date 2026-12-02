namespace YarnDesignEditor.Core;

// Maps points across a seam, from one panel edge to the panel edge sewn to it (DESIGN.md M4).
public static class SeamMapping
{
    // The point of side `to` that is sewn to point p of side `from`. p is first moved to the nearest point of `from`.
    public static Point2 Across(SeamSide from, SeamSide to, Point2 p)
    {
        (double _, double fraction) = Project(from.Curve, p);
        return YarnPath.Slice(to.Curve, 0, fraction * YarnPath.Length(to.Curve))[^1];
    }

    // Distance from p to a polyline, and the fraction of the polyline's length at the nearest point.
    public static (double Distance, double Fraction) Project(IReadOnlyList<Point2> curve, Point2 p)
    {
        double best = double.PositiveInfinity, bestAt = 0, walked = 0;
        for (int i = 0; i + 1 < curve.Count; i++)
        {
            Point2 a = curve[i], b = curve[i + 1];
            double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy, l = Math.Sqrt(l2);
            double t = l2 == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1);
            double d = Math.Sqrt(Math.Pow(p.X - (a.X + t * dx), 2) + Math.Pow(p.Y - (a.Y + t * dy), 2));
            if (d < best)
                (best, bestAt) = (d, walked + t * l);
            walked += l;
        }
        return (best, walked == 0 ? 0 : bestAt / walked);
    }
}

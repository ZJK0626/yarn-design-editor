namespace YarnDesignEditor.Core;

// One end of a placed yarn, where the four wires of the bus come out (DESIGN.md M7): its panel, the point in the panel's
// plane, the point on the 3D garment, and Outward, the unit direction in the panel's plane in which the yarn ends: a wire
// leaves the end that way.
public readonly record struct Terminal(Panel Panel, Point2 Point, Point3 Point3d, Point2 Outward);

// One yarn of the chain: its index in the list given to Wiring.Chain, and which way the bus runs through it. Not reversed,
// the wire comes in at the yarn's start and leaves from its end; reversed, the other way. The first yarn of the chain,
// the microcontroller yarn, has no wire coming in, so for it only the end the bus leaves from counts.
public readonly record struct ChainLink(int Yarn, bool Reversed);

// The part of a wire on one panel, in the panel's plane (DESIGN.md M7). A wire is a list of sections in order: the first
// starts at a terminal, each next one starts on the seam where the one before it ended, and the last ends at a terminal.
// Points are the points of its curve. Controls are the points the user drags (M7 step 4): the turns of the routed path,
// and points at most YarnPath.ControlSpacing apart between them. After an edit, the curve is the smooth curve through
// them (Wiring.Curve). The first and the last stay where they are: a terminal or a seam point. A jumper has none.
public sealed record WireSection(Panel Panel, List<Point2> Points)
{
    public List<Point2>? Controls { get; init; }
}

// A line a wire keeps Clearance mm away from, on a panel, in the panel's plane: since 2026-10-22 the circuit (FPC) of a
// yarn. Group is the ID of the yarn group the line belongs to, or null.
public sealed record Obstacle(Panel Panel, IReadOnlyList<Point2> Line, double Clearance, string? Group = null);

public static class Wiring
{
    // PLACEHOLDER distance until the hardware team answers (DESIGN.md M7, question C2), in millimetres: from a wire to a
    // panel edge that is not a seam the wire may cross. A wire may cross yarns and other wires, as yarns may cross each
    // other, and keeps away only from circuits (hardware team and Junke, 2026-10-22). Before, it kept 5 mm from every yarn
    // and 3 mm from every other wire.
    public const double EdgeClearance = 5;

    // A wire is routed on a grid of GridStep mm, and every straight part of it is checked every CheckStep mm.
    const double GridStep = 5;
    const double CheckStep = 1;

    // Within this distance of its terminals, a wire may come closer to the yarns its terminals lie on, and to the edges,
    // and must stay within TerminalSpread degrees of the terminal's Outward direction (Junke, 2026-10-15: a wire that came
    // back at a yarn's end met the yarn at a sharp angle). PLACEHOLDER.
    const double TerminalReach = 10;
    const double TerminalSpread = 60;

    // A wire leaves a yarn's end along the yarn and turns in a small bend, so it does not meet the yarn at an angle
    // (Junke, 2026-11-10: a wire that left a yarn at 50 degrees had a sharp corner there, which a real wire does not
    // have). The bend starts at the yarn's end, turns round the point this far ahead of it, in mm, and ends as far past
    // that point at most (Wiring.Curve). PLACEHOLDER: as long as the smallest bend radius of the yarns, 5 mm. A turn of
    // 60 degrees then has a radius of 7.5 mm at its tightest.
    public const double TerminalLead = 5;

    // A wire is a smooth curve, given as points this far apart, in mm.
    const double WireStep = 2;

    // A wire crossing a seam counts as this many mm longer, so it does not pass from panel to panel for a small gain
    // (Junke, 2026-10-15: a wire went from the front over to the back and on to the sleeve). PLACEHOLDER.
    public const double SeamCrossingCost = 50;

    // The lines of a panel that matter to a wire: an edge it keeps away from, a seam it may cross, the line of the yarn
    // one of its terminals lies on, and any other obstacle.
    enum LineKind { Edge, Sewn, Own, Other }

    // How far a jumper of a yarn group runs on past the yarn ends before it turns to the next yarn. PLACEHOLDER (C6).
    public const double JumperReach = 3;

    // The jumpers of a yarn group, in the order of its yarns, and the group's two terminals (DESIGN.md, yarn groups; Junke,
    // 2026-10-15). Jumper i joins yarn i to yarn i + 1: at the ends of yarns 0 and 1, then at the starts of yarns 1 and 2,
    // and so on, so the bus runs through the group like a snake. A jumper leaves each yarn end along the yarn by
    // JumperReach and crosses over. The group's terminals are the start of yarn 0 and the end of the last yarn that no
    // jumper uses. Null if two yarns to be joined end on different panels, after a yarn was moved across a seam.
    public static (List<WireSection> Jumpers, (Terminal Start, Terminal End) Ends)? Snake(IReadOnlyList<(Terminal Start, Terminal End)> yarns)
    {
        var jumpers = new List<WireSection>();
        static Point2 Ahead(Terminal t) => new(t.Point.X + t.Outward.X * JumperReach, t.Point.Y + t.Outward.Y * JumperReach);
        for (int i = 0; i + 1 < yarns.Count; i++)
        {
            Terminal a = i % 2 == 0 ? yarns[i].End : yarns[i].Start, b = i % 2 == 0 ? yarns[i + 1].End : yarns[i + 1].Start;
            if (a.Panel.Id != b.Panel.Id)
                return null;
            jumpers.Add(new WireSection(a.Panel, new List<Point2> { a.Point, Ahead(a), Ahead(b), b.Point }));
        }
        return (jumpers, (yarns[0].Start, yarns.Count % 2 == 0 ? yarns[^1].Start : yarns[^1].End));
    }

    // Up to this many yarns after the first, Chain tries every order. 12 yarns take about 2.4 million steps.
    const int ExactLimit = 12;

    // The terminals of a yarn: the start and the end of its path, on the panels they lie on. Null for a yarn that starts
    // off every panel. An end that is off its panel, after the yarn left it at an edge that is not sewn, maps to the
    // nearest point of the panel in 3D. Outward is measured from the point of the yarn 3 mm before its end, or from the
    // other end of the section if that is shorter.
    public static (Terminal Start, Terminal End)? Terminals(YarnCheck check)
    {
        if (check.Panel == null)
            return null;
        YarnSection first = check.Sections[0], last = check.Sections[^1];
        static Terminal At(Panel panel, IReadOnlyList<Point2> fromEnd)
        {
            Point2 end = fromEnd[0];
            Point2 before = fromEnd.FirstOrDefault(q => Distance(end, q) >= 3, fromEnd[^1]);
            double length = Distance(end, before);
            return new Terminal(panel, end, PanelMapping.To3d(panel, PanelMapping.Closest2d(panel, end)),
                new Point2((end.X - before.X) / length, (end.Y - before.Y) / length));
        }
        return (At(first.Panel!, first.Points), At(last.Panel!, Enumerable.Reverse(last.Points).ToList()));
    }

    // The terminal a wire comes in at, and the one it leaves from.
    public static Terminal In((Terminal Start, Terminal End) yarn, bool reversed) => reversed ? yarn.End : yarn.Start;

    public static Terminal Out((Terminal Start, Terminal End) yarn, bool reversed) => reversed ? yarn.Start : yarn.End;

    // The chain of the bus from yarn `first`, the microcontroller yarn, through every other yarn once (DESIGN.md M7, step
    // 1). Each yarn carries the bus through, so it can be joined at either end. The order and the ends minimize the sum of
    // the straight 3D distances between joined terminals, an estimate of the wire lengths before they are routed. With up
    // to ExactLimit other yarns, every order is tried by dynamic programming over the sets of yarns already joined; with
    // more, the nearest terminal comes next.
    public static List<ChainLink> Chain(IReadOnlyList<(Terminal Start, Terminal End)> yarns, int first)
    {
        List<int> others = Enumerable.Range(0, yarns.Count).Where(i => i != first).ToList();
        List<ChainLink> best = new() { new ChainLink(first, false) };
        double bestCost = double.PositiveInfinity;
        if (others.Count == 0)
            return best;
        foreach (bool firstReversed in new[] { false, true })
        {
            Terminal start = Out(yarns[first], firstReversed);
            (List<ChainLink> rest, double cost) = others.Count <= ExactLimit ? Exact(yarns, others, start) : Nearest(yarns, others, start);
            if (cost < bestCost)
            {
                bestCost = cost;
                best = rest.Prepend(new ChainLink(first, firstReversed)).ToList();
            }
        }
        return best;
    }

    static double Distance(Terminal a, Terminal b) =>
        Math.Sqrt(Math.Pow(a.Point3d.X - b.Point3d.X, 2) + Math.Pow(a.Point3d.Y - b.Point3d.Y, 2) + Math.Pow(a.Point3d.Z - b.Point3d.Z, 2));

    // The shortest order of `others` after a wire leaving `start`. cost[set, j, r] is the shortest chain that joins the
    // yarns in `set` (bits of indexes into `others`) and ends at others[j], run through reversed if r is 1.
    static (List<ChainLink>, double) Exact(IReadOnlyList<(Terminal Start, Terminal End)> yarns, List<int> others, Terminal start)
    {
        int n = others.Count, all = (1 << n) - 1;
        var cost = new double[all + 1, n, 2];
        var previous = new (int Yarn, int Reversed)[all + 1, n, 2];
        for (int set = 0; set <= all; set++)
            for (int j = 0; j < n; j++)
                cost[set, j, 0] = cost[set, j, 1] = double.PositiveInfinity;
        for (int j = 0; j < n; j++)
            for (int r = 0; r < 2; r++)
            {
                cost[1 << j, j, r] = Distance(start, In(yarns[others[j]], r == 1));
                previous[1 << j, j, r] = (-1, -1);
            }
        for (int set = 1; set <= all; set++)
            for (int j = 0; j < n; j++)
                for (int r = 0; r < 2; r++)
                {
                    double here = cost[set, j, r];
                    if (double.IsPositiveInfinity(here))
                        continue;
                    Terminal leave = Out(yarns[others[j]], r == 1);
                    for (int k = 0; k < n; k++)
                        if ((set & (1 << k)) == 0)
                            for (int s = 0; s < 2; s++)
                            {
                                double next = here + Distance(leave, In(yarns[others[k]], s == 1));
                                if (next < cost[set | (1 << k), k, s])
                                {
                                    cost[set | (1 << k), k, s] = next;
                                    previous[set | (1 << k), k, s] = (j, r);
                                }
                            }
                }

        (int last, int lastReversed) = Enumerable.Range(0, n).SelectMany(j => new[] { (j, 0), (j, 1) }).MinBy(e => cost[all, e.Item1, e.Item2]);
        double total = cost[all, last, lastReversed];
        var chain = new List<ChainLink>();
        for (int set = all, j = last, r = lastReversed; j >= 0;)
        {
            chain.Add(new ChainLink(others[j], r == 1));
            (int pj, int pr) = previous[set, j, r];
            set &= ~(1 << j);
            (j, r) = (pj, pr);
        }
        chain.Reverse();
        return (chain, total);
    }

    // The nearest terminal of a yarn not yet joined comes next.
    static (List<ChainLink>, double) Nearest(IReadOnlyList<(Terminal Start, Terminal End)> yarns, List<int> others, Terminal start)
    {
        var left = new List<int>(others);
        var chain = new List<ChainLink>();
        double total = 0;
        Terminal leave = start;
        while (left.Count > 0)
        {
            (int yarn, bool reversed) = left.SelectMany(y => new[] { (y, false), (y, true) }).MinBy(e => Distance(leave, In(yarns[e.Item1], e.Item2)));
            total += Distance(leave, In(yarns[yarn], reversed));
            chain.Add(new ChainLink(yarn, reversed));
            left.Remove(yarn);
            leave = Out(yarns[yarn], reversed);
        }
        return (chain, total);
    }

    // The curve of a wire section through its control points, given every WireStep mm, from exactly the first control
    // point to exactly the last (DESIGN.md M7 step 4). `leave` is the Outward direction of the terminal at the first
    // control point, if the section starts at a yarn's end, and `arrive` that of the terminal at the last one, if it
    // ends at one. At such an end the wire runs along the yarn first: the corner between that line and the line to the
    // next control point is rounded by a bend (a quadratic Bezier curve) from the yarn's end, round the point
    // TerminalLead mm ahead of it, to a point at most as far along the line to the next control point. The smooth curve
    // through the other control points starts where the bend ends, the way the bend ends. Without the bend, the curve
    // through the control points left the yarn's end towards the next control point, at an angle to the yarn.
    public static List<Point2> Curve(IReadOnlyList<Point2> controls, Point2? leave = null, Point2? arrive = null)
    {
        static Point2 Ahead(Point2 end, Point2 outward) => new(end.X + outward.X * TerminalLead, end.Y + outward.Y * TerminalLead);
        // The corners of the path: the control points, with the point ahead of each yarn's end after or before it.
        Point2? first = leave is { } l ? Ahead(controls[0], l) : null, last = arrive is { } a ? Ahead(controls[^1], a) : null;
        // The bend from a yarn's end round `corner` towards `next`, the corner of the path after it: its points every
        // half WireStep, from the yarn's end to where it ends. Only the end, if `next` is at the corner.
        static List<Point2> Bend(Point2 end, Point2 corner, Point2 next)
        {
            double far = Distance(corner, next);
            if (far < 1e-9)
                return new List<Point2> { end };
            Point2 to = Lerp(corner, next, Math.Min(TerminalLead, far / 2) / far);
            int pieces = (int)Math.Ceiling((Distance(end, corner) + Distance(corner, to)) / (WireStep / 2));
            return Enumerable.Range(0, pieces + 1).Select(k => (double)k / pieces)
                .Select(t => new Point2((1 - t) * (1 - t) * end.X + 2 * t * (1 - t) * corner.X + t * t * to.X, (1 - t) * (1 - t) * end.Y + 2 * t * (1 - t) * corner.Y + t * t * to.Y)).ToList();
        }
        List<Point2> head = first is { } f ? Bend(controls[0], f, controls.Count > 2 ? controls[1] : last ?? controls[1]) : new List<Point2> { controls[0] };
        List<Point2> tail = last is { } g ? Bend(controls[^1], g, controls.Count > 2 ? controls[^2] : first ?? controls[^2]) : new List<Point2> { controls[^1] };
        var through = new List<Point2> { head[^1] };
        through.AddRange(controls.Skip(1).Take(controls.Count - 2));
        through.Add(tail[^1]);
        List<Point2> middle = YarnPath.Sample(through, WireStep);
        (middle[0], middle[^1]) = (head[^1], tail[^1]);
        tail.Reverse();
        List<Point2> curve = head.Take(head.Count - 1).Concat(middle).Concat(tail.Skip(1)).ToList();
        (curve[0], curve[^1]) = (controls[0], controls[^1]);
        return curve;
    }

    // Where a wire section edited by hand leaves its panel, or null (DESIGN.md M7 step 4). Its ends lie on the panel's
    // edge, at a terminal or a seam, so a point within SeamTolerance of the outline counts as on the panel. The clearances
    // from circuits and edges are not checked for an edited wire: the user decided where it goes.
    public static Point2? Leaves(WireSection section)
    {
        foreach (Point2 p in section.Points)
            if (PanelMapping.Locate2d(section.Panel, p) == null && YarnPath.NearestOnOutline(section.Panel, p).Distance > YarnPlacement.SeamTolerance)
                return p;
        return null;
    }

    // Where a wire section goes into a keep-out region of its panel, or null (Junke, 2026-11-10). A routed wire goes
    // round the regions; a wire edited by hand, or routed before a region was drawn, can cross one.
    public static Point2? InKeepOut(WireSection section) =>
        section.Panel.KeepOut.Count > 0 && section.Points.FindIndex(section.Panel.InKeepOut) is int i && i >= 0 ? section.Points[i] : null;

    // The wires of a chain (DESIGN.md M7 step 3): wire i joins yarn chain[i] to yarn chain[i + 1], or is null if Route
    // finds no way. The order of the yarns is the chain's. Which ends are joined is chosen here: both ends of the next
    // yarn are tried, and both ends of the microcontroller yarn for the first wire, and the wire that counts shortest is
    // kept, with SeamCrossingCost for each seam it crosses (Junke, 2026-10-15). The ends the chain chose by straight
    // distance can need a long way round, now that a wire leaves an end along the yarn. The next wire leaves from the
    // other end of that yarn, or from either end if no wire reached it. Wires may cross each other (Junke, 2026-10-22), so
    // a wire is not an obstacle for the ones after it.
    // `kept`, if given, has for wire i a wire edited by hand that stays as it is, or null (Junke, 2026-10-28). The next
    // wire then leaves from the other end of the yarn the kept wire reaches.
    public static List<List<WireSection>?> RouteChain(IReadOnlyList<Panel> panels, IReadOnlyList<Seam> seams, IReadOnlyList<Obstacle> obstacles,
        IReadOnlyList<(Terminal Start, Terminal End)> yarns, IReadOnlyList<ChainLink> chain, IReadOnlyList<List<WireSection>?>? kept = null)
    {
        var wires = new List<List<WireSection>?>();
        List<Terminal> leaving = new() { yarns[chain[0].Yarn].Start, yarns[chain[0].Yarn].End };
        static double Cost(List<WireSection> wire) => wire.Sum(section => YarnPath.Length(section.Points)) + (wire.Count - 1) * SeamCrossingCost;
        for (int i = 1; i < chain.Count; i++)
        {
            (Terminal Start, Terminal End) next = yarns[chain[i].Yarn];
            if (kept?[i - 1] is { } keep)
            {
                WireSection last = keep[^1];
                bool atStart = next.Start.Panel.Id == last.Panel.Id && Distance(next.Start.Point, last.Points[^1]) <= YarnPlacement.SeamTolerance;
                wires.Add(keep);
                leaving = new List<Terminal> { atStart ? next.End : next.Start };
                continue;
            }
            List<WireSection>? best = null;
            Terminal other = default;
            foreach (Terminal from in leaving)
                foreach (bool reversed in new[] { false, true })
                    if (Route(panels, seams, obstacles, from, In(next, reversed)) is { } wire && (best == null || Cost(wire) < Cost(best)))
                        (best, other) = (wire, Out(next, reversed));
            wires.Add(best);
            leaving = best == null ? new List<Terminal> { next.Start, next.End } : new List<Terminal> { other };
        }
        return wires;
    }

    // The path of a wire from terminal `from` to terminal `to` (DESIGN.md M7 step 2), or null if there is none. The wire
    // runs on the panels' 2D meshes and goes from panel to panel only across `seams`. It stays out of the panels' keep-out
    // regions (Panel.KeepOut), also near its terminals. It keeps each obstacle's clearance,
    // and EdgeClearance from every panel edge that is not a side of one of those seams. Within TerminalReach of its own
    // terminals, it may come closer to the edges and to the obstacles those terminals lie on: their yarns. Other yarns
    // and other wires still count there, so a wire does not cross an earlier one near its terminal. There it must also
    // stay within TerminalSpread degrees of the terminal's Outward direction, so it leaves and meets each yarn along it.
    // Crossing a seam costs SeamCrossingCost. The path is found with A* on a grid of GridStep mm over every panel,
    // where points on the two sides of a seam are joined if the seam sews them together. A* is led by the straight 3D
    // distance to `to`, divided by 1.5 so that it stays below the length on fabric stretched by up to 50 percent. Then
    // each section is shortened: a point is left out where the straight line past it keeps the clearances. Last, each
    // section becomes the smooth curve through the points that are left (centripetal Catmull-Rom, as a yarn), so the wire
    // has no sharp turns (Junke, 2026-10-22). At a turn the curve passes through the point of the turn and swings a
    // little to its outer side, away from what the wire turns round. Where the curve between two of the points does not
    // keep the clearances, the point A* found halfway between them is added, and the curve is made again. If that does
    // not help, the section stays the shortened polyline. Arcs at the turns were tried first, the same day: they cut the
    // turn on its inner side, where there was no room, so most turns got arcs of 1 to 3 mm. Where a wire goes from panel
    // to panel, at a seam, it may still turn. At a terminal it does not: there the curve starts along the yarn and bends
    // away (Curve, with the terminal's Outward direction).
    public static List<WireSection>? Route(IReadOnlyList<Panel> panels, IReadOnlyList<Seam> seams, IReadOnlyList<Obstacle> obstacles, Terminal from, Terminal to)
    {
        // The obstacles a terminal lies on are the wire's own, and so are all yarns and jumpers of a yarn group one of them
        // belongs to: a group's terminal lies among its yarns, a few mm apart (DESIGN.md, yarn groups).
        static bool Holds(Obstacle obstacle, Terminal terminal) =>
            terminal.Panel.Id == obstacle.Panel.Id && SeamMapping.Project(obstacle.Line, terminal.Point).Distance <= YarnPlacement.SeamTolerance;
        HashSet<string> ownGroups = obstacles.Where(o => o.Group != null && (Holds(o, from) || Holds(o, to))).Select(o => o.Group!).ToHashSet();

        // The lines of each panel: the edges a wire keeps away from, the seam sides it may cross, and the obstacles.
        var blockers = new Dictionary<string, Blockers>();
        foreach (Panel panel in panels)
        {
            List<Point2[]> sewn = seams.SelectMany(s => new[] { s.A, s.B }).Where(side => side.PanelId == panel.Id).Select(side => side.Curve).ToList();
            var lines = new List<(Point2 A, Point2 B, double Clearance, LineKind Kind)>();
            foreach ((int ia, int ib) in YarnPath.BoundaryEdges(panel))
            {
                Point2 a = panel.Vertices2d[ia], b = panel.Vertices2d[ib];
                if (!sewn.Any(curve => SeamMapping.Project(curve, Lerp(a, b, 0.5)).Distance <= YarnPlacement.SeamTolerance))
                    lines.Add((a, b, EdgeClearance, LineKind.Edge));
            }
            foreach (Point2[] curve in sewn)
                for (int i = 0; i + 1 < curve.Length; i++)
                    lines.Add((curve[i], curve[i + 1], YarnPlacement.SeamTolerance, LineKind.Sewn));
            foreach (Obstacle obstacle in obstacles.Where(o => o.Panel.Id == panel.Id))
            {
                LineKind kind = Holds(obstacle, from) || Holds(obstacle, to) || (obstacle.Group != null && ownGroups.Contains(obstacle.Group)) ? LineKind.Own : LineKind.Other;
                for (int i = 0; i + 1 < obstacle.Line.Count; i++)
                    lines.Add((obstacle.Line[i], obstacle.Line[i + 1], obstacle.Clearance, kind));
            }
            blockers[panel.Id] = new Blockers(panel, lines);
        }

        // A point is free if it is on the panel, or within SeamTolerance of a seam the wire may cross, and keeps the
        // clearances. Near the terminals the edges and the terminals' own yarns do not count, but the point must lie
        // ahead of the terminal.
        double spread = Math.Cos(TerminalSpread * Math.PI / 180);
        bool Free(Panel panel, Point2 p)
        {
            bool nearFrom = panel.Id == from.Panel.Id && Distance(p, from.Point) < TerminalReach;
            bool nearTo = panel.Id == to.Panel.Id && Distance(p, to.Point) < TerminalReach;
            static bool Ahead(Terminal terminal, Point2 q, double spread)
            {
                double dx = q.X - terminal.Point.X, dy = q.Y - terminal.Point.Y, length = Math.Sqrt(dx * dx + dy * dy);
                return length < 1e-9 || (dx * terminal.Outward.X + dy * terminal.Outward.Y) / length >= spread;
            }
            if ((nearFrom && !Ahead(from, p, spread)) || (nearTo && !Ahead(to, p, spread)))
                return false;
            // A wire goes round the keep-out regions the user drew (Junke, 2026-11-10).
            if (panel.KeepOut.Count > 0 && panel.InKeepOut(p))
                return false;
            bool near = nearFrom || nearTo;
            bool inside = PanelMapping.Locate2d(panel, p) != null;
            foreach ((Point2 a, Point2 b, double clearance, LineKind kind) in blockers[panel.Id].Near(p))
            {
                double d = YarnPath.DistanceToSegment(p, a, b);
                if (kind == LineKind.Sewn)
                    inside |= d <= clearance;
                else if ((kind == LineKind.Other || !near) && d < clearance)
                    return false;
            }
            return inside;
        }
        bool LineFree(Panel panel, Point2 a, Point2 b)
        {
            int steps = Math.Max(1, (int)Math.Ceiling(Distance(a, b) / CheckStep));
            for (int k = 1; k < steps; k++)
                if (!Free(panel, Lerp(a, b, (double)k / steps)))
                    return false;
            return true;
        }

        // The nodes: grid points on every panel, pairs of points sewn together on the two sides of every seam, and the
        // two terminals. Grid neighbours are found from the grid; every other edge of the graph is listed in `links`.
        var nodes = new List<(Panel Panel, Point2 Point, int Grid, int I, int J)>();
        var links = new List<List<(int Node, double Cost)>>();
        var grids = new List<(double MinX, double MinY, int Columns, int Rows, int[] Index)>();
        var gridOf = new Dictionary<string, int>();
        int AddNode(Panel panel, Point2 p, int grid = -1, int i = 0, int j = 0)
        {
            nodes.Add((panel, p, grid, i, j));
            links.Add(new List<(int, double)>());
            return nodes.Count - 1;
        }
        void Link(int a, int b, double cost)
        {
            links[a].Add((b, cost));
            links[b].Add((a, cost));
        }
        foreach (Panel panel in panels)
        {
            double minX = panel.Vertices2d.Min(v => v.X), minY = panel.Vertices2d.Min(v => v.Y);
            int columns = (int)((panel.Vertices2d.Max(v => v.X) - minX) / GridStep) + 1, rows = (int)((panel.Vertices2d.Max(v => v.Y) - minY) / GridStep) + 1;
            var index = new int[columns * rows];
            for (int j = 0; j < rows; j++)
                for (int i = 0; i < columns; i++)
                {
                    var p = new Point2(minX + i * GridStep, minY + j * GridStep);
                    index[j * columns + i] = PanelMapping.Locate2d(panel, p) != null ? AddNode(panel, p, grids.Count, i, j) : -1;
                }
            gridOf[panel.Id] = grids.Count;
            grids.Add((minX, minY, columns, rows, index));
        }
        // For each grid point: 0 not checked yet, 1 free, -1 not free.
        var gridFree = new sbyte[nodes.Count];
        bool NodeFree(int n)
        {
            if (gridFree[n] == 0)
                gridFree[n] = Free(nodes[n].Panel, nodes[n].Point) ? (sbyte)1 : (sbyte)-1;
            return gridFree[n] == 1;
        }
        // Joins node n, which is not a grid point, to the free grid points of its panel within `reach` that it can see.
        void LinkToGrid(int n, double reach)
        {
            (Panel panel, Point2 p, int _, int _, int _) = nodes[n];
            (double minX, double minY, int columns, int rows, int[] index) = grids[gridOf[panel.Id]];
            int range = (int)Math.Ceiling(reach / GridStep);
            int ci = (int)Math.Round((p.X - minX) / GridStep), cj = (int)Math.Round((p.Y - minY) / GridStep);
            for (int j = Math.Max(0, cj - range); j <= Math.Min(rows - 1, cj + range); j++)
                for (int i = Math.Max(0, ci - range); i <= Math.Min(columns - 1, ci + range); i++)
                {
                    int m = index[j * columns + i];
                    if (m >= 0 && Distance(p, nodes[m].Point) <= reach && NodeFree(m) && LineFree(panel, p, nodes[m].Point))
                        Link(n, m, Distance(p, nodes[m].Point));
                }
        }
        foreach (Seam seam in seams)
        {
            Panel a = panels.First(p => p.Id == seam.A.PanelId), b = panels.First(p => p.Id == seam.B.PanelId);
            double length = YarnPath.Length(seam.A.Curve);
            int count = Math.Max(2, (int)(length / GridStep));
            for (int k = 1; k < count; k++)
            {
                Point2 onA = YarnPath.Slice(seam.A.Curve, 0, length * k / count)[^1], onB = SeamMapping.Across(seam.A, seam.B, onA);
                if (!Free(a, onA) || !Free(b, onB))
                    continue;
                int na = AddNode(a, onA), nb = AddNode(b, onB);
                Link(na, nb, SeamCrossingCost);
                LinkToGrid(na, 1.5 * GridStep);
                LinkToGrid(nb, 1.5 * GridStep);
            }
        }
        int start = AddNode(from.Panel, from.Point), goal = AddNode(to.Panel, to.Point);
        LinkToGrid(start, 2 * GridStep);
        LinkToGrid(goal, 2 * GridStep);

        var cost = Enumerable.Repeat(double.PositiveInfinity, nodes.Count).ToArray();
        var previous = Enumerable.Repeat(-1, nodes.Count).ToArray();
        var done = new bool[nodes.Count];
        var at3d = new Point3?[nodes.Count];
        double Estimate(int n)
        {
            at3d[n] ??= PanelMapping.To3d(nodes[n].Panel, PanelMapping.Closest2d(nodes[n].Panel, nodes[n].Point));
            Point3 p = at3d[n]!.Value, q = to.Point3d;
            return Math.Sqrt(Math.Pow(p.X - q.X, 2) + Math.Pow(p.Y - q.Y, 2) + Math.Pow(p.Z - q.Z, 2)) / 1.5;
        }
        IEnumerable<(int Node, double Cost)> Neighbours(int n)
        {
            foreach ((int, double) link in links[n])
                yield return link;
            (Panel panel, Point2 p, int grid, int i, int j) = nodes[n];
            if (grid < 0)
                yield break;
            (double _, double _, int columns, int rows, int[] index) = grids[grid];
            for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                {
                    int ni = i + di, nj = j + dj;
                    if ((di == 0 && dj == 0) || ni < 0 || nj < 0 || ni >= columns || nj >= rows)
                        continue;
                    int m = index[nj * columns + ni];
                    if (m >= 0 && NodeFree(m) && LineFree(panel, p, nodes[m].Point))
                        yield return (m, Distance(p, nodes[m].Point));
                }
        }
        var open = new PriorityQueue<int, double>();
        cost[start] = 0;
        open.Enqueue(start, Estimate(start));
        while (open.TryDequeue(out int n, out double _))
        {
            if (done[n])
                continue;
            done[n] = true;
            if (n == goal)
                break;
            foreach ((int m, double c) in Neighbours(n))
                if (!done[m] && cost[n] + c < cost[m])
                {
                    cost[m] = cost[n] + c;
                    previous[m] = n;
                    open.Enqueue(m, cost[m] + Estimate(m));
                }
        }
        if (previous[goal] < 0)
            return null;

        var path = new List<int>();
        for (int n = goal; n >= 0; n = previous[n])
            path.Add(n);
        path.Reverse();
        var sections = new List<WireSection>();
        foreach (int n in path)
            if (sections.Count > 0 && sections[^1].Panel.Id == nodes[n].Panel.Id)
                sections[^1].Points.Add(nodes[n].Point);
            else
                sections.Add(new WireSection(nodes[n].Panel, new List<Point2> { nodes[n].Point }));
        return sections.Select((section, s) =>
        {
            var kept = new List<int> { 0 };
            for (int i = 0; i < section.Points.Count - 1;)
            {
                int j = section.Points.Count - 1;
                while (j > i + 1 && !LineFree(section.Panel, section.Points[i], section.Points[j]))
                    j--;
                kept.Add(j);
                i = j;
            }
            // The first section starts at a yarn's end and the last one ends at one: the wire bends away from the yarn.
            (List<Point2> curve, List<Point2> turns) = Smooth(section.Panel, section.Points, kept, s == 0 ? from.Outward : null, s == sections.Count - 1 ? to.Outward : null);
            return section with { Points = curve, Controls = Spaced(curve, turns) };
        }).ToList();

        // The control points of a section (M7 step 4, Junke, 2026-10-28): the turns of its path, and between two turns
        // further apart than YarnPath.ControlSpacing, points spread evenly along the curve. They lie on the curve.
        static List<Point2> Spaced(List<Point2> curve, List<Point2> turns)
        {
            double total = YarnPath.Length(curve);
            List<double> at = turns.Select(t => SeamMapping.Project(curve, t).Fraction * total).ToList();
            var controls = new List<Point2> { turns[0] };
            for (int k = 0; k + 1 < turns.Count; k++)
            {
                int pieces = Math.Max(1, (int)Math.Ceiling((at[k + 1] - at[k]) / YarnPath.ControlSpacing));
                for (int m = 1; m < pieces; m++)
                    controls.Add(YarnPath.Slice(curve, 0, at[k] + (at[k + 1] - at[k]) * m / pieces)[^1]);
                controls.Add(turns[k + 1]);
            }
            return controls;
        }

        // The smooth curve through points[i] for i in `kept`, or through more of the points where it must be, or the
        // shortened polyline; and the points it was made through.
        (List<Point2> Curve, List<Point2> Through) Smooth(Panel panel, List<Point2> points, List<int> kept, Point2? leave, Point2? arrive)
        {
            List<int> through = kept.ToList();
            while (true)
            {
                List<Point2> controls = through.Select(i => points[i]).ToList();
                // Its ends are exactly the section's ends, terminals or seam points, not a rounding away from them.
                List<Point2> curve = Curve(controls, leave, arrive);
                // Where each control point is on the curve: the curve passes through all of them, in order.
                var at = new List<int>();
                int sample = 0;
                foreach (Point2 c in controls)
                {
                    while (sample < curve.Count - 1 && Distance(curve[sample], c) > 1e-9)
                        sample++;
                    at.Add(sample);
                }
                int bad = Enumerable.Range(0, controls.Count - 1)
                    .FirstOrDefault(k => Enumerable.Range(at[k], at[k + 1] - at[k]).Any(m => !LineFree(panel, curve[m], curve[m + 1])), -1);
                if (bad < 0)
                    return (curve, controls);
                if (through[bad + 1] - through[bad] < 2)
                {
                    List<Point2> polyline = kept.Select(i => points[i]).ToList();
                    return (polyline, polyline);
                }
                through.Insert(bad + 1, (through[bad] + through[bad + 1]) / 2);
            }
        }
    }

    static double Distance(Point2 a, Point2 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    static Point2 Lerp(Point2 a, Point2 b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    // The lines of a panel filed by square cells of Cell mm, each line in every cell within its clearance, so a point is
    // checked against the lines near it only. Routing checks hundreds of thousands of points.
    sealed class Blockers
    {
        const double Cell = 10;
        readonly double minX, minY;
        readonly int columns, rows;
        readonly List<(Point2 A, Point2 B, double Clearance, LineKind Kind)>[] cells;

        public Blockers(Panel panel, List<(Point2 A, Point2 B, double Clearance, LineKind Kind)> lines)
        {
            double reach = lines.Count == 0 ? 0 : lines.Max(l => l.Clearance);
            minX = panel.Vertices2d.Min(v => v.X) - reach - Cell;
            minY = panel.Vertices2d.Min(v => v.Y) - reach - Cell;
            columns = (int)((panel.Vertices2d.Max(v => v.X) + reach + Cell - minX) / Cell) + 1;
            rows = (int)((panel.Vertices2d.Max(v => v.Y) + reach + Cell - minY) / Cell) + 1;
            cells = new List<(Point2, Point2, double, LineKind)>[columns * rows];
            for (int c = 0; c < cells.Length; c++)
                cells[c] = new List<(Point2, Point2, double, LineKind)>();
            foreach (var line in lines)
            {
                int x0 = Column(Math.Min(line.A.X, line.B.X) - line.Clearance), x1 = Column(Math.Max(line.A.X, line.B.X) + line.Clearance);
                int y0 = Row(Math.Min(line.A.Y, line.B.Y) - line.Clearance), y1 = Row(Math.Max(line.A.Y, line.B.Y) + line.Clearance);
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                        cells[y * columns + x].Add(line);
            }
        }

        int Column(double x) => Math.Clamp((int)Math.Floor((x - minX) / Cell), 0, columns - 1);

        int Row(double y) => Math.Clamp((int)Math.Floor((y - minY) / Cell), 0, rows - 1);

        // The lines that can be within their clearance of p. A point beyond the panel's box is checked against the lines
        // of the cell at the border, which is enough: such a point is not on the panel anyway.
        public List<(Point2 A, Point2 B, double Clearance, LineKind Kind)> Near(Point2 p) => cells[Row(p.Y) * columns + Column(p.X)];
    }
}

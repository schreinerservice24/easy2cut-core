using System;
using System.Collections.Generic;

namespace easy2cut.Nesting.Engine
{
    internal readonly struct Placed
    {
        public Placed(Orientation o, double x, double y)
        {
            O = o;
            X = x;
            Y = y;
        }

        public Orientation O { get; }
        public double X { get; }
        public double Y { get; }
    }

    /// <summary>Distance measurement on the true (polygonized) contours, independent of the no-fit polygons.</summary>
    internal static class GapCheck
    {
        private static bool InMaterial(Orientation o, double x, double y)
        {
            if (!Geo.PointInRing(o.Rings[0], x, y))
                return false;
            for (int i = 1; i < o.Rings.Length; i++)
                if (Geo.PointInRing(o.Rings[i], x, y))
                    return false;
            return true;
        }

        /// <summary>Smallest distance between two placed parts (0 if they overlap); stops as soon as it falls below stop.</summary>
        public static double PartDist(Orientation oa, double ax, double ay, Orientation ob, double bx, double by, double limit, double stop)
        {
            double dx = bx - ax, dy = by - ay, best = limit;
            for (int i = 0; i < oa.Rings.Length; i++)
            {
                var A = oa.Rings[i];
                var abb = oa.RingBoxes[i];
                for (int j = 0; j < ob.Rings.Length; j++)
                {
                    var B = ob.Rings[j];
                    var q = ob.RingBoxes[j];
                    var bb = new Box(q.MinX + dx, q.MinY + dy, q.MaxX + dx, q.MaxY + dy);
                    if (Geo.BoxGap(abb, bb) >= best)
                        continue;
                    for (int p = 0; p < A.Length; p++)
                    {
                        Pt a1 = A[p], a2 = A[(p + 1) % A.Length];
                        var sb = new Box(Math.Min(a1.X, a2.X), Math.Min(a1.Y, a2.Y), Math.Max(a1.X, a2.X), Math.Max(a1.Y, a2.Y));
                        if (Geo.BoxGap(sb, bb) >= best)
                            continue;
                        for (int k = 0; k < B.Length; k++)
                        {
                            Pt b1 = new Pt(B[k].X + dx, B[k].Y + dy), b2 = new Pt(B[(k + 1) % B.Length].X + dx, B[(k + 1) % B.Length].Y + dy);
                            if (Math.Max(Math.Min(b1.X, b2.X) - sb.MaxX, sb.MinX - Math.Max(b1.X, b2.X)) >= best)
                                continue;
                            if (Math.Max(Math.Min(b1.Y, b2.Y) - sb.MaxY, sb.MinY - Math.Max(b1.Y, b2.Y)) >= best)
                                continue;
                            double d = Geo.SegDist(a1, a2, b1, b2);
                            if (d < best)
                            {
                                best = d;
                                if (best < stop)
                                    return best;
                            }
                        }
                    }
                }
            }
            Pt pb = ob.Rings[0][0], pa = oa.Rings[0][0];
            if (InMaterial(oa, pb.X + dx, pb.Y + dy) || InMaterial(ob, pa.X - dx, pa.Y - dy))
                return 0;
            return best;
        }

        public static bool GuardOk(NestContext ctx, List<Placed> placed, Orientation ob, double x, double y)
        {
            double lim = ctx.Gap - 1e-3;
            var bb = new Box(x, y, x + ob.W, y + ob.H);
            foreach (var pl in placed)
            {
                if (Geo.BoxGap(bb, new Box(pl.X, pl.Y, pl.X + pl.O.W, pl.Y + pl.O.H)) >= lim)
                    continue;
                if (PartDist(pl.O, pl.X, pl.Y, ob, x, y, lim, lim) < lim)
                    return false;
            }
            return true;
        }

        public static NestValidation Validate(NestContext ctx, List<List<Placed>> sheets)
        {
            double minGap = double.PositiveInfinity, minEdge = double.PositiveInfinity;
            int errors = 0;
            foreach (var sheet in sheets)
            {
                foreach (var p in sheet)
                    foreach (var q in p.O.Rings[0])
                    {
                        double e = Math.Min(Math.Min(q.X + p.X, q.Y + p.Y), Math.Min(ctx.W - q.X - p.X, ctx.H - q.Y - p.Y));
                        if (e < minEdge)
                            minEdge = e;
                    }
                for (int i = 0; i < sheet.Count; i++)
                    for (int j = i + 1; j < sheet.Count; j++)
                    {
                        Placed a = sheet[i], b = sheet[j];
                        if (Geo.BoxGap(new Box(a.X, a.Y, a.X + a.O.W, a.Y + a.O.H), new Box(b.X, b.Y, b.X + b.O.W, b.Y + b.O.H)) > 3 * ctx.Gap)
                            continue;
                        double d = PartDist(a.O, a.X, a.Y, b.O, b.X, b.Y, 3 * ctx.Gap, -1);
                        if (d < minGap)
                            minGap = d;
                        if (d < ctx.Gap - 1e-3)
                            errors++;
                    }
            }
            if (minEdge < ctx.Margin - 1e-3 && !double.IsInfinity(minEdge))
                errors++;
            return new NestValidation { Errors = errors, MinGap = minGap, MinEdge = minEdge };
        }
    }
}

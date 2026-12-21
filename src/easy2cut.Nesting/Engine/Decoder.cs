using System;
using System.Collections.Generic;
using System.Linq;

namespace easy2cut.Nesting.Engine
{
    /// <summary>Placement of a part and evaluation of an order. A decoder belongs to exactly one search run.</summary>
    internal sealed class Decoder
    {
        /// <summary>Maximum number of candidates per orientation; follows from the sort key.</summary>
        private const int MaxCandidates = 131072;

        /// <summary>Weight of the height in the position score (left takes precedence over bottom).</summary>
        private const double WeightY = 0.15;

        private readonly NestContext _ctx;

        public Decoder(NestContext ctx)
        {
            _ctx = ctx;
        }

        /// <summary>Entry of the order: part type and angle offset (degrees below 90) with which the part is placed.</summary>
        public static int Encode(int type, int angleOffset) => type | (angleOffset << 16);

        public static int TypeOf(int code) => code & 0xFFFF;

        public static int OffsetOf(int code) => code >> 16;

        private sealed class NfpAt
        {
            public NoFitField N;
            public double[] M, Mi;
            public double Cx, Cy, Bx, By;
        }

        private readonly struct Best
        {
            public Best(Orientation o, double x, double y, double s)
            {
                O = o;
                X = x;
                Y = y;
                S = s;
            }

            public Orientation O { get; }
            public double X { get; }
            public double Y { get; }
            public double S { get; }
        }

        internal sealed class Snapshot
        {
            public int PlacedCount;
            public double Area;
            public int RestCount;
            public int[] Failed;
        }

        internal sealed class Result
        {
            public int[] Order;
            public double Fitness;
            public double LastLength;
            public List<int> Unplaced;
            public List<Snapshot> Snaps;
            public List<Placed> FirstSheet;
            public List<int> FirstRest;
            public List<List<Placed>> Sheets;
        }

        /// <summary>The blocker of the last query moves to the front: neighbouring candidates usually fail on the same part.</summary>
        private static bool FeasibleAt(List<NfpAt> ns, double x, double y)
        {
            for (int k = 0; k < ns.Count; k++)
            {
                var e = ns[k];
                double u = x - e.Bx, v = y - e.By;
                if (e.N.Inside(e.Mi[0] * u + e.Mi[1] * v + e.Cx, e.Mi[2] * u + e.Mi[3] * v + e.Cy))
                {
                    if (k > 0)
                    {
                        ns.RemoveAt(k);
                        ns.Insert(0, e);
                    }
                    return false;
                }
            }
            return true;
        }

        /// <summary>Does the ray hit the rectangle within (0, tmax)?</summary>
        private static bool SlabHit(double x0, double y0, double x1, double y1, double qx, double qy, double dx, double dy, double tmax)
        {
            double lo = 0, hi = tmax;
            if (dx == 0)
            {
                if (qx <= x0 || qx >= x1)
                    return false;
            }
            else
            {
                double a = (x0 - qx) / dx, b = (x1 - qx) / dx;
                if (a > b)
                {
                    double t = a;
                    a = b;
                    b = t;
                }
                if (a > lo) lo = a;
                if (b < hi) hi = b;
            }
            if (dy == 0)
            {
                if (qy <= y0 || qy >= y1)
                    return false;
            }
            else
            {
                double a = (y0 - qy) / dy, b = (y1 - qy) / dy;
                if (a > b)
                {
                    double t = a;
                    a = b;
                    b = t;
                }
                if (a > lo) lo = a;
                if (b < hi) hi = b;
            }
            return lo < hi;
        }

        private static double RayLimit(List<NfpAt> ns, double x, double y, double dx, double dy, double tmax)
        {
            double t = tmax;
            foreach (var e in ns)
            {
                var n = e.N;
                double u = x - e.Bx, v = y - e.By;
                double qx = e.Mi[0] * u + e.Mi[1] * v + e.Cx, qy = e.Mi[2] * u + e.Mi[3] * v + e.Cy;
                double rx = e.Mi[0] * dx + e.Mi[1] * dy, ry = e.Mi[2] * dx + e.Mi[3] * dy;
                if (!SlabHit(n.MinX, n.MinY, n.MaxX, n.MaxY, qx, qy, rx, ry, t))
                    continue;
                foreach (var pc in n.Pieces)
                {
                    if (!SlabHit(pc.MinX, pc.MinY, pc.MaxX, pc.MaxY, qx, qy, rx, ry, t))
                        continue;
                    double te = pc.RayEntry(qx, qy, rx, ry);
                    if (te < t)
                        t = te;
                }
            }
            return Math.Max(0, t);
        }

        private static void Slide(List<NfpAt> ns, ref double x, ref double y, double x0, double y0)
        {
            for (int it = 0; it < 10; it++)
            {
                bool moved = false;
                double t = RayLimit(ns, x, y, 0, -1, y - y0);
                if (t > 1e-4)
                {
                    y -= t;
                    moved = true;
                }
                t = RayLimit(ns, x, y, -1, 0, x - x0);
                if (t > 1e-4)
                {
                    x -= t;
                    moved = true;
                }
                if (!moved)
                    break;
            }
        }

        /// <summary>Candidates of a no-fit polygon: contact points and intersections with the borders of the feasible region.</summary>
        private static void AddCandidates(NfpAt e, double x0, double x1, double y0, double y1, Action<double, double> add)
        {
            var n = e.N;
            double[] m = e.M, mi = e.Mi, c = n.Candidates;
            for (int k = 0; k < c.Length; k += 2)
            {
                double u = c[k] - e.Cx, v = c[k + 1] - e.Cy;
                add(m[0] * u + m[1] * v + e.Bx, m[2] * u + m[3] * v + e.By);
            }

            // border lines in the reference frame of the no-fit polygon: point q0 and direction w
            void Line(double px, double py, double wx, double wy, bool fixX, double val)
            {
                double ux = px - e.Bx, uy = py - e.By;
                double q0x = mi[0] * ux + mi[1] * uy + e.Cx, q0y = mi[2] * ux + mi[3] * uy + e.Cy;
                double Side(double x, double y) => (x - q0x) * wy - (y - q0y) * wx;
                int s1 = Math.Sign(Side(n.MinX, n.MinY)), s2 = Math.Sign(Side(n.MaxX, n.MaxY)), s3 = Math.Sign(Side(n.MinX, n.MaxY)), s4 = Math.Sign(Side(n.MaxX, n.MinY));
                if (s1 == s2 && s3 == s4 && s1 == s3)
                    return;
                foreach (var pc in n.Pieces)
                {
                    double a1 = Side(pc.MinX, pc.MinY), a2 = Side(pc.MaxX, pc.MaxY), a3 = Side(pc.MinX, pc.MaxY), a4 = Side(pc.MaxX, pc.MinY);
                    if ((a1 > 0 && a2 > 0 && a3 > 0 && a4 > 0) || (a1 < 0 && a2 < 0 && a3 < 0 && a4 < 0))
                        continue;
                    for (int k = 0; k < pc.N; k++)
                    {
                        int k2 = (k + 1) % pc.N;
                        double ax = pc.Ax[k], ay = pc.Ay[k], ex = pc.Ax[k2] - ax, ey = pc.Ay[k2] - ay;
                        double den = ex * wy - ey * wx;
                        if (Math.Abs(den) < 1e-12)
                            continue;
                        double s = ((q0x - ax) * wy - (q0y - ay) * wx) / den;
                        if (s < 0 || s > 1)
                            continue;
                        double u = ax + s * ex - e.Cx, v = ay + s * ey - e.Cy;
                        double x = m[0] * u + m[1] * v + e.Bx, y = m[2] * u + m[3] * v + e.By;
                        add(fixX ? val : x, fixX ? y : val);
                    }
                }
            }

            Line(x0, 0, mi[1], mi[3], true, x0);
            Line(x1, 0, mi[1], mi[3], true, x1);
            Line(0, y0, mi[0], mi[2], false, y0);
            Line(0, y1, mi[0], mi[2], false, y1);
        }

        private bool PlaceBest(List<Placed> placed, int t, int angleOffset, out Best result)
        {
            var ctx = _ctx;
            bool has = false;
            Best best = default;
            foreach (var ob in ctx.Types[t].OrientsFor(angleOffset))
            {
                double x0 = ctx.MarginOf(ob), y0 = x0, x1 = ctx.W - x0 - ob.W, y1 = ctx.H - x0 - ob.H;
                if (x1 < x0 - 1e-9 || y1 < y0 - 1e-9)
                    continue;
                double off = ob.W + WeightY * ob.H;
                if (has && x0 + WeightY * y0 + off >= best.S)
                    continue;

                var ns = new List<NfpAt>(placed.Count);
                foreach (var pl in placed)
                {
                    var e = ctx.GetRelation(pl.O, ob);
                    ns.Add(new NfpAt { N = e.Field, M = e.M, Mi = e.Mi, Cx = e.Cx, Cy = e.Cy, Bx = pl.X + e.Dx, By = pl.Y + e.Dy });
                }

                var cx = new List<double>();
                var cy = new List<double>();
                void Add(double x, double y)
                {
                    if (x < x0 - 1e-6 || x > x1 + 1e-6 || y < y0 - 1e-6 || y > y1 + 1e-6)
                        return;
                    cx.Add(x < x0 ? x0 : x > x1 ? x1 : x);
                    cy.Add(y < y0 ? y0 : y > y1 ? y1 : y);
                }
                Add(x0, y0);
                Add(x0, y1);
                Add(x1, y0);
                Add(x1, y1);
                foreach (var e in ns)
                    AddCandidates(e, x0, x1, y0, y1, Add);

                // sort by position: score (to 1/1000 mm) and index packed into one number
                int n = Math.Min(cx.Count, MaxCandidates);
                var sc = new double[n];
                var key = new double[n];
                for (int i = 0; i < n; i++)
                {
                    sc[i] = cx[i] + WeightY * cy[i];
                    key[i] = Math.Floor(sc[i] * 1000 + 0.5) * MaxCandidates + i;
                }
                Array.Sort(key);

                int found = 0;
                for (int q = 0; q < n; q++)
                {
                    int i = (int)(key[q] % MaxCandidates);
                    if (has && sc[i] + off >= best.S)
                        break;
                    if (!FeasibleAt(ns, cx[i], cy[i]))
                        continue;
                    double x = cx[i], y = cy[i];
                    Slide(ns, ref x, ref y, x0, y0);
                    if (!GapCheck.GuardOk(ctx, placed, ob, x, y))
                        continue;
                    double s = x + WeightY * y + off;
                    if (!has || s < best.S)
                    {
                        best = new Best(ob, x, y, s);
                        has = true;
                    }
                    if (++found >= 5)
                        break;
                }
            }
            result = best;
            return has;
        }

        /// <summary>
        /// Processes the order: sheet by sheet, tries every part not yet placed (first fit).
        /// prev = result of an order with the same beginning: the state of the first sheet after this beginning is reused.
        /// </summary>
        public Result Decode(int[] order, Result prev = null)
        {
            var ctx = _ctx;
            var sheets = new List<List<Placed>>();
            IReadOnlyList<int> remaining = order;
            var unplaced = new List<int>();

            int k0 = 0;
            if (prev != null)
                while (k0 < order.Length && k0 < prev.Order.Length && prev.Order[k0] == order[k0])
                    k0++;

            var snaps = new List<Snapshot>();
            List<Placed> s1 = null;
            List<int> s1Rest = null;
            bool first = true;
            while (remaining.Count > 0)
            {
                var placed = new List<Placed>();
                double area = 0;
                var failed = new HashSet<int>();
                var rest = new List<int>();
                int start = 0;
                if (first && k0 > 0)
                {
                    var s = prev.Snaps[k0];
                    placed = prev.FirstSheet.GetRange(0, s.PlacedCount);
                    area = s.Area;
                    failed = new HashSet<int>(s.Failed);
                    rest = prev.FirstRest.GetRange(0, s.RestCount);
                    start = k0;
                    for (int k = 0; k <= k0; k++)
                        snaps.Add(prev.Snaps[k]);
                }
                else if (first)
                {
                    snaps.Add(new Snapshot { Failed = new int[0] });
                }

                for (int k = start; k < remaining.Count; k++)
                {
                    int code = remaining[k], t = TypeOf(code);
                    var T = ctx.Types[t];
                    if (failed.Contains(code) || area + T.Area > ctx.Usable)
                    {
                        rest.Add(code);
                    }
                    else if (PlaceBest(placed, t, OffsetOf(code), out var pl))
                    {
                        placed.Add(new Placed(pl.O, pl.X, pl.Y));
                        area += T.Area;
                    }
                    else
                    {
                        failed.Add(code);
                        rest.Add(code);
                    }
                    if (first)
                        snaps.Add(new Snapshot { PlacedCount = placed.Count, Area = area, RestCount = rest.Count, Failed = failed.ToArray() });
                }
                if (first)
                {
                    s1 = placed;
                    s1Rest = rest;
                }
                first = false;
                if (placed.Count == 0)
                {
                    unplaced = rest.Select(TypeOf).ToList();
                    break;
                }
                sheets.Add(placed);
                remaining = rest;
            }

            var last = sheets.Count > 0 ? sheets[sheets.Count - 1] : null;
            double ext = last != null ? last.Max(p => p.X + p.O.W) : 0;
            // finer distinction at equal length: area-weighted right edge of the parts on the last sheet
            double ar = 0, a = 0;
            if (last != null)
                foreach (var p in last)
                {
                    double A = ctx.Types[p.O.Type].Area;
                    ar += A * (p.X + p.O.W);
                    a += A;
                }
            double fit = unplaced.Count * 1000 + sheets.Count + ext / ctx.W + (a > 0 ? 0.2 * ar / a / ctx.W : 0);
            return new Result { Order = order, Fitness = fit, LastLength = ext, Unplaced = unplaced, Snaps = snaps, FirstSheet = s1, FirstRest = s1Rest, Sheets = sheets };
        }
    }
}

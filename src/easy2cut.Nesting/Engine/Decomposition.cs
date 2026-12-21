using System;
using System.Collections.Generic;
using System.Linq;
using easy2cut.Nesting.Resources;

namespace easy2cut.Nesting.Engine
{
    /// <summary>
    /// Decomposes a polygon with cutouts into convex pieces: connect the cutouts to the outer ring via bridges, ear clipping, then merge triangles
    /// as long as the result stays convex (Hertel-Mehlhorn).
    /// </summary>
    internal static class Decomposition
    {
        /// <param name="outer">counterclockwise</param>
        /// <param name="holes">clockwise</param>
        public static List<List<Pt>> Decompose(List<Pt> outer, List<List<Pt>> holes)
        {
            var ring = holes.Count > 0 ? BridgeHoles(outer, holes) : new List<Pt>(outer);
            return MergeConvex(ring, EarClip(ring));
        }

        /// <summary>Simplification for collision checks only: removes points whose removal enlarges the material by at most eps.</summary>
        public static List<Pt> GrowSimplify(List<Pt> r, double eps)
        {
            int n = r.Count, s = 0;
            for (int i = 0; i < n; i++)
                if (Geo.Cross(r[(i - 1 + n) % n], r[i], r[(i + 1) % n]) > 1e-9)
                {
                    s = i;
                    break;
                }
            Pt P(int k) => r[(s + k) % n];
            var o = new List<Pt> { P(0) };
            int cur = 0;
            while (cur < n)
            {
                int j = cur + 1;
                while (j + 1 <= n)
                {
                    Pt a = P(cur), b = P(j + 1);
                    double dx = b.X - a.X, dy = b.Y - a.Y, len = Geo.Hypot(dx, dy);
                    bool ok = len > 1e-9;
                    for (int k = cur + 1; k <= j && ok; k++)
                    {
                        var p = P(k);
                        double c = (dx * (p.Y - a.Y) - dy * (p.X - a.X)) / len;
                        if (c < -1e-9 || c > eps)
                            ok = false;
                    }
                    if (!ok)
                        break;
                    j++;
                }
                if (j < n)
                    o.Add(P(j));
                cur = j;
            }
            return o.Count >= 3 ? o : new List<Pt>(r);
        }

        private static bool LocallyInside(List<Pt> r, int i, Pt target)
        {
            int n = r.Count;
            Pt prev = r[(i - 1 + n) % n], v = r[i], next = r[(i + 1) % n];
            double dx = target.X - v.X, dy = target.Y - v.Y, px = prev.X - v.X, py = prev.Y - v.Y, nx = next.X - v.X, ny = next.Y - v.Y;
            double X(double ux, double uy, double wx, double wy) => ux * wy - uy * wx;
            if (Geo.Cross(prev, v, next) > 0)
                return X(nx, ny, dx, dy) > 0 && X(dx, dy, px, py) > 0;
            return !(X(px, py, dx, dy) >= 0 && X(dx, dy, nx, ny) >= 0);
        }

        private static List<Pt> BridgeHoles(List<Pt> outer, List<List<Pt>> holes)
        {
            var ring = new List<Pt>(outer);
            var hs = holes.Select(h =>
            {
                int mi = 0;
                for (int i = 1; i < h.Count; i++)
                    if (h[i].X > h[mi].X)
                        mi = i;
                return (h, mi);
            }).OrderByDescending(o => o.h[o.mi].X).ToList();

            for (int k = 0; k < hs.Count; k++)
            {
                var (h, mi) = hs[k];
                var m = h[mi];
                var rest = hs.Skip(k).Select(o => o.h).ToList();
                var r0 = ring;
                var order = Enumerable.Range(0, ring.Count).OrderBy(i => Geo.Hypot(r0[i].X - m.X, r0[i].Y - m.Y)).ToList();
                int vi = -1;
                foreach (int i in order)
                {
                    var v = ring[i];
                    if (!LocallyInside(ring, i, m) || !LocallyInside(h, mi, v))
                        continue;
                    if (!Blocked(m, v, ring) && !rest.Any(r => Blocked(m, v, r)))
                    {
                        vi = i;
                        break;
                    }
                }
                if (vi < 0)
                    throw new InvalidOperationException(Messages.DecompositionHoleNotBridged);
                var vv = ring[vi];
                var bridged = new List<Pt>(ring.Count + h.Count + 2);
                bridged.AddRange(ring.Take(vi + 1));
                bridged.AddRange(h.Skip(mi));
                bridged.AddRange(h.Take(mi));
                bridged.Add(m);
                bridged.Add(vv);
                bridged.AddRange(ring.Skip(vi + 1));
                ring = bridged;
            }
            return ring;
        }

        private static bool Blocked(Pt m, Pt v, List<Pt> r)
        {
            for (int e = 0; e < r.Count; e++)
            {
                Pt a = r[e], b = r[(e + 1) % r.Count];
                if (Geo.Same(a, m) || Geo.Same(b, m) || Geo.Same(a, v) || Geo.Same(b, v))
                    continue;
                if (Geo.SegCross(m, v, a, b))
                    return true;
            }
            return false;
        }

        private static bool InTriangle(Pt p, Pt a, Pt b, Pt c)
        {
            const double e = -1e-9;
            return Geo.Cross(a, b, p) >= e && Geo.Cross(b, c, p) >= e && Geo.Cross(c, a, p) >= e;
        }

        private static List<int[]> EarClip(List<Pt> pts)
        {
            var idx = Enumerable.Range(0, pts.Count).ToList();
            var tris = new List<int[]>();
            int k = 0, guard = 0;
            while (idx.Count > 3 && guard++ < 200000)
            {
                int len = idx.Count;
                bool found = false;
                for (int c = 0; c < len; c++)
                {
                    int kk = (k + c) % len, i0 = idx[(kk - 1 + len) % len], i1 = idx[kk], i2 = idx[(kk + 1) % len];
                    Pt a = pts[i0], b = pts[i1], d = pts[i2];
                    if (Geo.Cross(a, b, d) <= 1e-9)
                        continue;
                    bool blocked = false;
                    foreach (int m in idx)
                    {
                        if (m == i0 || m == i1 || m == i2)
                            continue;
                        var p = pts[m];
                        if (Geo.Same(p, a) || Geo.Same(p, b) || Geo.Same(p, d))
                            continue;
                        if (InTriangle(p, a, b, d))
                        {
                            blocked = true;
                            break;
                        }
                    }
                    if (blocked)
                        continue;
                    tris.Add(new[] { i0, i1, i2 });
                    idx.RemoveAt(kk);
                    k = kk % idx.Count;
                    found = true;
                    break;
                }
                if (!found) // degenerate: remove the point with the smallest area
                {
                    int bk = 0;
                    double bv = double.PositiveInfinity;
                    for (int c = 0; c < len; c++)
                    {
                        double v = Math.Abs(Geo.Cross(pts[idx[(c - 1 + len) % len]], pts[idx[c]], pts[idx[(c + 1) % len]]));
                        if (v < bv)
                        {
                            bv = v;
                            bk = c;
                        }
                    }
                    idx.RemoveAt(bk);
                    k = 0;
                }
            }
            if (idx.Count == 3 && Geo.Cross(pts[idx[0]], pts[idx[1]], pts[idx[2]]) > 1e-9)
                tris.Add(idx.ToArray());
            return tris;
        }

        private static bool IsConvex(List<Pt> pts, List<int> poly)
        {
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Pt a = pts[poly[(i - 1 + n) % n]], b = pts[poly[i]], c = pts[poly[(i + 1) % n]];
                double l1 = Geo.Hypot(b.X - a.X, b.Y - a.Y), l2 = Geo.Hypot(c.X - b.X, c.Y - b.Y);
                if (l1 < 1e-9 || l2 < 1e-9)
                    continue;
                if (((b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X)) / (l1 * l2) < -1e-9)
                    return false;
            }
            return true;
        }

        private static List<List<Pt>> MergeConvex(List<Pt> pts, List<int[]> tris)
        {
            var polys = tris.Select(t => t.ToList()).ToList();
            var alive = polys.Select(_ => true).ToArray();
            var edge = new Dictionary<long, int>();
            long Key(int a, int b) => a * 1048576L + b;
            void Register(int i)
            {
                var p = polys[i];
                for (int e = 0; e < p.Count; e++)
                    edge[Key(p[e], p[(e + 1) % p.Count])] = i;
            }
            for (int i = 0; i < polys.Count; i++)
                Register(i);

            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int i = 0; i < polys.Count; i++)
                {
                    if (!alive[i])
                        continue;
                    for (int e = 0; e < polys[i].Count; e++)
                    {
                        var p = polys[i];
                        int u = p[e], v = p[(e + 1) % p.Count];
                        if (!edge.TryGetValue(Key(v, u), out int j) || j == i || !alive[j])
                            continue;
                        var q = polys[j];
                        int qi = q.IndexOf(v);
                        if (qi < 0 || q[(qi + 1) % q.Count] != u)
                            continue;
                        int pv = (e + 1) % p.Count, qu = (qi + 1) % q.Count;
                        var a = p.Skip(pv).Concat(p.Take(pv)).ToList();
                        var b = q.Skip(qu).Concat(q.Take(qu)).ToList();
                        var merged = a.Concat(b.Skip(1).Take(b.Count - 2)).ToList();
                        if (!IsConvex(pts, merged))
                            continue;
                        polys[i] = merged;
                        alive[j] = false;
                        Register(i);
                        changed = true;
                        e = -1;
                    }
                }
            }
            return polys.Where((_, i) => alive[i])
                .Select(p => Geo.CleanRing(p.Select(i => pts[i])))
                .Where(p => p.Count >= 3 && Geo.RingArea(p) > 1e-6)
                .ToList();
        }
    }
}

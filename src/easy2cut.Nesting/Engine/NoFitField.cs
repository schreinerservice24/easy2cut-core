using System;
using System.Collections.Generic;
using System.Linq;

namespace easy2cut.Nesting.Engine
{
    /// <summary>Convex piece with vertices, normalized edge directions and bounding box.</summary>
    internal sealed class Piece
    {
        public Piece(IReadOnlyList<Pt> pts)
        {
            N = pts.Count;
            Ax = new double[N];
            Ay = new double[N];
            Ux = new double[N];
            Uy = new double[N];
            MinX = MinY = double.PositiveInfinity;
            MaxX = MaxY = double.NegativeInfinity;
            for (int i = 0; i < N; i++)
            {
                Pt a = pts[i], b = pts[(i + 1) % N];
                double len = Geo.Hypot(b.X - a.X, b.Y - a.Y);
                if (len == 0)
                    len = 1;
                Ax[i] = a.X;
                Ay[i] = a.Y;
                Ux[i] = (b.X - a.X) / len;
                Uy[i] = (b.Y - a.Y) / len;
                if (a.X < MinX) MinX = a.X;
                if (a.Y < MinY) MinY = a.Y;
                if (a.X > MaxX) MaxX = a.X;
                if (a.Y > MaxY) MaxY = a.Y;
            }
        }

        public int N { get; }
        public double[] Ax { get; }
        public double[] Ay { get; }
        public double[] Ux { get; }
        public double[] Uy { get; }
        public double MinX { get; }
        public double MinY { get; }
        public double MaxX { get; }
        public double MaxY { get; }

        public bool InsideStrict(double x, double y)
        {
            for (int k = 0; k < N; k++)
                if (Ux[k] * (y - Ay[k]) - Uy[k] * (x - Ax[k]) <= 1e-7)
                    return false;
            return true;
        }

        /// <summary>Does the convex piece o lie entirely inside this one?</summary>
        public bool Contains(Piece o)
        {
            if (o.MinX < MinX || o.MaxX > MaxX || o.MinY < MinY || o.MaxY > MaxY)
                return false;
            for (int k = 0; k < N; k++)
                for (int v = 0; v < o.N; v++)
                    if (Ux[k] * (o.Ay[v] - Ay[k]) - Uy[k] * (o.Ax[v] - Ax[k]) < -1e-9)
                        return false;
            return true;
        }

        /// <summary>Seam around every piece: otherwise the seams between two pieces are infinitely narrow "free" gaps that the search settles into.</summary>
        public const double SeamMargin = 0.05;

        /// <summary>Penetration depth including the seam, 0 outside the seam.</summary>
        public double Depth(double x, double y)
        {
            double min = double.PositiveInfinity;
            for (int k = 0; k < N; k++)
            {
                double d = Ux[k] * (y - Ay[k]) - Uy[k] * (x - Ax[k]);
                if (d <= -SeamMargin)
                    return 0;
                if (d < min)
                    min = d;
            }
            return min + SeamMargin;
        }

        /// <summary>First parameter t ≥ 0 at which the ray enters the interior; infinity if never.</summary>
        public double RayEntry(double x, double y, double dx, double dy)
        {
            double tin = double.NegativeInfinity, tout = double.PositiveInfinity;
            for (int k = 0; k < N; k++)
            {
                double nx = Uy[k], ny = -Ux[k];
                double num = nx * (x - Ax[k]) + ny * (y - Ay[k]), den = nx * dx + ny * dy;
                if (Math.Abs(den) < 1e-12)
                {
                    if (num >= -1e-7)
                        return double.PositiveInfinity;
                    continue;
                }
                double t = -num / den;
                if (den < 0)
                {
                    if (t > tin)
                        tin = t;
                }
                else if (t < tout)
                {
                    tout = t;
                }
            }
            if (tout <= 1e-7 || tin >= tout - 1e-7)
                return double.PositiveInfinity;
            return Math.Max(tin, 0);
        }
    }

    /// <summary>
    /// No-fit polygon as a union of convex pieces, with a grid for point queries. If the reference point of the new part lies in no piece, the
    /// two parts keep the required gap. Points on the boundary count as free.
    /// </summary>
    internal sealed class NoFitField
    {
        private readonly List<int>[] _cells;
        private readonly int _grid;
        private readonly double _sx, _sy;

        private NoFitField(List<Piece> pieces, int gridMax)
        {
            Pieces = pieces;
            MinX = MinY = double.PositiveInfinity;
            MaxX = MaxY = double.NegativeInfinity;
            foreach (var p in pieces)
            {
                if (p.MinX < MinX) MinX = p.MinX;
                if (p.MinY < MinY) MinY = p.MinY;
                if (p.MaxX > MaxX) MaxX = p.MaxX;
                if (p.MaxY > MaxY) MaxY = p.MaxY;
            }
            _grid = Math.Max(1, Math.Min(gridMax, (int)Math.Floor(Math.Sqrt(pieces.Count) * 2 + 0.5)));
            _sx = NonZero((MaxX - MinX) / _grid);
            _sy = NonZero((MaxY - MinY) / _grid);
            _cells = new List<int>[_grid * _grid];
            for (int i = 0; i < _cells.Length; i++)
                _cells[i] = new List<int>();
            for (int pi = 0; pi < pieces.Count; pi++)
            {
                var p = pieces[pi];
                int i0 = Math.Max(0, (int)Math.Floor((p.MinX - MinX) / _sx)), i1 = Math.Min(_grid - 1, (int)Math.Floor((p.MaxX - MinX) / _sx));
                int j0 = Math.Max(0, (int)Math.Floor((p.MinY - MinY) / _sy)), j1 = Math.Min(_grid - 1, (int)Math.Floor((p.MaxY - MinY) / _sy));
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                        _cells[j * _grid + i].Add(pi);
            }
        }

        public List<Piece> Pieces { get; }
        public double MinX { get; private set; }
        public double MinY { get; private set; }
        public double MaxX { get; private set; }
        public double MaxY { get; private set; }

        /// <summary>Contact points as X/Y pairs: vertices of the union and intersections of its boundary edges.</summary>
        public double[] Candidates { get; private set; }

        private static double NonZero(double v) => v == 0 ? 1 : v;

        public bool Inside(double x, double y)
        {
            if (x <= MinX || x >= MaxX || y <= MinY || y >= MaxY)
                return false;
            int i = Math.Min(_grid - 1, (int)Math.Floor((x - MinX) / _sx)), j = Math.Min(_grid - 1, (int)Math.Floor((y - MinY) / _sy));
            var cell = _cells[j * _grid + i];
            for (int c = 0; c < cell.Count; c++)
            {
                var p = Pieces[cell[c]];
                if (x <= p.MinX || x >= p.MaxX || y <= p.MinY || y >= p.MaxY)
                    continue;
                if (p.InsideStrict(x, y))
                    return true;
            }
            return false;
        }

        /// <summary>Penetration depth of the point: largest distance to the boundary of a piece containing it, 0 outside. Measures the overlap of two parts.</summary>
        public double Penetration(double x, double y)
        {
            const double m = Piece.SeamMargin;
            if (x <= MinX - m || x >= MaxX + m || y <= MinY - m || y >= MaxY + m)
                return 0;
            int i = Math.Max(0, Math.Min(_grid - 1, (int)Math.Floor((x - MinX) / _sx))), j = Math.Max(0, Math.Min(_grid - 1, (int)Math.Floor((y - MinY) / _sy)));
            var cell = _cells[j * _grid + i];
            double best = 0;
            for (int c = 0; c < cell.Count; c++)
            {
                var p = Pieces[cell[c]];
                if (x <= p.MinX - m || x >= p.MaxX + m || y <= p.MinY - m || y >= p.MaxY + m)
                    continue;
                double d = p.Depth(x, y);
                if (d > best)
                    best = d;
            }
            return best;
        }

        /// <summary>Drops pieces that lie entirely inside a single other piece. Exact: the union stays the same.</summary>
        private static List<Piece> DropContained(List<Piece> all)
        {
            var bySize = all.OrderBy(p => (p.MaxX - p.MinX) * (p.MaxY - p.MinY)).ToArray();
            var removed = new bool[bySize.Length];
            for (int i = 0; i < bySize.Length; i++)
                for (int j = bySize.Length - 1; j > i; j--)
                    if (!removed[j] && bySize[j].Contains(bySize[i]))
                    {
                        removed[i] = true;
                        break;
                    }
            return bySize.Where((_, i) => !removed[i]).ToList();
        }

        public static NoFitField Build(List<Piece> all)
        {
            var field = new NoFitField(DropContained(all), 32);
            field.CollectCandidates();
            return field;
        }

        private void CollectCandidates()
        {
            var seen = new HashSet<(long, long)>();
            var cand = new List<double>();
            foreach (var p in Pieces)
                for (int k = 0; k < p.N; k++)
                {
                    double x = p.Ax[k], y = p.Ay[k];
                    if (!seen.Add(((long)Math.Floor(x * 100 + 0.5), (long)Math.Floor(y * 100 + 0.5))))
                        continue;
                    if (!Inside(x, y))
                    {
                        cand.Add(x);
                        cand.Add(y);
                    }
                }

            // intersections of the boundary edges: the concave corners of the union (e.g. a position exactly inside a cutout).
            // boundary edge = piece edge whose start, midpoint or end does not lie inside another piece.
            var e = new List<double>();
            foreach (var p in Pieces)
                for (int k = 0; k < p.N; k++)
                {
                    int k2 = (k + 1) % p.N;
                    double ax = p.Ax[k], ay = p.Ay[k], bx = p.Ax[k2], by = p.Ay[k2];
                    if (!Inside(ax, ay) || !Inside(bx, by) || !Inside((ax + bx) / 2, (ay + by) / 2))
                    {
                        e.Add(ax);
                        e.Add(ay);
                        e.Add(bx);
                        e.Add(by);
                    }
                }

            int ne = e.Count / 4, g2 = Math.Max(1, Math.Min(48, (int)Math.Floor(Math.Sqrt(ne) + 0.5)));
            double ex2 = NonZero((MaxX - MinX) / g2), ey2 = NonZero((MaxY - MinY) / g2);
            var cells = new List<int>[g2 * g2];
            for (int i = 0; i < cells.Length; i++)
                cells[i] = new List<int>();
            int CellOf(double v, double lo, double s) => Math.Max(0, Math.Min(g2 - 1, (int)Math.Floor((v - lo) / s)));
            for (int n = 0; n < ne; n++)
            {
                double ax = e[4 * n], ay = e[4 * n + 1], bx = e[4 * n + 2], by = e[4 * n + 3];
                int i0 = CellOf(Math.Min(ax, bx), MinX, ex2), i1 = CellOf(Math.Max(ax, bx), MinX, ex2);
                int j0 = CellOf(Math.Min(ay, by), MinY, ey2), j1 = CellOf(Math.Max(ay, by), MinY, ey2);
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                        cells[j * g2 + i].Add(n);
            }
            for (int c = 0; c < cells.Length; c++)
            {
                var list = cells[c];
                for (int u = 0; u < list.Count; u++)
                    for (int v = u + 1; v < list.Count; v++)
                    {
                        int a = 4 * list[u], b = 4 * list[v];
                        double ax = e[a], ay = e[a + 1], exx = e[a + 2] - ax, eyy = e[a + 3] - ay;
                        double cx = e[b], cy = e[b + 1], fx = e[b + 2] - cx, fy = e[b + 3] - cy;
                        double den = exx * fy - eyy * fx;
                        if (Math.Abs(den) < 1e-12)
                            continue;
                        double t = ((cx - ax) * fy - (cy - ay) * fx) / den, s = ((cx - ax) * eyy - (cy - ay) * exx) / den;
                        if (t <= 1e-9 || t >= 1 - 1e-9 || s <= 1e-9 || s >= 1 - 1e-9)
                            continue;
                        double x = ax + t * exx, y = ay + t * eyy;
                        if (CellOf(x, MinX, ex2) + g2 * CellOf(y, MinY, ey2) != c) // each intersection only once
                            continue;
                        if (!Inside(x, y))
                        {
                            cand.Add(x);
                            cand.Add(y);
                        }
                    }
            }
            Candidates = cand.ToArray();
        }

        /// <summary>Minkowski sum of two counterclockwise convex polygons.</summary>
        public static List<Pt> Minkowski(IReadOnlyList<Pt> pIn, IReadOnlyList<Pt> qIn)
        {
            var p = StartLowest(pIn);
            var q = StartLowest(qIn);
            int n = pIn.Count, m = qIn.Count, i = 0, j = 0, guard = 0;
            var res = new List<Pt>(n + m);
            while ((i < n || j < m) && guard++ < 4 * (n + m) + 8)
            {
                res.Add(new Pt(p[i].X + q[j].X, p[i].Y + q[j].Y));
                double c = (p[i + 1].X - p[i].X) * (q[j + 1].Y - q[j].Y) - (p[i + 1].Y - p[i].Y) * (q[j + 1].X - q[j].X);
                bool moved = false;
                if (c >= 0 && i < n)
                {
                    i++;
                    moved = true;
                }
                if (c <= 0 && j < m)
                {
                    j++;
                    moved = true;
                }
                if (!moved)
                {
                    if (i < n)
                        i++;
                    else
                        j++;
                }
            }
            return res;
        }

        /// <summary>Starts at the lowest (then leftmost) point; the first two points are repeated at the end.</summary>
        private static Pt[] StartLowest(IReadOnlyList<Pt> a)
        {
            int k = 0, n = a.Count;
            for (int i = 1; i < n; i++)
                if (a[i].Y < a[k].Y || (a[i].Y == a[k].Y && a[i].X < a[k].X))
                    k = i;
            var o = new Pt[n + 2];
            for (int i = 0; i < n + 2; i++)
                o[i] = a[(k + i) % n];
            return o;
        }
    }
}

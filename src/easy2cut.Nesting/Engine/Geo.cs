using System;
using System.Collections.Generic;
using easy2cut.Contours;

namespace easy2cut.Nesting.Engine
{
    internal readonly struct Pt
    {
        public Pt(double x, double y)
        {
            X = x;
            Y = y;
        }

        public double X { get; }
        public double Y { get; }
    }

    internal readonly struct Box
    {
        public Box(double minX, double minY, double maxX, double maxY)
        {
            MinX = minX;
            MinY = minY;
            MaxX = maxX;
            MaxY = maxY;
        }

        public double MinX { get; }
        public double MinY { get; }
        public double MaxX { get; }
        public double MaxY { get; }
    }

    /// <summary>Basic functions on polygons. Rings are implicitly closed; the last point does not repeat the first.</summary>
    internal static class Geo
    {
        public const double Tau = 2 * Math.PI;

        public static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);

        public static double Cross(Pt a, Pt b, Pt c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        public static double RingArea(IReadOnlyList<Pt> r)
        {
            double s = 0;
            for (int i = 0, n = r.Count; i < n; i++)
            {
                var a = r[i];
                var b = r[(i + 1) % n];
                s += a.X * b.Y - b.X * a.Y;
            }
            return s / 2;
        }

        public static Box BoxOf(IReadOnlyList<Pt> r)
        {
            double a = double.PositiveInfinity, b = double.PositiveInfinity, c = double.NegativeInfinity, d = double.NegativeInfinity;
            foreach (var p in r)
            {
                if (p.X < a) a = p.X;
                if (p.Y < b) b = p.Y;
                if (p.X > c) c = p.X;
                if (p.Y > d) d = p.Y;
            }
            return new Box(a, b, c, d);
        }

        public static bool Same(Pt p, Pt q) => Math.Abs(p.X - q.X) + Math.Abs(p.Y - q.Y) <= 1e-7;

        /// <summary>Removes duplicate points and points lying on the straight line through their neighbours.</summary>
        public static List<Pt> CleanRing(IEnumerable<Pt> r)
        {
            var o = new List<Pt>();
            foreach (var p in r)
                if (o.Count == 0 || !Same(p, o[o.Count - 1]))
                    o.Add(p);
            while (o.Count > 1 && Same(o[0], o[o.Count - 1]))
                o.RemoveAt(o.Count - 1);
            for (int pass = 0; pass < 4 && o.Count > 3; pass++)
            {
                var k = new List<Pt>(o.Count);
                int n = o.Count;
                for (int i = 0; i < n; i++)
                {
                    Pt a = o[(i - 1 + n) % n], b = o[i], c = o[(i + 1) % n];
                    double len = Hypot(c.X - a.X, c.Y - a.Y);
                    double d = len > 0 ? Math.Abs(Cross(a, b, c)) / len : 0;
                    double dot = (b.X - a.X) * (c.X - b.X) + (b.Y - a.Y) * (c.Y - b.Y);
                    if (!(d < 1e-6 && dot > 0))
                        k.Add(b);
                }
                if (k.Count == o.Count)
                    break;
                o = k;
            }
            return o;
        }

        /// <summary>
        /// Converts a contour into a polygon with a chord error of at most tol. Arcs spanning a multiple of 90° get a number of points divisible by 6,
        /// so that circles stay rotationally symmetric and identical orientations are recognized as identical.
        /// </summary>
        public static List<Pt> Polygonize(BulgeRing ring, double tol)
        {
            var o = new List<Pt>();
            var vs = ring.Vertices;
            for (int i = 0; i < vs.Count; i++)
            {
                var p = vs[i];
                var q = vs[(i + 1) % vs.Count];
                double b = p.Bulge;
                o.Add(new Pt(p.X, p.Y));
                if (Math.Abs(b) < 1e-9)
                    continue;
                double th = 4 * Math.Atan(b), dx = q.X - p.X, dy = q.Y - p.Y, c = Hypot(dx, dy);
                if (c < 1e-9)
                    continue;
                double r = c / (2 * Math.Sin(Math.Abs(th) / 2)), h = (c / 2) / Math.Tan(th / 2);
                double cx = (p.X + q.X) / 2 - dy / c * h, cy = (p.Y + q.Y) / 2 + dx / c * h;
                double a0 = Math.Atan2(p.Y - cy, p.X - cx);
                double step = 2 * Math.Acos(Math.Max(-1, 1 - tol / r));
                int n = Math.Max(2, (int)Math.Ceiling(Math.Abs(th) / step - 1e-9));
                double quarters = Math.Abs(th) / (Math.PI / 2);
                if (Math.Abs(quarters - Math.Round(quarters)) < 1e-9)
                    n = (int)Math.Ceiling(n / 6.0) * 6;
                for (int k = 1; k < n; k++)
                {
                    double a = a0 + th * k / n;
                    o.Add(new Pt(cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
                }
            }
            return o;
        }

        public static bool SegCross(Pt a, Pt b, Pt c, Pt d)
        {
            const double e = 1e-9;
            double o1 = Cross(a, b, c), o2 = Cross(a, b, d), o3 = Cross(c, d, a), o4 = Cross(c, d, b);
            if (Math.Abs(o1) < e && Math.Abs(o2) < e && Math.Abs(o3) < e && Math.Abs(o4) < e)
            {
                bool useX = Math.Abs(b.X - a.X) > Math.Abs(b.Y - a.Y);
                double a1 = useX ? a.X : a.Y, b1 = useX ? b.X : b.Y, c1 = useX ? c.X : c.Y, d1 = useX ? d.X : d.Y;
                return Math.Max(Math.Min(a1, b1), Math.Min(c1, d1)) <= Math.Min(Math.Max(a1, b1), Math.Max(c1, d1));
            }
            return Sgn(o1, e) * Sgn(o2, e) <= 0 && Sgn(o3, e) * Sgn(o4, e) <= 0;
        }

        private static int Sgn(double v, double e) => v > e ? 1 : v < -e ? -1 : 0;

        public static double PointSeg(double px, double py, double ax, double ay, double bx, double by)
        {
            double dx = bx - ax, dy = by - ay, len = dx * dx + dy * dy;
            double t = len > 0 ? ((px - ax) * dx + (py - ay) * dy) / len : 0;
            t = t < 0 ? 0 : t > 1 ? 1 : t;
            return Hypot(px - ax - t * dx, py - ay - t * dy);
        }

        public static double SegDist(Pt a, Pt b, Pt c, Pt d)
        {
            if (SegCross(a, b, c, d))
                return 0;
            return Math.Min(Math.Min(PointSeg(a.X, a.Y, c.X, c.Y, d.X, d.Y), PointSeg(b.X, b.Y, c.X, c.Y, d.X, d.Y)),
                Math.Min(PointSeg(c.X, c.Y, a.X, a.Y, b.X, b.Y), PointSeg(d.X, d.Y, a.X, a.Y, b.X, b.Y)));
        }

        public static double BoxGap(Box a, Box b) =>
            Hypot(Math.Max(0, Math.Max(a.MinX - b.MaxX, b.MinX - a.MaxX)), Math.Max(0, Math.Max(a.MinY - b.MaxY, b.MinY - a.MaxY)));

        public static bool PointInRing(IReadOnlyList<Pt> r, double x, double y)
        {
            bool c = false;
            for (int i = 0, j = r.Count - 1; i < r.Count; j = i++)
            {
                Pt a = r[i], b = r[j];
                if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X)
                    c = !c;
            }
            return c;
        }

        /// <summary>Is the ring free of self-intersections? Touching adjacent edges do not count.</summary>
        public static bool IsSimple(IReadOnlyList<Pt> r)
        {
            int n = r.Count;
            for (int i = 0; i < n; i++)
            {
                Pt a = r[i], b = r[(i + 1) % n];
                for (int j = i + 2; j < n; j++)
                {
                    if (i == 0 && j == n - 1)
                        continue;
                    if (SegCross(a, b, r[j], r[(j + 1) % n]))
                        return false;
                }
            }
            return true;
        }
    }
}

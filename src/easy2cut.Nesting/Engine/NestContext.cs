using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using easy2cut.Nesting.Resources;

namespace easy2cut.Nesting.Engine
{
    internal sealed class PartType
    {
        public string Name;
        public int Quantity;
        public bool FollowsGrain;
        public List<Pt> Outer;
        /// <summary>Outer contour with a very small chord error: shows where the polygon falls short of the true contour.</summary>
        public List<Pt> OuterFine;
        public List<List<Pt>> Holes;
        public double Area;
        public List<List<Pt>> Base;
        public readonly List<Orientation> Orients = new List<Orientation>();
        public readonly Dictionary<int, List<Orientation>> ByOffset = new Dictionary<int, List<Orientation>>();
        public readonly Dictionary<string, int> Signatures = new Dictionary<string, int>();

        /// <summary>Orientations with this angle offset (rotation modulo 90°); if there are none because the part is symmetric or follows the grain, all orientations.</summary>
        public List<Orientation> OrientsFor(int angleOffset) => ByOffset.TryGetValue(angleOffset, out var list) ? list : Orients;
    }

    /// <summary>Part in one orientation: rotated, optionally mirrored; the bounding box starts at 0/0.</summary>
    internal sealed class Orientation
    {
        public int Id = -1;
        public int Type;
        public int Deg;
        public bool Mirror;
        public double[] M;
        public double[] Mi;
        public Pt Off;
        public Pt[][] Rings;
        public Box[] RingBoxes;
        public double W, H;
        /// <summary>
        /// Extra allowance towards the sheet edge, normally the chord error. 0 only if the part does not fit on the sheet with the allowance and the
        /// polygon reaches the true extent. Using 0 for all parts would be just as correct, but makes the search worse.
        /// </summary>
        public double EdgeTol;
        public int Signature;
        public List<List<Pt>> Pieces;
        public Lazy<List<List<Pt>>> Dilated;
        public Lazy<List<List<Pt>>> Negated;
    }

    /// <summary>No-fit polygon of a pair, including the transformation into the reference frame of the polygon.</summary>
    internal sealed class Relation
    {
        public NoFitField Field;
        public double[] M, Mi;
        public double Cx, Cy, Dx, Dy;
    }

    /// <summary>Parts, orientations and cached no-fit polygons of a run; shared by parallel search runs.</summary>
    internal sealed class NestContext
    {
        /// <summary>mm; maximum allowance added at concave curves for collision checks.</summary>
        private const double SimplifyEps = 1.0;

        private readonly object _orientLock = new object();
        private readonly Dictionary<(int, int, bool), Orientation> _orientCache = new Dictionary<(int, int, bool), Orientation>();
        private readonly ConcurrentDictionary<(int, int, int), Lazy<NoFitField>> _fields = new ConcurrentDictionary<(int, int, int), Lazy<NoFitField>>();
        private readonly ConcurrentDictionary<long, Relation> _relations = new ConcurrentDictionary<long, Relation>();
        private readonly List<Pt> _disk;

        public NestContext(IReadOnlyList<NestPart> parts, NestSettings s)
        {
            if (parts.Count == 0)
                throw new ArgumentException(Messages.NestNoParts, nameof(parts));
            Settings = s;
            Tol = s.ArcTolerance;
            Gap = s.ToolDiameter + s.MinWeb;
            W = s.SheetLength;
            H = s.SheetWidth;
            Margin = s.Margin;
            Usable = (W - 2 * Margin) * (H - 2 * Margin);

            const int K = 12;
            double dil = Gap + 2 * Tol, r = dil / Math.Cos(Math.PI / K);
            _disk = new List<Pt>(K);
            for (int i = 0; i < K; i++)
            {
                double a = Geo.Tau * (i + 0.5) / K;
                _disk.Add(new Pt(r * Math.Cos(a), r * Math.Sin(a)));
            }

            foreach (var p in parts)
                Types.Add(MakeType(p, Tol));

            // smallest part width: cutouts that no part fits into count as solid material for collision checks
            double minDim = Types.Min(T =>
            {
                var b = Geo.BoxOf(T.Outer);
                return Math.Min(b.MaxX - b.MinX, b.MaxY - b.MinY);
            });

            for (int ti = 0; ti < Types.Count; ti++)
            {
                var T = Types[ti];
                var outerS = Decomposition.GrowSimplify(T.Outer, SimplifyEps);
                var holesS = s.PartInPart
                    ? T.Holes.Where(h =>
                    {
                        var b = Geo.BoxOf(h);
                        return Math.Min(b.MaxX - b.MinX, b.MaxY - b.MinY) >= minDim + 2 * Gap;
                    }).Select(h => Decomposition.GrowSimplify(h, SimplifyEps)).ToList()
                    : new List<List<Pt>>();
                T.Base = Decomposition.Decompose(outerS, holesS);

                var seen = new HashSet<int>();
                int step = s.RotationStep;
                for (int deg = 0; deg < 360 && (step > 0 || deg == 0); deg += step > 0 ? step : 360)
                {
                    if (T.FollowsGrain && deg % 180 != 0)
                        continue;
                    foreach (bool mir in s.AllowMirror ? new[] { false, true } : new[] { false })
                    {
                        var o = Orient(ti, deg, mir);
                        if (!seen.Add(o.Signature)) // rotationally symmetric parts: each distinct orientation only once
                            continue;
                        o.Id = Orients.Count;
                        Orients.Add(o);
                        T.Orients.Add(o);
                        int offset = deg % 90;
                        if (!T.ByOffset.TryGetValue(offset, out var sameOffset))
                            T.ByOffset[offset] = sameOffset = new List<Orientation>();
                        sameOffset.Add(o);
                    }
                }
            }
            AngleOffsets = Orients.Select(o => o.Deg % 90).Distinct().OrderBy(d => d).ToArray();
        }

        /// <summary>Angle offsets that occur; the search picks one of them per part.</summary>
        public int[] AngleOffsets { get; }

        public NestSettings Settings { get; }
        public List<PartType> Types { get; } = new List<PartType>();
        public List<Orientation> Orients { get; } = new List<Orientation>();
        public double W { get; }
        public double H { get; }
        public double Margin { get; }
        public double MarginOf(Orientation o) => Margin + o.EdgeTol;
        public double Gap { get; }
        public double Tol { get; }
        public double Usable { get; }

        private const double FineTolerance = 0.01;

        private static PartType MakeType(NestPart p, double tol)
        {
            if (p.Contour?.Outer == null)
                throw new ArgumentException(string.Format(CultureInfo.CurrentCulture, Messages.NestPartWithoutOuterContour, p.Name));
            var rings = new[] { p.Contour.Outer }.Concat(p.Contour.Holes)
                .Select(r => Geo.CleanRing(Geo.Polygonize(r, tol)))
                .Where(r => r.Count >= 3)
                .OrderByDescending(r => Math.Abs(Geo.RingArea(r)))
                .ToList();
            if (rings.Count == 0)
                throw new ArgumentException(string.Format(CultureInfo.CurrentCulture, Messages.NestPartWithoutValidContour, p.Name));
            var outer = rings[0];
            if (Geo.RingArea(outer) < 0)
                outer.Reverse();
            var holes = rings.Skip(1).ToList();
            foreach (var h in holes)
                if (Geo.RingArea(h) > 0)
                    h.Reverse();
            return new PartType
            {
                Name = p.Name,
                Quantity = Math.Max(0, p.Quantity),
                FollowsGrain = p.FollowsGrain,
                Outer = outer,
                OuterFine = Geo.Polygonize(p.Contour.Outer, FineTolerance),
                Holes = holes,
                Area = Geo.RingArea(outer) + holes.Sum(Geo.RingArea),
            };
        }

        /// <summary>Orientation = rotation by deg, optionally mirrored (x → −x before the rotation); M is the 2×2 matrix (rows m00 m01 / m10 m11).</summary>
        private static double[] MatOf(int deg, bool mir)
        {
            double Snap(double v) => Math.Abs(v) < 1e-12 ? 0 : Math.Abs(Math.Abs(v) - 1) < 1e-12 ? Math.Sign(v) : v;
            double a = deg * Math.PI / 180, c = Snap(Math.Cos(a)), s = Snap(Math.Sin(a));
            return mir ? new[] { -c, -s, -s, c } : new[] { c, -s, s, c };
        }

        private Orientation MakeOrient(int ti, int deg, bool mir)
        {
            var T = Types[ti];
            var M = MatOf(deg, mir);
            List<Pt> Tr(IEnumerable<Pt> r)
            {
                var o = r.Select(p => new Pt(M[0] * p.X + M[1] * p.Y, M[2] * p.X + M[3] * p.Y)).ToList();
                if (mir)
                    o.Reverse();
                return o;
            }
            var bb = Geo.BoxOf(Tr(T.Outer));
            var fine = Geo.BoxOf(Tr(T.OuterFine));
            double excess = Math.Max(Math.Max(bb.MinX - fine.MinX, bb.MinY - fine.MinY), Math.Max(fine.MaxX - bb.MaxX, fine.MaxY - bb.MaxY));
            var off = new Pt(-bb.MinX, -bb.MinY);
            List<Pt> Place(IEnumerable<Pt> r) => Tr(r).Select(p => new Pt(p.X + off.X, p.Y + off.Y)).ToList();
            var rings = new[] { T.Outer }.Concat(T.Holes).Select(r => Place(r).ToArray()).ToArray();
            var sig = string.Join("|", rings[0].Select(p => Round20(p.X) + ":" + Round20(p.Y)).OrderBy(x => x, StringComparer.Ordinal));
            if (!T.Signatures.TryGetValue(sig, out int sid))
            {
                sid = T.Signatures.Count;
                T.Signatures[sig] = sid;
            }
            var pcs = T.Base.Select(Place).ToList();
            return new Orientation
            {
                Type = ti,
                Deg = deg,
                Mirror = mir,
                M = M,
                Mi = new[] { M[0], M[2], M[1], M[3] },
                Off = off,
                Rings = rings,
                RingBoxes = rings.Select(r => Geo.BoxOf(r)).ToArray(),
                W = bb.MaxX - bb.MinX,
                H = bb.MaxY - bb.MinY,
                EdgeTol = excess <= 1e-6 && (bb.MaxX - bb.MinX > W - 2 * (Margin + Tol) || bb.MaxY - bb.MinY > H - 2 * (Margin + Tol)) ? 0 : Tol,
                Signature = sid,
                Pieces = pcs,
                Dilated = new Lazy<List<List<Pt>>>(() => pcs.Select(p => Geo.CleanRing(NoFitField.Minkowski(p, _disk))).ToList()),
                Negated = new Lazy<List<List<Pt>>>(() => pcs.Select(p => p.Select(q => new Pt(-q.X, -q.Y)).ToList()).ToList()),
            };
        }

        private static long Round20(double v) => (long)Math.Floor(v * 20 + 0.5);

        private Orientation Orient(int ti, int deg, bool mir)
        {
            deg = ((deg % 360) + 360) % 360;
            lock (_orientLock)
            {
                if (!_orientCache.TryGetValue((ti, deg, mir), out var o))
                {
                    o = MakeOrient(ti, deg, mir);
                    _orientCache[(ti, deg, mir)] = o;
                }
                return o;
            }
        }

        /// <summary>
        /// No-fit polygon for the pair (placed part, orientation of B). It is computed only for A in its base orientation against B in the relative
        /// orientation; every other orientation of A gives the same shape, rotated. Queries transform the point: q = Mi·(p − b) + c ⇔ p = M·(q − c) + b with
        /// b = position of A + off(A) − off(B). The gap circle is a 12-gon circumscribing the circle, so it errs on the safe side.
        /// </summary>
        public Relation GetRelation(Orientation oa, Orientation ob)
        {
            long key = oa.Id * 65536L + ob.Id;
            if (_relations.TryGetValue(key, out var e))
                return e;
            int d = ob.Deg - oa.Deg, ang = oa.Mirror ? -d : d;
            bool mir = oa.Mirror ? !ob.Mirror : ob.Mirror;
            var a0 = Orient(oa.Type, 0, false);
            var bp = Orient(ob.Type, ang, mir);
            var field = _fields.GetOrAdd((oa.Type, ob.Type, bp.Signature), _ => new Lazy<NoFitField>(() => BuildField(a0, bp))).Value;
            e = new Relation
            {
                Field = field,
                M = oa.M,
                Mi = oa.Mi,
                Cx = a0.Off.X - bp.Off.X,
                Cy = a0.Off.Y - bp.Off.Y,
                Dx = oa.Off.X - ob.Off.X,
                Dy = oa.Off.Y - ob.Off.Y,
            };
            _relations[key] = e;
            return e;
        }

        private static NoFitField BuildField(Orientation a0, Orientation bp)
        {
            var pcs = new List<Piece>();
            foreach (var a in a0.Dilated.Value)
                foreach (var b in bp.Negated.Value)
                {
                    var m = Geo.CleanRing(NoFitField.Minkowski(a, b));
                    if (m.Count >= 3)
                        pcs.Add(new Piece(m));
                }
            return NoFitField.Build(pcs);
        }
    }
}

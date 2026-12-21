using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using easy2cut.Nesting.Resources;

namespace easy2cut.Nesting
{
    /// <summary>Rectangular part that is routed out on the CNC machine. Unrotated, Length runs along the sheet length.</summary>
    public sealed class RectPart
    {
        public string Name { get; set; }
        public double Length { get; set; }
        public double Width { get; set; }
        public int Quantity { get; set; } = 1;

        /// <summary>Grain runs parallel to the length: the part is not rotated by 90°.</summary>
        public bool FollowsGrain { get; set; }
    }

    /// <summary>
    /// Places rectangles freely on sheets of equal size, without guillotine (through) cuts; the gap is given by router bit and web. Method: keep the
    /// maximal free rectangles of each sheet, place every part on the first sheet it fits on; order and orientation are optimized by simulated annealing.
    /// From <see cref="NestSettings"/> the sheet, distances, time limit, variants, seed and search runs apply; parts are rotated by 90° if the rotation step allows it.
    /// </summary>
    public sealed class RectNester
    {
        private const double Eps = 1e-6;
        private const double StartTemperature = 0.04;
        private const int RuleCount = 2;

        // gene of a part: choose freely or force an orientation
        private const int OrientFree = 0, OrientAlong = 1, OrientAcross = 2, OrientCount = 3;

        private readonly NestSettings _s;

        public RectNester(NestSettings settings)
        {
            _s = settings ?? throw new ArgumentNullException(nameof(settings));
            if (settings.TimeLimitSeconds <= 0 && settings.MaxEvaluations <= 0)
                throw new ArgumentException(Messages.NestLimitRequired, nameof(settings));
        }

        private readonly struct Free
        {
            public Free(double x, double y, double w, double h)
            {
                X = x;
                Y = y;
                W = w;
                H = h;
            }

            public double X { get; }
            public double Y { get; }
            public double W { get; }
            public double H { get; }
            public bool Contains(Free o) => o.X >= X - Eps && o.Y >= Y - Eps && o.X + o.W <= X + W + Eps && o.Y + o.H <= Y + H + Eps;
        }

        private readonly struct Laid
        {
            public Laid(int type, bool across, double x, double y)
            {
                Type = type;
                Across = across;
                X = x;
                Y = y;
            }

            public int Type { get; }
            public bool Across { get; }
            public double X { get; }
            public double Y { get; }
        }

        private sealed class Bin
        {
            public readonly List<Free> Free = new List<Free>();
            public readonly List<Laid> Parts = new List<Laid>();
            public double UsedLength;
            public double UsedArea;
        }

        private sealed class Solution
        {
            public int[] Genes;
            public List<Bin> Bins;
            public List<int> Unplaced;
            public double Fitness;
        }

        private sealed class Context
        {
            public double UsableX, UsableY, Gap, Min;
            public double[] L, W;
            public bool[] Rotates;
        }

        public NestResult Nest(IReadOnlyList<RectPart> parts)
        {
            var clock = Stopwatch.StartNew();
            double gap = _s.ToolDiameter + _s.MinWeb;
            bool rotate = _s.RotationStep > 0 && 90 % _s.RotationStep == 0;
            var ctx = new Context
            {
                Gap = gap,
                UsableX = _s.SheetLength - 2 * _s.Margin + gap,
                UsableY = _s.SheetWidth - 2 * _s.Margin + gap,
                L = parts.Select(p => p.Length + gap).ToArray(),
                W = parts.Select(p => p.Width + gap).ToArray(),
                Rotates = parts.Select(p => rotate && !p.FollowsGrain).ToArray(),
            };
            var pieces = new List<int>();
            for (int t = 0; t < parts.Count; t++)
                for (int k = 0; k < parts[t].Quantity; k++)
                    pieces.Add(t);
            if (pieces.Count == 0)
                throw new ArgumentException(Messages.NestNoPartsWithQuantity);
            ctx.Min = pieces.Min(t => Math.Min(ctx.L[t], ctx.W[t]));

            int runs = Math.Max(1, _s.Parallelism);
            var found = new (Solution Best, int Evals)[runs];
            Parallel.For(0, runs, i => found[i] = Search(ctx, pieces, _s.Seed + i, i % RuleCount, clock));

            var best = found[0].Best;
            foreach (var f in found)
                if (f.Best.Fitness < best.Fitness)
                    best = f.Best;

            var result = new NestResult
            {
                LastSheetLength = best.Bins.Count > 0 ? best.Bins[best.Bins.Count - 1].UsedLength + _s.Margin - gap : 0,
                Fitness = best.Fitness,
                Evaluations = found.Sum(f => f.Evals),
            };
            result.Unplaced.AddRange(best.Unplaced);
            double area = 0;
            foreach (var bin in best.Bins)
            {
                var list = new List<Placement>(bin.Parts.Count);
                foreach (var p in bin.Parts)
                {
                    double sx = (p.Across ? ctx.W[p.Type] : ctx.L[p.Type]) - gap, sy = (p.Across ? ctx.L[p.Type] : ctx.W[p.Type]) - gap;
                    area += sx * sy;
                    list.Add(new Placement
                    {
                        PartIndex = p.Type,
                        Angle = p.Across ? 90 : 0,
                        X = p.X + _s.Margin,
                        Y = p.Y + _s.Margin,
                        SizeX = sx,
                        SizeY = sy,
                        Rings = new[] { new[] { 0, 0, sx, 0, sx, sy, 0, sy } },
                    });
                }
                result.Sheets.Add(list);
            }
            result.PlacedArea = area;
            result.Validation = Validate(result);
            result.Elapsed = clock.Elapsed;
            return result;
        }

        private NestValidation Validate(NestResult r)
        {
            double gap = _s.ToolDiameter + _s.MinWeb;
            var v = new NestValidation { MinGap = double.PositiveInfinity, MinEdge = double.PositiveInfinity };
            foreach (var sheet in r.Sheets)
            {
                for (int i = 0; i < sheet.Count; i++)
                {
                    var a = sheet[i];
                    double edge = Math.Min(Math.Min(a.X, a.Y), Math.Min(_s.SheetLength - a.X - a.SizeX, _s.SheetWidth - a.Y - a.SizeY));
                    v.MinEdge = Math.Min(v.MinEdge, edge);
                    if (edge < _s.Margin - Eps)
                        v.Errors++;
                    for (int j = i + 1; j < sheet.Count; j++)
                    {
                        var b = sheet[j];
                        double dx = Math.Max(a.X - b.X - b.SizeX, b.X - a.X - a.SizeX), dy = Math.Max(a.Y - b.Y - b.SizeY, b.Y - a.Y - a.SizeY);
                        double d = Math.Max(dx, dy);
                        v.MinGap = Math.Min(v.MinGap, d);
                        if (d < gap - Eps)
                            v.Errors++;
                    }
                }
            }
            return v;
        }

        private (Solution Best, int Evals) Search(Context ctx, List<int> pieces, int seed, int rule, Stopwatch clock)
        {
            var rnd = new Random(seed);
            var starts = new Func<int, double>[]
            {
                t => ctx.L[t] * ctx.W[t],
                t => Math.Max(ctx.L[t], ctx.W[t]),
                t => ctx.L[t],
                t => ctx.W[t],
            };
            Solution best = null;
            int evals = 0;
            foreach (var key in starts)
            {
                var s = Decode(ctx, pieces.OrderByDescending(key).ThenBy(t => t).ToArray(), rule);
                evals++;
                if (best == null || s.Fitness < best.Fitness)
                    best = s;
            }

            var cur = best;
            double limitMs = _s.TimeLimitSeconds * 1000;
            int maxEvals = _s.MaxEvaluations;
            while (pieces.Count > 1)
            {
                double a = limitMs > 0 ? clock.Elapsed.TotalMilliseconds / limitMs : 0, b = maxEvals > 0 ? (double)evals / maxEvals : 0;
                double progress = Math.Max(a, b);
                if (progress >= 1 || _s.Cancel.IsCancellationRequested)
                    break;
                var s = Decode(ctx, Mutate(cur.Genes, ctx, rnd), rule);
                evals++;
                double t = StartTemperature * (1 - progress) + 1e-4, d = s.Fitness - cur.Fitness;
                if (d <= 0 || rnd.NextDouble() < Math.Exp(-d / t))
                    cur = s;
                if (s.Fitness < best.Fitness - 1e-12)
                    best = s;
            }
            return (best, evals);
        }

        private static int TypeOf(int gene) => gene & 0xFFFF;

        private static int OrientOf(int gene) => gene >> 16;

        private static int[] Mutate(int[] genes, Context ctx, Random rnd)
        {
            var g = (int[])genes.Clone();
            int n = g.Length;
            double kind = rnd.NextDouble();
            if (kind < 0.2)
            {
                int i = rnd.Next(n), t = TypeOf(g[i]);
                if (ctx.Rotates[t])
                    g[i] = t | (rnd.Next(OrientCount) << 16);
            }
            else if (kind < 0.6)
            {
                for (int k = 0; k < 12; k++)
                {
                    int i = rnd.Next(n), j = rnd.Next(n);
                    if (TypeOf(g[i]) != TypeOf(g[j]))
                    {
                        (g[i], g[j]) = (g[j], g[i]);
                        break;
                    }
                }
            }
            else
            {
                int i = rnd.Next(n);
                int j = Math.Max(0, Math.Min(n - 1, i + (int)Math.Round((rnd.NextDouble() - 0.5) * n * 0.6)));
                int x = g[i];
                if (i < j)
                    Array.Copy(g, i + 1, g, i, j - i);
                else if (j < i)
                    Array.Copy(g, j, g, j + 1, i - j);
                g[j] = x;
            }
            return g;
        }

        private static Solution Decode(Context ctx, int[] genes, int rule)
        {
            var bins = new List<Bin>();
            var unplaced = new List<int>();
            foreach (int gene in genes)
            {
                int type = TypeOf(gene), orient = ctx.Rotates[type] ? OrientOf(gene) : OrientAlong;
                bool placed = false;
                foreach (var bin in bins)
                {
                    if (TryPlace(ctx, bin, type, orient, rule))
                    {
                        placed = true;
                        break;
                    }
                }
                if (placed)
                    continue;
                var fresh = new Bin();
                fresh.Free.Add(new Free(0, 0, ctx.UsableX, ctx.UsableY));
                if (TryPlace(ctx, fresh, type, orient, rule) || (orient != OrientFree && ctx.Rotates[type] && TryPlace(ctx, fresh, type, OrientFree, rule)))
                    bins.Add(fresh);
                else
                    unplaced.Add(type);
            }

            double fitness = 1000.0 * unplaced.Count;
            if (bins.Count > 0)
            {
                var last = bins[bins.Count - 1];
                fitness += bins.Count - 1 + 0.9 * last.UsedLength / ctx.UsableX + 0.1 * last.UsedArea / (ctx.UsableX * ctx.UsableY);
            }
            return new Solution { Genes = genes, Bins = bins, Unplaced = unplaced, Fitness = fitness };
        }

        private static bool TryPlace(Context ctx, Bin bin, int type, int orient, int rule)
        {
            bool found = false, across = false;
            Free spot = default;
            double s1 = double.MaxValue, s2 = double.MaxValue;
            void Try(double w, double h, bool rot)
            {
                foreach (var f in bin.Free)
                {
                    if (f.W < w - Eps || f.H < h - Eps)
                        continue;
                    double a = rule == 0 ? f.X + w : Math.Min(f.W - w, f.H - h);
                    double b = rule == 0 ? f.Y : Math.Max(f.W - w, f.H - h);
                    if (a < s1 - Eps || (a < s1 + Eps && b < s2 - Eps))
                    {
                        found = true;
                        s1 = a;
                        s2 = b;
                        spot = f;
                        across = rot;
                    }
                }
            }

            if (orient != OrientAcross)
                Try(ctx.L[type], ctx.W[type], false);
            if (orient != OrientAlong)
                Try(ctx.W[type], ctx.L[type], true);
            if (!found)
                return false;

            double pw = across ? ctx.W[type] : ctx.L[type], ph = across ? ctx.L[type] : ctx.W[type];
            bin.Parts.Add(new Laid(type, across, spot.X, spot.Y));
            bin.UsedLength = Math.Max(bin.UsedLength, spot.X + pw);
            bin.UsedArea += pw * ph;
            Occupy(bin.Free, new Free(spot.X, spot.Y, pw, ph), ctx.Min);
            return true;
        }

        /// <summary>Removes the occupied area from the free rectangles; leftovers that are too narrow or contained in others are dropped.</summary>
        private static void Occupy(List<Free> free, Free used, double min)
        {
            var pieces = new List<Free>();
            for (int i = free.Count - 1; i >= 0; i--)
            {
                var f = free[i];
                if (used.X >= f.X + f.W - Eps || used.X + used.W <= f.X + Eps || used.Y >= f.Y + f.H - Eps || used.Y + used.H <= f.Y + Eps)
                    continue;
                free[i] = free[free.Count - 1];
                free.RemoveAt(free.Count - 1);
                if (used.X - f.X >= min)
                    pieces.Add(new Free(f.X, f.Y, used.X - f.X, f.H));
                if (f.X + f.W - used.X - used.W >= min)
                    pieces.Add(new Free(used.X + used.W, f.Y, f.X + f.W - used.X - used.W, f.H));
                if (used.Y - f.Y >= min)
                    pieces.Add(new Free(f.X, f.Y, f.W, used.Y - f.Y));
                if (f.Y + f.H - used.Y - used.H >= min)
                    pieces.Add(new Free(f.X, used.Y + used.H, f.W, f.Y + f.H - used.Y - used.H));
            }

            for (int i = 0; i < pieces.Count; i++)
            {
                var p = pieces[i];
                bool covered = false;
                foreach (var f in free)
                {
                    if (f.Contains(p))
                    {
                        covered = true;
                        break;
                    }
                }
                for (int j = 0; j < pieces.Count && !covered; j++)
                    covered = j != i && pieces[j].Contains(p) && (j < i || !p.Contains(pieces[j]));
                if (covered)
                    continue;
                free.Add(p);
            }
        }
    }
}

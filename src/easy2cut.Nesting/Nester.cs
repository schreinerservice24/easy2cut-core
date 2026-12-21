using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using easy2cut.Nesting.Engine;
using easy2cut.Nesting.Resources;

namespace easy2cut.Nesting
{
    /// <summary>
    /// Nests free-form parts on sheets of equal size. Dimensions in mm.
    /// Method: decompose parts into convex pieces, build one no-fit polygon per pair of parts with the required gap included, place parts at its
    /// vertices and push them down/left; the order and the angle of each part are optimized by simulated annealing. Every placement and the final
    /// result are measured again against the true contours.
    /// </summary>
    public sealed class Nester
    {
        private const double StartTemperature = 0.04;

        /// <summary>Share of the time limit used for the search when compaction follows.</summary>
        private const double SearchTimeShare = 0.5;

        /// <summary>Share of mutations that change the angle of a part when fine rotation steps are available.</summary>
        private const double AngleMutationShare = 0.3;

        private readonly NestSettings _settings;

        public Nester(NestSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            if (settings.TimeLimitSeconds <= 0 && settings.MaxEvaluations <= 0)
                throw new ArgumentException(Messages.NestLimitRequired, nameof(settings));
        }

        public NestResult Nest(IReadOnlyList<NestPart> parts)
        {
            var clock = Stopwatch.StartNew();
            var ctx = new NestContext(parts, _settings);
            int runs = Math.Max(1, _settings.Parallelism);
            var results = new (Decoder.Result Best, int Evals)[runs];
            if (runs == 1)
                results[0] = Search(ctx, _settings.Seed, clock);
            else
                Parallel.For(0, runs, i => results[i] = Search(ctx, _settings.Seed + i, clock));

            var best = results[0].Best;
            foreach (var r in results)
                if (r.Best.Fitness < best.Fitness)
                    best = r.Best;

            var sheets = best.Sheets;
            var validation = GapCheck.Validate(ctx, sheets);
            if (_settings.Compress && sheets.Count > 0)
            {
                var compressed = new List<List<Placed>>[runs];
                var start = sheets;
                double deadline = _settings.TimeLimitSeconds * 1000;
                if (runs == 1)
                    compressed[0] = new Compressor(ctx, _settings.Seed, clock, deadline, _settings.Cancel).Run(start);
                else
                    Parallel.For(0, runs, i => compressed[i] = new Compressor(ctx, _settings.Seed + i, clock, deadline, _settings.Cancel).Run(start));
                foreach (var c in compressed.OrderBy(c => c.Count).ThenBy(c => c[c.Count - 1].Max(p => p.X + p.O.W)))
                {
                    var v = GapCheck.Validate(ctx, c);
                    if (v.Ok && (c.Count < sheets.Count || (c.Count == sheets.Count && c[c.Count - 1].Max(p => p.X + p.O.W) < sheets[sheets.Count - 1].Max(p => p.X + p.O.W))))
                    {
                        sheets = c;
                        validation = v;
                    }
                }
            }

            var result = new NestResult
            {
                LastSheetLength = sheets.Count > 0 ? sheets[sheets.Count - 1].Max(p => p.X + p.O.W) : 0,
                Fitness = best.Fitness,
                Evaluations = results.Sum(r => r.Evals),
                Validation = validation,
            };
            result.Unplaced.AddRange(best.Unplaced);
            double area = 0;
            foreach (var sheet in sheets)
            {
                var list = new List<Placement>(sheet.Count);
                foreach (var p in sheet)
                {
                    area += ctx.Types[p.O.Type].Area;
                    list.Add(new Placement
                    {
                        PartIndex = p.O.Type,
                        Angle = p.O.Deg,
                        Mirrored = p.O.Mirror,
                        X = p.X,
                        Y = p.Y,
                        SizeX = p.O.W,
                        SizeY = p.O.H,
                        Rings = p.O.Rings.Select(r => r.SelectMany(q => new[] { q.X, q.Y }).ToArray()).ToList(),
                    });
                }
                result.Sheets.Add(list);
            }
            result.PlacedArea = area;
            result.Elapsed = clock.Elapsed;
            return result;
        }

        private (Decoder.Result Best, int Evals) Search(NestContext ctx, int seed, Stopwatch clock)
        {
            var rnd = new Mulberry32(seed);
            var decoder = new Decoder(ctx);
            var inst = new List<int>();
            for (int t = 0; t < ctx.Types.Count; t++)
                for (int k = 0; k < ctx.Types[t].Quantity; k++)
                    inst.Add(t);
            if (inst.Count == 0)
                throw new ArgumentException(Messages.NestNoPartsWithQuantity);

            double BoxArea(int t)
            {
                var os = ctx.Types[t].Orients;
                return os.Count > 0 ? os[0].W * os[0].H : 0;
            }
            double MaxDim(int t)
            {
                var os = ctx.Types[t].Orients;
                return os.Count > 0 ? Math.Max(os[0].W, os[0].H) : 0;
            }
            var starts = new[]
            {
                inst.OrderByDescending(t => ctx.Types[t].Area).ThenBy(t => t).ToArray(),
                inst.OrderByDescending(BoxArea).ThenBy(t => t).ToArray(),
                inst.OrderByDescending(MaxDim).ThenBy(t => t).ToArray(),
            };

            int evals = 0;
            Decoder.Result best = null;
            foreach (var s in starts)
            {
                var r = decoder.Decode(s);
                evals++;
                if (best == null || r.Fitness < best.Fitness)
                    best = r;
            }

            var cur = best;
            double limitMs = _settings.TimeLimitSeconds * 1000 * (_settings.Compress ? SearchTimeShare : 1);
            int maxEvals = _settings.MaxEvaluations;
            double Progress()
            {
                double a = limitMs > 0 ? clock.Elapsed.TotalMilliseconds / limitMs : 0;
                double b = maxEvals > 0 ? (double)evals / maxEvals : 0;
                return Math.Max(a, b);
            }
            while (inst.Count > 1)
            {
                double el = Progress();
                if (el >= 1 || _settings.Cancel.IsCancellationRequested)
                    break;
                var r = decoder.Decode(Mutate(cur.Order, ctx.AngleOffsets, rnd), cur);
                evals++;
                double T = StartTemperature * (1 - el) + 1e-4, d = r.Fitness - cur.Fitness;
                if (d <= 0 || rnd.Next() < Math.Exp(-d / T))
                    cur = r;
                if (r.Fitness < best.Fitness - 1e-9)
                    best = r;
            }
            return (best, evals);
        }

        private static int[] Mutate(int[] order, int[] angleOffsets, Mulberry32 rnd)
        {
            var o = (int[])order.Clone();
            int n = o.Length;
            if (n < 2)
                return o;
            if (angleOffsets.Length > 1 && rnd.Next() < AngleMutationShare)
            {
                // a neighbouring angle refines, a random angle explores
                int pos = (int)(rnd.Next() * n), m = angleOffsets.Length;
                int cur = Array.IndexOf(angleOffsets, Decoder.OffsetOf(o[pos]));
                int next = rnd.Next() < 0.5 ? (cur + (rnd.Next() < 0.5 ? 1 : m - 1)) % m : (int)(rnd.Next() * m);
                o[pos] = Decoder.Encode(Decoder.TypeOf(o[pos]), angleOffsets[next]);
                return o;
            }
            if (rnd.Next() < 0.55)
            {
                for (int k = 0; k < 12; k++)
                {
                    int i = (int)(rnd.Next() * n), j = (int)(rnd.Next() * n);
                    if (o[i] != o[j])
                    {
                        (o[i], o[j]) = (o[j], o[i]);
                        break;
                    }
                }
            }
            else
            {
                int i = (int)(rnd.Next() * n);
                int j = Math.Max(0, Math.Min(n - 1, i + (int)Math.Floor((rnd.Next() - 0.5) * n * 0.6 + 0.5)));
                int x = o[i];
                if (i < j)
                    Array.Copy(o, i + 1, o, i, j - i);
                else if (j < i)
                    Array.Copy(o, j, o, j + 1, i - j);
                o[j] = x;
            }
            return o;
        }

        private sealed class Mulberry32
        {
            private uint _a;

            public Mulberry32(int seed)
            {
                _a = unchecked((uint)seed);
            }

            public double Next()
            {
                unchecked
                {
                    _a += 0x6D2B79F5;
                    uint t = (_a ^ (_a >> 15)) * (1 | _a);
                    t = (t + ((t ^ (t >> 7)) * (61 | t))) ^ t;
                    return (t ^ (t >> 14)) / 4294967296.0;
                }
            }
        }
    }
}

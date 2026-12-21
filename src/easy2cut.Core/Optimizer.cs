using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using easy2cut.Engine;
using easy2cut.Resources;

namespace easy2cut
{
    /// <summary>
    /// Cutting optimization for panel materials with guillotine cuts.
    /// <example>
    /// var result = new Optimizer(settings).Optimize(parts, sheets);
    /// </example>
    /// </summary>
    public sealed class Optimizer
    {
        private readonly OptimizationSettings _s;

        public Optimizer(OptimizationSettings settings)
        {
            _s = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public Task<OptimizationResult> OptimizeAsync(IEnumerable<Part> parts, IEnumerable<Sheet> sheets,
            IProgress<OptimizationProgress> progress = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            var p = parts.ToList();
            var s = sheets.ToList();
            return Task.Run(() => Optimize(p, s, progress, cancellationToken));
        }

        /// <summary>
        /// Runs the optimization. On cancellation (token) or when the time limit is reached, the best result found so far is returned.
        /// </summary>
        public OptimizationResult Optimize(IEnumerable<Part> parts, IEnumerable<Sheet> sheets,
            IProgress<OptimizationProgress> progress = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (parts == null) throw new ArgumentNullException(nameof(parts));
            if (sheets == null) throw new ArgumentNullException(nameof(sheets));
            var sw = Stopwatch.StartNew();

            var ctx = new Context(_s, parts.ToList(), sheets.ToList());

            int iterations = Math.Max(1, _s.Iterations);
            IterationResult best = null;
            object gate = new object();
            int done = 0;

            Action<int, ParallelLoopState> body = (i, state) =>
            {
                if (i > 0 && (cancellationToken.IsCancellationRequested ||
                              (_s.TimeLimit.HasValue && sw.Elapsed > _s.TimeLimit.Value)))
                {
                    state?.Stop();
                    return;
                }
                var r = ctx.RunIteration(i);
                int d;
                IterationResult snapshot;
                lock (gate)
                {
                    if (best == null || r.Score < best.Score - 1e-9 ||
                        (Math.Abs(r.Score - best.Score) <= 1e-9 && r.Iteration < best.Iteration))
                        best = r;
                    d = ++done;
                    snapshot = best;
                }
                progress?.Report(new OptimizationProgress
                {
                    Iteration = d,
                    TotalIterations = iterations,
                    BestSheetCount = snapshot.Layouts.Count,
                    BestUtilization = snapshot.Utilization,
                });
            };

            // Iteration 0 always (deterministic base solution), the rest in parallel if enabled
            body(0, null);
            if (iterations > 1)
            {
                if (_s.Parallel)
                    System.Threading.Tasks.Parallel.For(1, iterations, body);
                else
                    for (int i = 1; i < iterations; i++)
                    {
                        bool stop = false;
                        if (cancellationToken.IsCancellationRequested || (_s.TimeLimit.HasValue && sw.Elapsed > _s.TimeLimit.Value)) stop = true;
                        if (stop) break;
                        body(i, null);
                    }
            }

            var result = ctx.ToResult(best);
            result.IterationsDone = done;
            result.Duration = sw.Elapsed;
            return result;
        }

        // ------------------------------------------------------------------

        private sealed class IterationResult
        {
            public int Iteration;
            public List<RawLayout> Layouts;
            public int[] Remaining;
            public double Score;
            public double Utilization;
        }

        /// <summary>Prepared, immutable input data; shared by all iterations.</summary>
        private sealed class Context
        {
            private readonly OptimizationSettings _s;
            private readonly PartType[] _types;
            private readonly int[] _demand;
            private readonly SheetInfo[] _sheets;
            private readonly CutRules _rules;
            private readonly bool[] _directions;

            public Context(OptimizationSettings s, List<Part> parts, List<Sheet> sheets)
            {
                _s = s;
                if (s.KerfWidth < 0) throw new ArgumentException(Messages.KerfNegative);
                if (s.Mode == OptimizationMode.Strips && s.Stages < 1) throw new ArgumentException(Messages.StagesBelowOne);

                _rules = CutRules.From(s);

                bool firstHoriz = s.FirstCutDirection != FirstCutDirection.AlongWidth;
                _directions = s.Mode == OptimizationMode.Strips && s.FirstCutDirection != FirstCutDirection.Auto
                    ? new[] { firstHoriz } : new[] { firstHoriz, !firstHoriz };

                // Combine parts with equal dimensions and equal rotatability into types
                var map = new Dictionary<(int, int, bool), PartType>();
                var list = new List<PartType>();
                foreach (var p in parts)
                {
                    if (p == null || p.Quantity <= 0) continue;
                    if (p.Length <= 0 || p.Width <= 0)
                        throw new ArgumentException(string.Format(CultureInfo.CurrentCulture, Messages.PartSizeNotPositive, p.Id));
                    int sx = Units.ToInt(p.Length), sy = Units.ToInt(p.Width);
                    bool rot = p.CanRotate && sx != sy;
                    var key = (sx, sy, rot);
                    if (!map.TryGetValue(key, out var pt))
                    {
                        pt = new PartType { Index = list.Count, SX = sx, SY = sy, CanRotate = rot, Area = (long)sx * sy };
                        map[key] = pt;
                        list.Add(pt);
                    }
                    pt.Count += p.Quantity;
                    pt.Sources.Add(p);
                }
                _types = list.ToArray();
                _demand = _types.Select(t => t.Count).ToArray();

                var infos = new List<SheetInfo>();
                foreach (var sh in sheets)
                {
                    if (sh == null || sh.Quantity <= 0) continue;
                    if (sh.Length <= 0 || sh.Width <= 0)
                        throw new ArgumentException(string.Format(CultureInfo.CurrentCulture, Messages.SheetSizeNotPositive, sh.Id));
                    var raw = new IRect(0, 0, Units.ToInt(sh.Length), Units.ToInt(sh.Width));
                    int tsx = Units.ToInt(sh.TrimStartX), tex = Units.ToInt(sh.TrimEndX);
                    int tsy = Units.ToInt(sh.TrimStartY), tey = Units.ToInt(sh.TrimEndY);
                    var net = new IRect(tsx, tsy, raw.W - tsx - tex, raw.H - tsy - tey);
                    var defects = sh.Defects
                        .Select(d => new IRect(Units.ToInt(d.X), Units.ToInt(d.Y), Units.ToInt(d.SizeX), Units.ToInt(d.SizeY)))
                        .Where(d => !d.IsEmpty)
                        .ToArray();
                    infos.Add(new SheetInfo
                    {
                        Sheet = sh, Raw = raw, Net = net, Defects = defects,
                        Quantity = sh.Quantity, Priority = sh.Priority,
                    });
                }
                // sort stably by priority
                _sheets = infos.Select((x, i) => (x, i)).OrderBy(t => t.x.Priority).ThenBy(t => t.i).Select(t => t.x).ToArray();
                for (int i = 0; i < _sheets.Length; i++) _sheets[i].Index = i;
            }

            private FillParams MakeParams(int iteration, Random rng)
            {
                var p = new FillParams { Lookahead = Math.Max(0, _s.Lookahead) };
                if (iteration == 0) return p;
                p.Candidates = 3 + rng.Next(6);
                p.ThicknessBias = rng.NextDouble() * 0.8;
                p.Noise = 0.02 + rng.NextDouble() * 0.15;
                p.ExtraHeadTarget = 0.55 + rng.NextDouble() * 0.4;
                return p;
            }

            public IterationResult RunIteration(int iteration)
            {
                var rng = new Random(unchecked(_s.Seed * 7919 + iteration * 104729));
                var fp = MakeParams(iteration, rng);
                var filler = new Filler(_types, _rules, fp, rng);

                var inv = (int[])_demand.Clone();
                var stock = _sheets.Select(x => x.Quantity).ToArray();
                var useless = new bool[_sheets.Length];
                var plans = new List<SheetPlan>();
                var layouts = new List<RawLayout>();
                var builder = new LayoutBuilder(_rules, _s.CutSequence == CutSequence.AllStripsFirst);

                while (inv.Any(c => c > 0))
                {
                    int prio = int.MaxValue;
                    for (int i = 0; i < _sheets.Length; i++)
                        if (stock[i] > 0 && !useless[i]) prio = Math.Min(prio, _sheets[i].Priority);
                    if (prio == int.MaxValue) break;

                    // Utilization takes precedence; with equal part area the overall score decides
                    // (remnants by shape, number and length of cuts) – not the order of the variants.
                    SheetPlan best = null;
                    RawLayout bestLayout = null;
                    double bestUtil = -1, bestValue = double.NegativeInfinity;
                    for (int i = 0; i < _sheets.Length; i++)
                    {
                        if (stock[i] <= 0 || useless[i] || _sheets[i].Priority != prio) continue;
                        bool any = false;
                        foreach (bool dir in _directions)
                        {
                            var variants = SheetPlanner.Variants(filler, _sheets[i], inv, dir, fp.Lookahead, _s.ConsolidateRemnants);
                            foreach (var plan in variants)
                            {
                                if (plan.Placed <= 0) continue;
                                any = true;
                                double util = plan.Placed / (double)_sheets[i].Raw.Area;
                                if (util < bestUtil - 1e-12) continue;
                                var layout = builder.Build(plan);
                                double v = LayoutValue(layout) / _sheets[i].Raw.Area;
                                if (util > bestUtil + 1e-12 || v > bestValue + 1e-12)
                                {
                                    bestUtil = Math.Max(bestUtil, util); bestValue = v; best = plan; bestLayout = layout;
                                }
                            }
                        }
                        if (!any) useless[i] = true;   // nothing fits on it any more – will not get better later either
                    }
                    if (best == null) continue;

                    inv = best.InvAfter;
                    stock[best.Info.Index]--;
                    plans.Add(best);
                    layouts.Add(bestLayout);
                }

                // Score (mm², smaller = better)
                double unplaced = 0;
                for (int i = 0; i < inv.Length; i++) unplaced += inv[i] * (double)_types[i].Area;
                double sheetArea = 0, partArea = 0, value = 0;
                foreach (var l in layouts)
                {
                    sheetArea += l.Info.Raw.Area;
                    partArea += l.PartArea;
                    value += LayoutValue(l);
                }
                double score = (unplaced * 1000 + sheetArea) / S2 - value;

                return new IterationResult
                {
                    Iteration = iteration,
                    Layouts = layouts,
                    Remaining = inv,
                    Score = score,
                    Utilization = sheetArea > 0 ? partArea / sheetArea : 0,
                };
            }

            private const double S2 = Units.Scale * (double)Units.Scale;

            /// <summary>In the scoring, one cut costs as much as this area (mm²): setup, turning, aligning.</summary>
            private const double CutCost = 5000;

            /// <summary>Per mm of cut length (mm²): feed.</summary>
            private const double CutLengthCost = 2;

            /// <summary>
            /// Value of a sheet layout in mm² (larger = better): reusable remnants weighted by shape, minus cutting effort.
            /// The sheet area itself is not included – a sheet's layout is only compared with layouts of the same sheet,
            /// or subtracted from the consumed sheet area in the overall score.
            /// </summary>
            private double LayoutValue(RawLayout l)
                => _s.RemnantValue * l.RemnantQuality / S2 - l.Cuts.Count * CutCost - l.CutLength * CutLengthCost;

            public OptimizationResult ToResult(IterationResult it)
            {
                var result = new OptimizationResult { Score = it.Score };

                // remaining quantities per source part, to assign placements to the Part objects
                var left = _types.Select(t => t.Sources.Select(p => p.Quantity).ToArray()).ToArray();
                Part Take(int type)
                {
                    var l = left[type];
                    for (int i = 0; i < l.Length; i++)
                    {
                        if (l[i] <= 0) continue;
                        l[i]--;
                        return _types[type].Sources[i];
                    }
                    throw new InvalidOperationException("More parts placed than requested.");
                }

                var instanceCounter = new Dictionary<Sheet, int>();
                foreach (var raw in it.Layouts)
                {
                    var sheet = raw.Info.Sheet;
                    instanceCounter.TryGetValue(sheet, out int n);
                    instanceCounter[sheet] = n + 1;
                    result.Layouts.Add(raw.ToSheetLayout(sheet, n, Take));
                }
                PlanGrouping.Apply(result.Layouts);

                for (int t = 0; t < _types.Length; t++)
                    for (int i = 0; i < left[t].Length; i++)
                        if (left[t][i] > 0)
                            result.Unplaced.Add(new UnplacedPart { Part = _types[t].Sources[i], Count = left[t][i] });

                return result;
            }
        }
    }
}

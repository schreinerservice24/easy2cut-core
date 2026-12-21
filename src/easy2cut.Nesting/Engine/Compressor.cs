using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace easy2cut.Nesting.Engine
{
    /// <summary>
    /// Compacts a valid result: the last sheet is made shorter step by step, and parts may overlap at first. The overlaps are resolved with a
    /// weighted local search: pairs of parts that keep overlapping get a higher weight over time until one of them moves away. Parts are also
    /// moved from the last sheet to earlier sheets. The overlap is measured as the penetration depth into the no-fit polygon.
    /// </summary>
    internal sealed class Compressor
    {
        private const int MaxSweeps = 1500;
        private const int SweepsWithoutProgress = 250;
        private const double StartShrink = 0.01;
        private const double MinShrinkMm = 2;
        private const int MaxShrinkRounds = 40;
        private const int MaxTransfers = 12;

        private readonly NestContext _ctx;
        private readonly Random _rnd;
        private readonly Stopwatch _clock;
        private readonly double _deadlineMs;
        private readonly CancellationToken _cancel;

        /// <param name="ctx">Prepared parts and sheet of this nesting run.</param>
        /// <param name="seed">Start value of the random generator.</param>
        /// <param name="clock">Running clock of the whole search.</param>
        /// <param name="deadlineMs">Clock reading from which no new work is started; 0 = no limit</param>
        /// <param name="cancel">Stops the compression early.</param>
        public Compressor(NestContext ctx, int seed, Stopwatch clock, double deadlineMs, CancellationToken cancel = default)
        {
            _ctx = ctx;
            _rnd = new Random(seed);
            _clock = clock;
            _deadlineMs = deadlineMs;
            _cancel = cancel;
        }

        private bool Expired => _cancel.IsCancellationRequested || (_deadlineMs > 0 && _clock.Elapsed.TotalMilliseconds >= _deadlineMs);

        private struct Item
        {
            public Orientation O;
            public double X, Y;
        }

        private sealed class Candidate
        {
            public Orientation O;
            public double X, Y, Cost;
        }

        public List<List<Placed>> Run(List<List<Placed>> input)
        {
            var sheets = input.Select(s => s.Select(p => new Item { O = p.O, X = p.X, Y = p.Y }).ToArray()).ToList();
            EliminateLastSheet(sheets);
            ShrinkLast(sheets);
            var tried = new HashSet<int>();
            for (int t = 0; t < MaxTransfers && sheets.Count > 1 && !Expired; t++)
            {
                if (!TransferOne(sheets, tried))
                    break;
                EliminateLastSheet(sheets);
                ShrinkLast(sheets);
            }
            return sheets.Select(s => s.Select(p => new Placed(p.O, p.X, p.Y)).ToList()).ToList();
        }

        private static double Extent(Item[] items) => items.Max(i => i.X + i.O.W);

        private void EliminateLastSheet(List<Item[]> sheets)
        {
            while (sheets.Count > 1 && !Expired)
            {
                var last = sheets[sheets.Count - 1];
                double lastArea = last.Sum(p => _ctx.Types[p.O.Type].Area);
                bool done = false;
                for (int s = sheets.Count - 2; s >= 0 && !done; s--)
                {
                    if (sheets[s].Sum(p => _ctx.Types[p.O.Type].Area) + lastArea > _ctx.Usable)
                        continue;
                    var merged = sheets[s].Concat(last).ToArray();
                    if (Separate(merged, _ctx.W))
                    {
                        sheets[s] = merged;
                        sheets.RemoveAt(sheets.Count - 1);
                        done = true;
                    }
                }
                if (!done)
                    return;
            }
        }

        private void ShrinkLast(List<Item[]> sheets)
        {
            var items = sheets[sheets.Count - 1];
            double length = Extent(items), shrink = StartShrink;
            for (int round = 0; round < MaxShrinkRounds && shrink * length >= MinShrinkMm && !Expired; round++)
            {
                double target = length * (1 - shrink);
                var trial = (Item[])items.Clone();
                bool possible = true;
                for (int i = 0; i < trial.Length; i++)
                {
                    double maxX = target - trial[i].O.W;
                    if (maxX < _ctx.MarginOf(trial[i].O))
                    {
                        possible = false;
                        break;
                    }
                    if (trial[i].X > maxX)
                        trial[i].X = maxX;
                }
                if (possible && Separate(trial, target + _ctx.Margin + _ctx.Tol))
                {
                    items = trial;
                    length = Math.Min(target, Extent(trial));
                }
                else
                {
                    shrink *= 0.6;
                }
            }
            sheets[sheets.Count - 1] = items;
        }

        /// <summary>Moves the part that determines the length of the last sheet to an earlier sheet.</summary>
        private bool TransferOne(List<Item[]> sheets, HashSet<int> tried)
        {
            var last = sheets[sheets.Count - 1];
            foreach (int i in Enumerable.Range(0, last.Length).OrderByDescending(k => last[k].X + last[k].O.W).Take(6))
            {
                int type = last[i].O.Type;
                if (!tried.Add(type))
                    continue;
                for (int s = sheets.Count - 2; s >= 0; s--)
                {
                    if (sheets[s].Sum(p => _ctx.Types[p.O.Type].Area) + _ctx.Types[type].Area > _ctx.Usable)
                        continue;
                    var merged = sheets[s].Concat(new[] { last[i] }).ToArray();
                    if (Separate(merged, _ctx.W))
                    {
                        sheets[s] = merged;
                        var rest = last.Where((_, k) => k != i).ToArray();
                        if (rest.Length == 0)
                            sheets.RemoveAt(sheets.Count - 1);
                        else
                            sheets[sheets.Count - 1] = rest;
                        tried.Clear();
                        return true;
                    }
                }
            }
            return false;
        }

        private bool Bounds(Orientation o, double length, out double x1, out double y1)
        {
            double m = _ctx.MarginOf(o);
            x1 = length - m - o.W;
            y1 = _ctx.H - m - o.H;
            return x1 >= m - 1e-9 && y1 >= m - 1e-9;
        }

        private double PairDepth(in Item a, Orientation o, double x, double y)
        {
            double reach = _ctx.Gap * 1.1 + 2;
            if (x >= a.X + a.O.W + reach || a.X >= x + o.W + reach || y >= a.Y + a.O.H + reach || a.Y >= y + o.H + reach)
                return 0;
            var e = _ctx.GetRelation(a.O, o);
            double u = x - (a.X + e.Dx), v = y - (a.Y + e.Dy);
            return e.Field.Penetration(e.Mi[0] * u + e.Mi[1] * v + e.Cx, e.Mi[2] * u + e.Mi[3] * v + e.Cy);
        }

        private double Cost(Item[] items, double[,] weight, int i, Orientation o, double x, double y, double stop)
        {
            double sum = 0;
            for (int j = 0; j < items.Length; j++)
            {
                if (j == i)
                    continue;
                double d = PairDepth(items[j], o, x, y);
                if (d > 0)
                {
                    sum += weight[i, j] * d;
                    if (sum >= stop)
                        return sum;
                }
            }
            return sum;
        }

        /// <summary>Resolves all overlaps within the length <c>length</c>; true if this succeeded and the placement holds when checked against the true contours.</summary>
        private bool Separate(Item[] items, double length)
        {
            int n = items.Length;
            var weight = new double[n, n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    weight[i, j] = 1;

            for (int i = 0; i < n; i++)
            {
                if (!Bounds(items[i].O, length, out double x1, out double y1))
                    return false;
                double m = _ctx.MarginOf(items[i].O);
                items[i].X = Math.Max(m, Math.Min(x1, items[i].X));
                items[i].Y = Math.Max(m, Math.Min(y1, items[i].Y));
            }

            double bestTotal = double.PositiveInfinity;
            int idle = 0;
            for (int sweep = 0; sweep < MaxSweeps && !Expired; sweep++)
            {
                var overlap = new double[n, n];
                double total = 0, max = 0;
                var involved = new HashSet<int>();
                for (int i = 0; i < n; i++)
                    for (int j = i + 1; j < n; j++)
                    {
                        double d = PairDepth(items[i], items[j].O, items[j].X, items[j].Y);
                        overlap[i, j] = overlap[j, i] = d;
                        if (d > 0)
                        {
                            total += d;
                            if (d > max)
                                max = d;
                            involved.Add(i);
                            involved.Add(j);
                        }
                    }
                if (total == 0)
                    return Verified(items);
                if (total < bestTotal * 0.995)
                {
                    bestTotal = total;
                    idle = 0;
                }
                else if (++idle >= SweepsWithoutProgress)
                {
                    return false;
                }

                for (int i = 0; i < n; i++)
                    for (int j = i + 1; j < n; j++)
                    {
                        double f = overlap[i, j] > 0 ? 1.2 + 0.8 * overlap[i, j] / max : 0.95;
                        weight[i, j] = weight[j, i] = Math.Max(1, weight[i, j] * f);
                    }

                foreach (int i in involved.OrderBy(_ => _rnd.Next()))
                    Move(items, weight, i, length);
            }
            return false;
        }

        private bool Verified(Item[] items)
        {
            var placed = new List<Placed>(items.Length);
            foreach (var it in items)
            {
                if (!GapCheck.GuardOk(_ctx, placed, it.O, it.X, it.Y))
                    return false;
                placed.Add(new Placed(it.O, it.X, it.Y));
            }
            return true;
        }

        private void Move(Item[] items, double[,] weight, int i, double length)
        {
            var cur = items[i];
            double curCost = Cost(items, weight, i, cur.O, cur.X, cur.Y, double.PositiveInfinity);
            if (curCost <= 0)
                return;

            var orients = _ctx.Types[cur.O.Type].Orients;
            var tryOrients = new List<Orientation> { cur.O };
            int at = orients.IndexOf(cur.O);
            if (orients.Count > 1)
            {
                tryOrients.Add(orients[(at + 1) % orients.Count]);
                tryOrients.Add(orients[(at - 1 + orients.Count) % orients.Count]);
                for (int k = 0; k < 2; k++)
                    tryOrients.Add(orients[_rnd.Next(orients.Count)]);
            }

            var top = new List<Candidate> { new Candidate { O = cur.O, X = cur.X, Y = cur.Y, Cost = curCost } };
            void Consider(Orientation o, double x, double y, double x1, double y1)
            {
                double rand = _ctx.MarginOf(o);
                x = Math.Max(rand, Math.Min(x1, x));
                y = Math.Max(rand, Math.Min(y1, y));
                double worst = top.Count < 3 ? double.PositiveInfinity : top[top.Count - 1].Cost;
                double c = Cost(items, weight, i, o, x, y, worst);
                if (c >= worst)
                    return;
                top.Add(new Candidate { O = o, X = x, Y = y, Cost = c });
                top.Sort((a, b) => a.Cost.CompareTo(b.Cost));
                if (top.Count > 3)
                    top.RemoveAt(3);
            }

            foreach (var o in tryOrients.Distinct())
            {
                if (!Bounds(o, length, out double x1, out double y1))
                    continue;
                double m = _ctx.MarginOf(o);
                for (int k = 0; k < 16; k++)
                    Consider(o, m + _rnd.NextDouble() * (x1 - m), m + _rnd.NextDouble() * (y1 - m), x1, y1);
                for (int k = 0; k < 10; k++)
                    Consider(o, cur.X + (_rnd.NextDouble() - 0.5) * 240, cur.Y + (_rnd.NextDouble() - 0.5) * 240, x1, y1);
                // contact points at the parts this part currently overlaps
                for (int j = 0; j < items.Length; j++)
                {
                    if (j == i || PairDepth(items[j], cur.O, cur.X, cur.Y) <= 0)
                        continue;
                    var e = _ctx.GetRelation(items[j].O, o);
                    var c = e.Field.Candidates;
                    int count = c.Length / 2;
                    if (count == 0)
                        continue;
                    double bx = items[j].X + e.Dx, by = items[j].Y + e.Dy;
                    for (int k = 0; k < 6; k++)
                    {
                        int pick = _rnd.Next(count);
                        double u = c[2 * pick] - e.Cx, v = c[2 * pick + 1] - e.Cy;
                        Consider(o, e.M[0] * u + e.M[1] * v + bx, e.M[2] * u + e.M[3] * v + by, x1, y1);
                    }
                }
            }

            Candidate best = null;
            foreach (var c in top)
            {
                Refine(items, weight, i, c, length);
                if (best == null || c.Cost < best.Cost)
                    best = c;
            }
            if (best.Cost < curCost)
                items[i] = new Item { O = best.O, X = best.X, Y = best.Y };
        }

        private void Refine(Item[] items, double[,] weight, int i, Candidate c, double length)
        {
            if (!Bounds(c.O, length, out double x1, out double y1))
                return;
            double m = _ctx.MarginOf(c.O), step = 16;
            for (int it = 0; it < 60 && step >= 0.1 && c.Cost > 0; it++)
            {
                bool better = false;
                foreach (var (dx, dy) in new[] { (step, 0.0), (-step, 0.0), (0.0, step), (0.0, -step) })
                {
                    double x = Math.Max(m, Math.Min(x1, c.X + dx)), y = Math.Max(m, Math.Min(y1, c.Y + dy));
                    double cost = Cost(items, weight, i, c.O, x, y, c.Cost);
                    if (cost < c.Cost)
                    {
                        c.X = x;
                        c.Y = y;
                        c.Cost = cost;
                        better = true;
                        break;
                    }
                }
                if (!better)
                    step /= 2;
            }
        }
    }
}

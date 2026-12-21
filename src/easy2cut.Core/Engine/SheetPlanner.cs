using System;
using System.Collections.Generic;
using System.Linq;

namespace easy2cut.Engine
{
    internal sealed class SheetInfo
    {
        public int Index;
        public Sheet Sheet;
        public IRect Raw;
        public IRect Net;
        public IRect[] Defects;
        public int Quantity;
        public int Priority;
    }

    internal sealed class SheetPlan
    {
        public SheetInfo Info;
        public ContainerNode Root;
        public bool FirstHoriz;
        public long Placed;
        public int[] InvAfter;
    }

    /// <summary>
    /// Plans a single sheet: optionally variable head cuts, then staged filling per segment.
    /// </summary>
    internal static class SheetPlanner
    {
        public static SheetPlan Plan(Filler f, SheetInfo s, int[] inv, bool firstHoriz, int look)
        {
            f.Defects = s.Defects;
            var plan = new SheetPlan { Info = s, FirstHoriz = firstHoriz };
            IRect net = s.Net;
            if (net.IsEmpty) return Empty(plan, inv, net, firstHoriz);

            var rules = f.Rules;
            if (!rules.TooLong(net.Extent(firstHoriz)))
            {
                var copy = (int[])inv.Clone();
                plan.Root = f.Fill(net, firstHoriz, 1, copy, look);
                plan.Placed = plan.Root.Placed;
                plan.InvAfter = copy;
                return plan;
            }

            // Sheet too long for the saw: head cuts across the first stage.
            bool h = !firstHoriz;
            if (rules.TooLong(s.Raw.Extent(h))) return Empty(plan, inv, net, firstHoriz); // the head cut would be too long as well

            // Head cuts do not trim: the first/last segment still carries the edge trim; its cuts become correspondingly longer.
            var margins = new EdgeMargins { Start = net.StackStart(h) - s.Raw.StackStart(h), End = s.Raw.StackEnd(h) - net.StackEnd(h) };
            var seg = BuildSegments(f, net, firstHoriz, net.StackStart(h), inv, look, margins);
            var head = new ContainerNode { Slot = net, Horiz = h, Level = 0, IsHead = true, Placed = seg.Placed };
            head.Slices.AddRange(seg.Slices);
            plan.Root = head;
            plan.Placed = seg.Placed;
            plan.InvAfter = seg.Inv ?? (int[])inv.Clone();
            return plan;
        }

        /// <summary>
        /// Returns the normal plan and, where sensible, variants with a consolidated remnant:
        /// <list type="bullet">
        /// <item>Consolidate: cross cut (head cut) directly behind the longest strip; the strip ends become one remnant.</item>
        /// <item>Compact (only if all remaining parts fit on the sheet): arrange the parts on the shortest possible length.</item>
        /// </list>
        /// The caller decides which variant is taken based on the score.
        /// All variants are then normalized: pass-through stages resolved, equal slices placed next to each other
        /// (does not change the score).
        /// </summary>
        public static List<SheetPlan> Variants(Filler f, SheetInfo s, int[] inv, bool firstHoriz, int look, bool consolidate)
        {
            var list = BuildVariants(f, s, inv, firstHoriz, look, consolidate);
            foreach (var plan in list) CutTree.MergePassThroughs(f.Rules, plan.Root);
            if (s.Defects.Length == 0)
                foreach (var plan in list) CutTree.GroupEqualSlices(plan.Root);
            return list;
        }

        private static List<SheetPlan> BuildVariants(Filler f, SheetInfo s, int[] inv, bool firstHoriz, int look, bool consolidate)
        {
            var plain = Plan(f, s, inv, firstHoriz, look);
            var list = new List<SheetPlan> { plain };
            // With head cuts (sheet longer than the saw) BuildSegments already places the last head cut behind the longest part.
            if (!consolidate || f.Rules.MinRemnant <= 0 || plain.Placed <= 0 || plain.Root.IsHead) return list;

            var c = Consolidate(f.Rules, s, (ContainerNode)CutTree.Clone(plain.Root), plain.Placed, plain.InvAfter, firstHoriz);
            if (c != null) list.Add(c);

            if (plain.InvAfter.All(x => x <= 0))
            {
                var k = Compact(f, s, inv, firstHoriz, look, plain);
                if (k != null) list.Add(k);
            }
            return list;
        }

        /// <summary>
        /// Places a cross cut across the whole sheet behind the furthest-reaching part. Only if a reusable remnant results
        /// behind it – otherwise the cut would just be a trim cut and belongs to the strip.
        /// </summary>
        private static SheetPlan Consolidate(CutRules rules, SheetInfo s, ContainerNode root, long placed, int[] invAfter, bool firstHoriz)
        {
            bool h = !firstHoriz;
            IRect net = s.Net;
            if (rules.TooLong(s.Raw.Extent(h))) return null;           // cross cut would be too long for the saw
            if (net.Extent(h) < rules.MinRemnant) return null;         // remnant would be too narrow

            int start = net.StackStart(h), total = net.Extent(!h);
            int used = CutTree.UsedEnd(root, h) - start;
            if (used <= 0) return null;
            used = CutTree.AdjustForMinWaste(rules, root, h, start, used, total);
            int rest = total - used - rules.Kerf - rules.HeadCutTrim;     // the remnant may be trimmed again after the head cut
            if (!rules.IsRemnant(rest, net.Extent(h))) return null;

            CutTree.Clip(root, start + used, h);
            var head = new ContainerNode { Slot = net, Horiz = h, Level = 0, IsHead = true, Placed = placed };
            head.Slices.Add(new Slice(start, used, root));
            return new SheetPlan { Info = s, Root = head, FirstHoriz = firstHoriz, Placed = placed, InvAfter = (int[])invAfter.Clone() };
        }

        /// <summary>
        /// Last sheet: finds the shortest length (in the direction of the strip ends) on which all parts still fit,
        /// so that the largest possible remnant in one piece remains behind it.
        /// </summary>
        private static SheetPlan Compact(Filler f, SheetInfo s, int[] inv, bool firstHoriz, int look, SheetPlan plain)
        {
            bool h = !firstHoriz;
            IRect net = s.Net;
            int start = net.StackStart(h);
            int hi = CutTree.UsedEnd(plain.Root, h) - start;              // this length is certainly enough (normal plan)
            int cross = net.Extent(h);
            if (cross <= 0) return null;
            int lo = (int)Math.Min(hi, plain.Placed / cross);       // shorter is mathematically impossible

            ContainerNode bestRoot = null;
            int[] bestInv = null;
            int bestUsed = hi;
            for (int step = 0; step < 7 && hi - lo > 10 * Units.Scale; step++)
            {
                int mid = lo + (hi - lo) / 2;
                var copy = (int[])inv.Clone();
                var root = f.Fill(IRect.Slice(net, h, start, mid), firstHoriz, 1, copy, look);
                if (root.Placed >= plain.Placed && copy.All(x => x <= 0))
                {
                    int used = CutTree.UsedEnd(root, h) - start;
                    if (used < bestUsed) { bestRoot = root; bestInv = copy; bestUsed = used; }
                    hi = Math.Min(mid, used);
                }
                else lo = mid;
            }
            if (bestRoot == null) return null;

            // Filling ran only in the shortened area: relate it to the full sheet and finish as when consolidating.
            return Consolidate(f.Rules, s, bestRoot, bestRoot.Placed, bestInv, firstHoriz);
        }

        private static SheetPlan Empty(SheetPlan plan, int[] inv, IRect net, bool firstHoriz)
        {
            plan.Root = new ContainerNode { Slot = net, Horiz = firstHoriz, Level = 1 };
            plan.Placed = 0;
            plan.InvAfter = (int[])inv.Clone();
            return plan;
        }

        /// <summary>Edge trim at start and end in the stacking direction of the segments.</summary>
        private struct EdgeMargins
        {
            public int Start, End;
        }

        private sealed class SegResult
        {
            public List<Slice> Slices = new List<Slice>();
            public long Placed;
            public int Used;
            public int[] Inv;
        }

        /// <summary>
        /// Creates segments (≤ maxCut) starting at <paramref name="pos"/>. The head cut position is variable:
        /// the segment is filled tentatively and the head cut is placed directly behind the furthest-reaching
        /// part. Several target lengths are compared.
        /// The first segment is planned shorter by the not yet trimmed edge trim (its cuts run through it),
        /// every further one by the trim after head cut; if a segment reaches the end, the same applies to the edge trim there.
        /// Between two segments lie the kerf and the trim after head cut.
        /// </summary>
        private static SegResult BuildSegments(Filler f, IRect net, bool firstHoriz, int pos, int[] inv, int look, EdgeMargins margins)
        {
            bool h = !firstHoriz;           // stacking direction of the segments
            int end = net.StackEnd(h);
            int rem = end - pos;
            var empty = new SegResult { Inv = (int[])inv.Clone() };
            if (rem <= 0) return empty;

            int limit = f.Rules.MaxCut - (pos == net.StackStart(h) ? margins.Start : f.Rules.HeadCutTrim);   // maximum segment length in the net area
            var targets = new List<int>();
            if (rem + margins.End <= limit)
            {
                targets.Add(rem);
            }
            else
            {
                int kerf = f.Rules.Kerf;
                void Add(int t) { if (t > 0 && t <= limit && !targets.Contains(t)) targets.Add(t); }
                Add(limit);
                int k = (int)Math.Ceiling((rem + kerf) / (double)(limit + kerf));
                Add((rem - (k - 1) * kerf) / k);                       // divided evenly
                if (f.Params.ExtraHeadTarget > 0) Add((int)(limit * f.Params.ExtraHeadTarget));

                // Segment lengths that result from the parts: n parts in a row including kerfs.
                // Prefers the dimensions with the largest part area and the lengths that make best use of the limit.
                var dims = f.DimsAlong(inv, alongX: !h);
                var multiples = new List<(int len, long area)>();
                foreach (var kv in dims)
                {
                    int d = kv.Key;
                    int n = (limit + kerf) / (d + kerf);
                    if (n <= 0) continue;
                    multiples.Add((n * d + (n - 1) * kerf, kv.Value));
                }
                foreach (var m in multiples.OrderByDescending(m => m.area).Take(3)) Add(m.len);
                foreach (var m in multiples.OrderByDescending(m => m.len).Take(3)) Add(m.len);
            }

            SegResult best = null;
            foreach (int target in targets)
            {
                int T = Math.Min(target, rem);
                var copy = (int[])inv.Clone();
                var seg = f.Fill(IRect.Slice(net, h, pos, T), firstHoriz, 1, copy, look);
                if (seg.Placed <= 0) continue;

                int used = CutTree.UsedEnd(seg, h) - pos;
                if (used <= 0) continue;
                used = CutTree.AdjustForMinWaste(f.Rules, seg, h, pos, used, T);
                int after = rem - used;
                if (!f.Rules.WasteOk(after)) used = T;               // remaining strip would be too narrow -> do not shorten
                if (used > T || !f.Rules.WasteOk(rem - used)) continue;
                if (used < T) CutTree.Clip(seg, pos + used, h);

                var r = new SegResult { Placed = seg.Placed, Used = used };
                r.Slices.Add(new Slice(pos, used, seg));
                int next = pos + used + f.Rules.Kerf + f.Rules.HeadCutTrim;
                if (next < end)
                {
                    var sub = BuildSegments(f, net, firstHoriz, next, copy, look, margins);
                    r.Slices.AddRange(sub.Slices);
                    r.Placed += sub.Placed;
                    r.Used += sub.Used;
                    copy = sub.Inv;
                }
                r.Inv = copy;

                if (best == null || r.Placed > best.Placed || (r.Placed == best.Placed && Cost(r) < Cost(best)))
                    best = r;
            }
            return best ?? empty;
        }

        /// <summary>With equal part area: fewer head cuts and shorter used length (= larger remnant in one piece) is better.</summary>
        private static long Cost(SegResult r) => r.Used + r.Slices.Count * (long)HeadCutPenalty;

        /// <summary>An additional head cut "costs" as much as 150 mm of sheet length.</summary>
        private const int HeadCutPenalty = 150 * Units.Scale;
    }
}

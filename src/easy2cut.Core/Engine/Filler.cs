using System;
using System.Collections.Generic;

namespace easy2cut.Engine
{
    /// <summary>Parameters of one optimization pass (varied per iteration).</summary>
    internal sealed class FillParams
    {
        public int Candidates = 6;        // how many alternatives are evaluated per decision
        public double ThicknessBias = 0.2; // preference for thick strips (= large parts first)
        public double Noise = 0;          // random share in the scoring
        public int Lookahead = 1;
        public double ExtraHeadTarget = 0; // additional head cut target position (fraction of MaxCutLength)
    }

    /// <summary>
    /// Fills areas recursively with parts (staged guillotine).
    /// Each stage divides its area into slices by parallel cuts; the slice thickness
    /// results from a part dimension ("leading part") and is then shortened to the actual content.
    /// </summary>
    internal sealed class Filler
    {
        private readonly PartType[] _types;
        private readonly CutRules _r;
        private readonly FillParams _p;
        private readonly Random _rng;

        public IRect[] Defects = new IRect[0];

        public Filler(PartType[] types, CutRules rules, FillParams p, Random rng)
        {
            _types = types; _r = rules; _p = p; _rng = rng;
        }

        public CutRules Rules => _r;
        public FillParams Params => _p;
        public Random Rng => _rng;

        /// <summary>
        /// Fills <paramref name="region"/> with cuts of stage <paramref name="level"/>.
        /// <paramref name="inv"/> is reduced by the placed parts.
        /// </summary>
        public ContainerNode Fill(IRect region, bool horiz, int level, int[] inv, int look)
            => Fill(region, horiz, level, inv, look, false);

        /// <param name="region">Area to fill.</param>
        /// <param name="horiz">Direction of the cuts of this stage.</param>
        /// <param name="level">Stage of the cuts.</param>
        /// <param name="inv">Remaining quantity per part type; reduced by the placed parts.</param>
        /// <param name="look">Lookahead depth.</param>
        /// <param name="isFullSliceOfParent">The area is the complete area of the parent area (only the direction changed).
        /// It must then not be passed on again completely as a sub-area – otherwise endless switching.</param>
        private ContainerNode Fill(IRect region, bool horiz, int level, int[] inv, int look, bool isFullSliceOfParent)
        {
            var node = new ContainerNode { Slot = region, Horiz = horiz, Level = level };
            int start = region.StackStart(horiz);
            int end = region.StackEnd(horiz);
            int extent = region.Extent(horiz);
            if (extent <= 0 || end <= start) return node;
            if (_r.TooLong(extent)) return node; // the saw cannot make this cut

            int pos = start;
            var cands = new List<int>();
            while (pos < end)
            {
                int rem = end - pos;
                Candidates(extent, rem, level, horiz, inv, cands);
                if (cands.Count == 0) break; // geometrically nothing fits any more

                double bestScore = double.NegativeInfinity;
                Node bestChild = null;
                int bestT = 0;
                long bestVal = 0;
                int[] bestInv = null;
                int positives = 0, tries = 0;
                int maxTries = look <= 0 ? 3 : _p.Candidates * 2; // limits effort for blocked areas (e.g. defects)
                int maxT = 0;
                foreach (int c in cands) if (c > maxT) maxT = c;

                foreach (int t in cands)
                {
                    if (!_r.WasteOk(rem - t)) continue;
                    if (++tries > maxTries && positives > 0) break;
                    if (tries > maxTries * 2) break;
                    IRect slot = IRect.Slice(region, horiz, pos, t);

                    Node child;
                    long val;
                    int[] invAfter;

                    // 1) part that fills the slice exactly (or, in the last stage, with a recut)
                    bool last = level >= _r.MaxLevel;
                    var leaf = BestLeaf(slot, horiz, t, extent, inv, exactOnly: !last);
                    if (leaf != null && (last || leaf.SX * (long)leaf.SY == slot.Area))
                    {
                        child = leaf;
                        val = (long)leaf.SX * leaf.SY;
                        invAfter = (int[])inv.Clone();
                        invAfter[leaf.Type]--;
                    }
                    else if (last)
                    {
                        continue;
                    }
                    else
                    {
                        // 2) slice as an area of the next stage
                        bool full = pos == start && t == end - start;
                        if (full && isFullSliceOfParent) continue;
                        invAfter = (int[])inv.Clone();
                        var c = Fill(slot, !horiz, level + 1, invAfter, Math.Max(0, look - 1), full);
                        child = c;
                        val = c.Placed;
                    }

                    if (val <= 0) continue;
                    positives++;

                    double eff = val / (double)((long)t * extent);
                    double score = eff + _p.ThicknessBias * t / maxT;
                    if (_p.Noise > 0) score += _p.Noise * _rng.NextDouble();

                    if (score > bestScore)
                    {
                        bestScore = score; bestChild = child; bestT = t; bestVal = val; bestInv = invAfter;
                    }

                    if (look <= 0) break;                    // fast mode: first hit
                    if (positives >= _p.Candidates) break;
                }

                if (bestChild == null)
                {
                    // Nothing placeable – possibly a defect is blocking: continue behind it
                    if (!TrySkipDefect(region, horiz, pos, end, out int skipTo)) break;
                    node.Slices.Add(new Slice(pos, skipTo - pos, new WasteNode { Slot = IRect.Slice(region, horiz, pos, skipTo - pos) }));
                    pos = skipTo + _r.Kerf;
                    continue;
                }

                // Take over the selected slice. With lookahead, rebuild the sub-area with full depth.
                if (look > 0 && bestChild is ContainerNode)
                {
                    IRect slot = IRect.Slice(region, horiz, pos, bestT);
                    var rebuilt = Fill(slot, !horiz, level + 1, inv, look, pos == start && bestT == end - start);
                    if (rebuilt.Placed >= bestVal)
                    {
                        bestChild = rebuilt; bestVal = rebuilt.Placed;
                    }
                    else
                    {
                        // rebuild was worse (rare) – keep the original variant
                        Array.Copy(bestInv, inv, inv.Length);
                    }
                }
                else
                {
                    Array.Copy(bestInv, inv, inv.Length);
                }

                if (bestChild is ContainerNode content) bestT = FitToContent(content, horiz, pos, bestT, end);
                node.Slices.Add(new Slice(pos, bestT, bestChild));
                node.Placed += bestVal;
                pos += bestT;
                if (pos < end) pos += _r.Kerf;
            }
            return node;
        }

        /// <summary>
        /// The slice thickness results from the actual content: if no part reaches the end of the slice
        /// (e.g. because the leading part was replaced by others during lookahead), the slice is shortened.
        /// The space is then available to the following slices instead of ending up as recut waste in the slice.
        /// </summary>
        private int FitToContent(ContainerNode content, bool horiz, int pos, int t, int end)
        {
            int used = CutTree.UsedEnd(content, horiz) - pos;
            if (used <= 0 || used >= t) return t;
            used = CutTree.AdjustForMinWaste(_r, content, horiz, pos, used, t);
            if (used >= t || !_r.WasteOk(end - pos - used)) return t;
            CutTree.Clip(content, pos + used, horiz);
            return used;
        }

        /// <summary>Possible slice thicknesses (descending), derived from the dimensions of the available parts.</summary>
        private void Candidates(int extent, int rem, int level, bool horiz, int[] inv, List<int> result)
        {
            result.Clear();
            bool last = level >= _r.MaxLevel;
            for (int i = 0; i < _types.Length; i++)
            {
                if (inv[i] <= 0) continue;
                var pt = _types[i];
                for (int r = 0; r < 2; r++)
                {
                    if (r == 1 && !pt.CanRotate) break;
                    int sx = r == 0 ? pt.SX : pt.SY;
                    int sy = r == 0 ? pt.SY : pt.SX;
                    int along = horiz ? sy : sx;
                    int cross = horiz ? sx : sy;
                    if (along > rem || cross > extent) continue;
                    if (last && !LeafCrossOk(extent, cross)) continue;
                    if (!result.Contains(along)) result.Add(along);
                }
            }
            result.Sort((a, b) => b.CompareTo(a));

            // slight random variation of the order
            if (_p.Noise > 0 && result.Count > 1)
            {
                for (int i = 0; i < result.Count - 1; i++)
                {
                    if (_rng.NextDouble() < _p.Noise)
                    {
                        int tmp = result[i]; result[i] = result[i + 1]; result[i + 1] = tmp;
                    }
                }
            }
        }

        private bool LeafCrossOk(int extent, int cross) => _r.RecutOk(extent - cross);

        /// <summary>Best single part with dimension <paramref name="t"/> in stacking direction for this slot.</summary>
        private PartNode BestLeaf(IRect slot, bool horiz, int t, int extent, int[] inv, bool exactOnly)
        {
            PartNode best = null;
            int bestCross = -1;
            for (int i = 0; i < _types.Length; i++)
            {
                if (inv[i] <= 0) continue;
                var pt = _types[i];
                for (int r = 0; r < 2; r++)
                {
                    if (r == 1 && !pt.CanRotate) break;
                    int sx = r == 0 ? pt.SX : pt.SY;
                    int sy = r == 0 ? pt.SY : pt.SX;
                    int along = horiz ? sy : sx;
                    int cross = horiz ? sx : sy;
                    if (along != t || cross > extent || cross <= bestCross) continue;
                    if (exactOnly ? cross != extent : !LeafCrossOk(extent, cross)) continue;
                    var rect = new IRect(slot.X, slot.Y, sx, sy);
                    if (HitsDefect(rect)) continue;
                    bestCross = cross;
                    best = new PartNode { Slot = slot, Type = i, Rotated = r == 1, SX = sx, SY = sy };
                }
            }
            return best;
        }

        /// <summary>
        /// Dimensions of the available parts in X or Y direction (including rotated), with the respective total area.
        /// </summary>
        public Dictionary<int, long> DimsAlong(int[] inv, bool alongX)
        {
            var d = new Dictionary<int, long>();
            for (int i = 0; i < _types.Length; i++)
            {
                if (inv[i] <= 0) continue;
                var pt = _types[i];
                for (int r = 0; r < 2; r++)
                {
                    if (r == 1 && !pt.CanRotate) break;
                    int dim = alongX ? (r == 0 ? pt.SX : pt.SY) : (r == 0 ? pt.SY : pt.SX);
                    d.TryGetValue(dim, out long a);
                    d[dim] = a + pt.Area * inv[i];
                }
            }
            return d;
        }

        public bool HitsDefect(IRect r)
        {
            for (int i = 0; i < Defects.Length; i++)
                if (Defects[i].Intersects(r)) return true;
            return false;
        }

        /// <summary>Finds the next defect in the remaining area and returns the position directly behind it.</summary>
        private bool TrySkipDefect(IRect region, bool horiz, int pos, int end, out int skipTo)
        {
            skipTo = 0;
            if (Defects.Length == 0) return false;
            IRect band = IRect.Slice(region, horiz, pos, end - pos);
            int best = int.MaxValue;
            foreach (var d in Defects)
            {
                if (!d.Intersects(band)) continue;
                int dEnd = d.StackEnd(horiz);
                if (dEnd > pos && dEnd < best) best = dEnd;
            }
            if (best == int.MaxValue || best >= end) return false;
            skipTo = best;
            return true;
        }
    }
}

using System;
using System.Collections.Generic;

namespace easy2cut.Engine
{
    /// <summary>Operations on the cut tree (copying, extent of the content, clipping).</summary>
    internal static class CutTree
    {
        public static Node Clone(Node n)
        {
            switch (n)
            {
                case PartNode p: return new PartNode { Slot = p.Slot, Type = p.Type, Rotated = p.Rotated, SX = p.SX, SY = p.SY };
                case ContainerNode c:
                    var copy = new ContainerNode { Slot = c.Slot, Horiz = c.Horiz, Level = c.Level, IsHead = c.IsHead, Placed = c.Placed };
                    foreach (var sl in c.Slices) copy.Slices.Add(new Slice(sl.Offset, sl.Thickness, Clone(sl.Child)));
                    return copy;
                default: return new WasteNode { Slot = n.Slot };
            }
        }

        /// <summary>Furthest-reaching part edge in stacking direction <paramref name="h"/>.</summary>
        public static int UsedEnd(Node n, bool h)
        {
            switch (n)
            {
                case PartNode p: return h ? p.Slot.Y + p.SY : p.Slot.X + p.SX;
                case ContainerNode c:
                    int m = 0;
                    foreach (var s in c.Slices) m = Math.Max(m, UsedEnd(s.Child, h));
                    return m;
                default: return 0;
            }
        }

        /// <summary>
        /// If the content starting at <paramref name="start"/> is to be shortened in direction <paramref name="h"/> to the length
        /// <paramref name="used"/>, no waste strip that is too narrow (minimum waste) and no recut that is too narrow
        /// (minimum recut) may result. Returns the next larger permissible length (at most <paramref name="max"/>).
        /// </summary>
        public static int AdjustForMinWaste(CutRules r, Node content, bool h, int start, int used, int max)
        {
            if (r.MinWaste <= 0 && r.MinRecutTrim <= 0) return used;
            var ends = new List<(int End, bool Recut)>();
            CollectEnds(content, h, ends);
            for (int guard = 0; guard < 20; guard++)
            {
                int limit = start + used;
                int need = used;
                foreach (var e in ends)
                {
                    int gap = limit - e.End;
                    if (gap <= 0) continue;
                    if (e.Recut ? !r.RecutGapOk(gap) : !r.WasteOk(gap))
                        need = Math.Max(need, e.End + (e.Recut ? r.MinRecutGap : r.Kerf + r.MinWaste) - start);
                }
                if (need == used) return used;
                used = need;
                if (used >= max) return max;
            }
            return max;
        }

        /// <summary>
        /// End positions (direction h) of the content behind which a narrower strip results when shortening in direction h:
        /// the end of a stage stacked in direction h (waste) or a part edge with a recut in direction h.
        /// </summary>
        private static void CollectEnds(Node n, bool h, List<(int End, bool Recut)> ends)
        {
            if (n is PartNode p)
            {
                int partEnd = h ? p.Slot.Y + p.SY : p.Slot.X + p.SX;
                int slotEnd = h ? p.Slot.Top : p.Slot.Right;
                if (slotEnd > partEnd) ends.Add((partEnd, true));
                return;
            }
            if (!(n is ContainerNode c)) return;
            if (c.Horiz == h && c.Slices.Count > 0)
            {
                var last = c.Slices[c.Slices.Count - 1];
                ends.Add((last.Offset + last.Thickness, false));
            }
            foreach (var s in c.Slices) CollectEnds(s.Child, h, ends);
        }

        /// <summary>
        /// Resolves pass-through stages: the filler may pass a slice on as a whole as an area of the next stage, merely to change
        /// direction. If that area then has exactly one slice over its whole length, nothing is cut in it, and the cuts below it
        /// run parallel to the stage above. These slices are taken over into the upper stage (stages below move up by two).
        /// Changes neither parts nor cuts nor offcuts, only the stage count – otherwise the plan would count stages that do not
        /// exist at the saw.
        /// Only in stages from 2 on: up to there a piece still carries edge trims across the stage, which the pass-through stage
        /// trims once for all; resolved, each slice would have to be trimmed individually. Head cut levels remain untouched anyway.
        /// </summary>
        public static void MergePassThroughs(CutRules r, ContainerNode c)
        {
            foreach (var s in c.Slices)
                if (s.Child is ContainerNode child) MergePassThroughs(r, child);
            if (c.IsHead || c.Level < 2) return;

            bool h = c.Horiz;
            for (int i = c.Slices.Count - 1; i >= 0; i--)
            {
                if (!(c.Slices[i].Child is ContainerNode pass) || !IsPassThrough(pass, out var inner) || inner.Horiz != h) continue;
                var merged = new List<Slice>(inner.Slices);
                var last = merged[merged.Count - 1];
                int lastEnd = last.Offset + last.Thickness, end = inner.Slot.StackEnd(h);
                if (end - lastEnd > r.Kerf)
                {
                    // Offcut behind the last slice: in the upper stage it lies between two slices, so it becomes a slice of its own.
                    int start = lastEnd + r.Kerf;
                    merged.Add(new Slice(start, end - start, new WasteNode { Slot = IRect.Slice(inner.Slot, h, start, end - start) }));
                }
                foreach (var s in merged) LowerLevels(s.Child, 2);
                c.Slices.RemoveAt(i);
                c.Slices.InsertRange(i, merged);
            }
        }

        /// <summary>Area with exactly one slice over its whole length that is itself an area (i.e. without a cut of its own).</summary>
        private static bool IsPassThrough(ContainerNode c, out ContainerNode inner)
        {
            inner = null;
            if (c.IsHead || c.Slices.Count != 1) return false;
            var s = c.Slices[0];
            if (s.Offset != c.Slot.StackStart(c.Horiz) || s.Offset + s.Thickness != c.Slot.StackEnd(c.Horiz)) return false;
            inner = s.Child as ContainerNode;
            return inner != null && inner.Slices.Count > 0;
        }

        private static void LowerLevels(Node n, int by)
        {
            if (!(n is ContainerNode c)) return;
            c.Level -= by;
            foreach (var s in c.Slices) LowerLevels(s.Child, by);
        }

        /// <summary>
        /// Arranges equal slices next to each other in every stage (the order of first occurrence is kept), so that equal parts
        /// lie together in the layout. Changes neither the number of cuts nor cut lengths nor offcuts: the slices are only
        /// swapped; kerfs and total length stay the same. Not applied to head cut levels (the first segment is planned shorter
        /// because of the edge trim) and only meaningful without defects (there the position matters).
        /// </summary>
        public static void GroupEqualSlices(ContainerNode c)
        {
            foreach (var s in c.Slices)
                if (s.Child is ContainerNode child) GroupEqualSlices(child);
            if (c.IsHead || c.Slices.Count < 3) return;

            // only with uniform gaps (otherwise a gap is intentional, e.g. a skipped area)
            int gap = c.Slices[1].Offset - (c.Slices[0].Offset + c.Slices[0].Thickness);
            for (int i = 1; i < c.Slices.Count; i++)
            {
                if (c.Slices[i].Child is WasteNode) return;
                if (c.Slices[i].Offset - (c.Slices[i - 1].Offset + c.Slices[i - 1].Thickness) != gap) return;
            }
            if (c.Slices[0].Child is WasteNode) return;

            var order = new List<string>();
            var groups = new Dictionary<string, List<Slice>>();
            foreach (var s in c.Slices)
            {
                string key = s.Thickness + ":" + Signature(s.Child, c.Horiz, s.Offset);
                if (!groups.TryGetValue(key, out var g)) { groups[key] = g = new List<Slice>(); order.Add(key); }
                g.Add(s);
            }
            if (order.Count == c.Slices.Count) return;   // no equal slices

            int pos = c.Slices[0].Offset;
            c.Slices.Clear();
            foreach (var key in order)
                foreach (var s in groups[key])
                {
                    Shift(s.Child, pos - s.Offset, c.Horiz);
                    c.Slices.Add(new Slice(pos, s.Thickness, s.Child));
                    pos += s.Thickness + gap;
                }
        }

        /// <summary>Description of a subtree relative to position <paramref name="origin"/> in direction <paramref name="h"/>.</summary>
        private static string Signature(Node n, bool h, int origin)
        {
            int rel(IRect r) => (h ? r.Y : r.X) - origin;
            switch (n)
            {
                case PartNode p: return $"P{p.Type}{(p.Rotated ? "r" : "")}@{rel(p.Slot)}/{p.Slot.W}x{p.Slot.H}";
                case ContainerNode c:
                    var sb = new System.Text.StringBuilder();
                    sb.Append('C').Append(c.Horiz ? 'h' : 'v').Append('@').Append(rel(c.Slot)).Append('/').Append(c.Slot.W).Append('x').Append(c.Slot.H).Append('[');
                    foreach (var s in c.Slices) sb.Append(Signature(s.Child, h, origin)).Append(';');
                    return sb.Append(']').ToString();
                default: return $"W@{rel(n.Slot)}/{n.Slot.W}x{n.Slot.H}";
            }
        }

        /// <summary>Moves a subtree in direction <paramref name="h"/> by <paramref name="delta"/>.</summary>
        private static void Shift(Node n, int delta, bool h)
        {
            if (delta == 0) return;
            if (h) n.Slot.Y += delta; else n.Slot.X += delta;
            if (!(n is ContainerNode c)) return;
            for (int i = 0; i < c.Slices.Count; i++)
            {
                var s = c.Slices[i];
                Shift(s.Child, delta, h);
                if (c.Horiz == h) s.Offset += delta;
                c.Slices[i] = s;
            }
        }

        /// <summary>Clips a subtree in stacking direction <paramref name="h"/> to <paramref name="limit"/>.</summary>
        public static void Clip(Node n, int limit, bool h)
        {
            if (h)
            {
                if (n.Slot.Top > limit) n.Slot.H = limit - n.Slot.Y;
            }
            else
            {
                if (n.Slot.Right > limit) n.Slot.W = limit - n.Slot.X;
            }

            if (n is ContainerNode c)
            {
                if (c.Horiz == h)
                {
                    for (int i = c.Slices.Count - 1; i >= 0; i--)
                    {
                        var s = c.Slices[i];
                        if (s.Offset >= limit) { c.Slices.RemoveAt(i); continue; }
                        if (s.Offset + s.Thickness > limit)
                        {
                            s.Thickness = limit - s.Offset;
                            Clip(s.Child, limit, h);
                            c.Slices[i] = s;
                        }
                    }
                }
                else
                {
                    foreach (var s in c.Slices) Clip(s.Child, limit, h);
                }
            }
        }
    }
}

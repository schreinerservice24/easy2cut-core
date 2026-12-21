using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using easy2cut.Resources;

namespace easy2cut
{
    /// <summary>
    /// Checks cutting layouts for correctness (independently of the algorithm).
    /// Intended for unit tests and as a safety net before output to the saw.
    /// </summary>
    public static class LayoutValidator
    {
        private const double Eps = 0.011; // 1/100 mm rounding + margin

        /// <summary>Checks the overall result including quantities. Empty list = everything is fine.</summary>
        public static List<string> Validate(OptimizationResult result, IEnumerable<Part> parts, OptimizationSettings s)
        {
            var errors = new List<string>();
            foreach (var l in result.Layouts)
                foreach (var e in Validate(l, s))
                    errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationSheetPrefix, l.Sheet.Id, l.SheetInstance, e));

            var placed = new Dictionary<Part, int>();
            foreach (var l in result.Layouts)
                foreach (var p in l.Parts)
                {
                    placed.TryGetValue(p.Part, out int n);
                    placed[p.Part] = n + 1;
                }
            foreach (var u in result.Unplaced)
            {
                placed.TryGetValue(u.Part, out int n);
                placed[u.Part] = n + u.Count;
            }
            foreach (var p in parts)
            {
                if (p.Quantity <= 0) continue;
                placed.TryGetValue(p, out int n);
                if (n != p.Quantity) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationPartCountMismatch, p.Id, n, p.Quantity));
            }
            return errors;
        }

        /// <summary>
        /// Checks a recut plan: every part of the block exactly once, unrotated, sheet = master, and the plan itself like any other.
        /// Excluded are rules that only guide the optimizer's search (number of stages in strip optimization) or that are reported as
        /// <see cref="BlockPlan.Warnings"/> (minimum waste) – a fixed plan cannot avoid them.
        /// </summary>
        public static List<string> Validate(BlockPlan plan, OptimizationSettings s)
        {
            var relaxed = s.Clone();
            relaxed.Mode = OptimizationMode.Guillotine;
            relaxed.MinWasteWidth = 0;
            var errors = Validate(plan.Layout, relaxed);

            var sh = plan.Layout.Sheet;
            if (Math.Abs(sh.Length - plan.Length) > Eps || Math.Abs(sh.Width - plan.Width) > Eps)
                errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationSheetNotMaster, sh.Length, sh.Width, plan.Length, plan.Width));
            foreach (var m in plan.Block.Members)
            {
                int n = plan.Layout.Parts.Count(p => p.Part == m.Part);
                if (n != 1) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationBlockPartCount, m.Path, n));
            }
            foreach (var p in plan.Layout.Parts)
                if (p.Rotated) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationBlockPartRotated, p));
            return errors;
        }

        /// <summary>Checks a single cutting layout. Empty list = fine.</summary>
        public static List<string> Validate(SheetLayout l, OptimizationSettings s)
        {
            var errors = new List<string>();
            var sh = l.Sheet;
            var raw = new RectD(0, 0, sh.Length, sh.Width);
            var net = new RectD(sh.TrimStartX, sh.TrimStartY,
                sh.Length - sh.TrimStartX - sh.TrimEndX, sh.Width - sh.TrimStartY - sh.TrimEndY);
            double kerf = s.KerfWidth;
            var rects = l.Parts.Select(p => p.Rect).ToList();

            // Parts: position, size, rotation
            foreach (var p in l.Parts)
            {
                var r = p.Rect;
                if (!Inside(r, net)) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationPartOutsideNetArea, p, net));
                double ex = p.Rotated ? p.Part.Width : p.Part.Length;
                double ey = p.Rotated ? p.Part.Length : p.Part.Width;
                if (Math.Abs(r.SizeX - ex) > Eps || Math.Abs(r.SizeY - ey) > Eps)
                    errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationPartSizeMismatch, p, p.Part.Length, p.Part.Width));
                if (p.Rotated && !p.Part.CanRotate) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationPartRotatedNotAllowed, p));
                foreach (var d in sh.Defects)
                    if (Overlaps(r, new RectD(d.X, d.Y, d.SizeX, d.SizeY)))
                        errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationPartCoversDefect, p));
            }

            // Gap between parts at least one kerf
            for (int i = 0; i < rects.Count; i++)
                for (int j = i + 1; j < rects.Count; j++)
                {
                    var a = rects[i]; var b = rects[j];
                    double gap = Math.Max(Math.Max(b.X - a.Right, a.X - b.Right), Math.Max(b.Y - a.Top, a.Y - b.Top));
                    if (gap < -Eps) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationPartsOverlap, l.Parts[i], l.Parts[j]));
                    else if (gap < kerf - Eps) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationGapBelowKerf, gap, l.Parts[i], l.Parts[j]));
                }

            // Cuts
            foreach (var c in l.Cuts)
            {
                if (!Inside(c.Kerf, raw)) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationCutOutsideSheet, c));
                if (c.Thickness > kerf + Eps) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationCutThickerThanBlade, c));
                if (s.MaxCutLength > 0 && c.Length > s.MaxCutLength + Eps)
                    errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationCutTooLong, c, c.Length, s.MaxCutLength));
                foreach (var r in rects)
                    if (Overlaps(c.Kerf, r)) { errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationCutThroughPart, c, r)); break; }

                if (s.Mode == OptimizationMode.Strips)
                {
                    if (c.Type == CutType.Stage && c.Level > s.Stages)
                        errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationCutExceedsStages, c, s.Stages));
                    if (c.Type == CutType.Recut && (!s.AllowTrimCuts || c.Level > s.Stages + 1))
                        errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationRecutNotAllowed, c));
                }
            }

            // Remnants: on the sheet, covering no parts and no kerfs
            foreach (var o in l.Offcuts)
            {
                if (!Inside(o.Rect, raw)) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationOffcutOutsideSheet, o));
                foreach (var r in rects)
                    if (Overlaps(o.Rect, r)) { errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationOffcutCoversPart, o, r)); break; }
                foreach (var c in l.Cuts)
                    if (Overlaps(o.Rect, c.Kerf)) { errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationOffcutCoversCut, o, c)); break; }
            }

            // Minimum width for waste
            if (s.MinWasteWidth > 0)
                foreach (var o in l.Offcuts)
                    if (Math.Min(o.Rect.SizeX, o.Rect.SizeY) < s.MinWasteWidth - Eps)
                        errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationOffcutBelowMinWaste, o, s.MinWasteWidth));

            // Every part must be cut free on all four sides (cut or raw sheet edge).
            // Catches missing trim cuts. Without kerf there are no cuts between parts -> only checkable with a kerf.
            if (kerf > 0)
                foreach (var p in l.Parts)
                    foreach (var side in UncutSides(p.Rect, raw, l.Cuts))
                        errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationSideNotCut, p, side));

            // Structure (pattern) matches the geometry
            if (l.Pattern != null) ValidatePattern(l, errors);

            // Guillotine property: all parts separable by through cuts
            if (!Separable(rects))
                errors.Add(Messages.ValidationNotGuillotine);

            return errors;
        }

        /// <summary>
        /// Every part and every remnant occurs exactly once in the structure, with the same position; children lie one after another in
        /// stacking direction and (except for remnants that extend to the raw edge) within their area.
        /// </summary>
        private static void ValidatePattern(SheetLayout l, List<string> errors)
        {
            var partSeen = new int[l.Parts.Count];
            var offcutSeen = new int[l.Offcuts.Count];

            void Visit(PatternNode n)
            {
                switch (n)
                {
                    case PatternPart p:
                        if (p.PartIndex < 0 || p.PartIndex >= l.Parts.Count) { errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationStructurePartIndexInvalid, p.PartIndex)); return; }
                        partSeen[p.PartIndex]++;
                        if (!SameRect(p.Rect, l.Parts[p.PartIndex].Rect)) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationStructurePartPositionMismatch, p.PartIndex));
                        break;
                    case PatternOffcut o:
                        if (o.OffcutIndex < 0 || o.OffcutIndex >= l.Offcuts.Count) { errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationStructureOffcutIndexInvalid, o.OffcutIndex)); return; }
                        offcutSeen[o.OffcutIndex]++;
                        if (!SameRect(o.Rect, l.Offcuts[o.OffcutIndex].Rect)) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationStructureOffcutPositionMismatch, o.OffcutIndex));
                        break;
                    case PatternArea a:
                        bool alongX = a.CutOrientation == CutOrientation.AlongX;   // children stack in Y
                        double prevEnd = double.MinValue;
                        foreach (var c in a.Children)
                        {
                            if (!(c is PatternOffcut) && !Inside(c.Rect, a.Rect)) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationStructureChildOutsideArea, c.Rect, a.Rect));
                            double start = alongX ? c.Rect.Y : c.Rect.X;
                            if (start < prevEnd - Eps) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationStructureOrderWrong, a.Rect));
                            prevEnd = alongX ? c.Rect.Top : c.Rect.Right;
                            Visit(c);
                        }
                        break;
                }
            }

            Visit(l.Pattern);
            for (int i = 0; i < partSeen.Length; i++)
                if (partSeen[i] != 1) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationStructurePartCount, i, partSeen[i]));
            for (int i = 0; i < offcutSeen.Length; i++)
                if (offcutSeen[i] != 1) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ValidationStructureOffcutCount, i, offcutSeen[i]));
        }

        private static bool SameRect(RectD a, RectD b)
            => Math.Abs(a.X - b.X) < Eps && Math.Abs(a.Y - b.Y) < Eps && Math.Abs(a.SizeX - b.SizeX) < Eps && Math.Abs(a.SizeY - b.SizeY) < Eps;

        /// <summary>Sides (left/right/bottom/top) that neither lie on the raw sheet edge nor are completely covered by cuts.</summary>
        private static IEnumerable<string> UncutSides(RectD r, RectD raw, List<Cut> cuts)
        {
            // vertical sides (cuts AlongY), coverage in Y
            if (r.X > raw.X + Eps && !Covered(cuts, CutOrientation.AlongY, c => Math.Abs(c.Kerf.Right - r.X) < Eps, r.Y, r.Top)) yield return Messages.SideLeft;
            if (r.Right < raw.Right - Eps && !Covered(cuts, CutOrientation.AlongY, c => Math.Abs(c.Kerf.X - r.Right) < Eps, r.Y, r.Top)) yield return Messages.SideRight;
            // horizontal sides (cuts AlongX), coverage in X
            if (r.Y > raw.Y + Eps && !Covered(cuts, CutOrientation.AlongX, c => Math.Abs(c.Kerf.Top - r.Y) < Eps, r.X, r.Right)) yield return Messages.SideBottom;
            if (r.Top < raw.Top - Eps && !Covered(cuts, CutOrientation.AlongX, c => Math.Abs(c.Kerf.Y - r.Top) < Eps, r.X, r.Right)) yield return Messages.SideTop;
        }

        /// <summary>Do the matching cuts cover the interval [from, to] without gaps?</summary>
        private static bool Covered(List<Cut> cuts, CutOrientation o, Func<Cut, bool> touches, double from, double to)
        {
            var spans = cuts.Where(c => c.Orientation == o && touches(c))
                .Select(c => o == CutOrientation.AlongX ? (a: c.Kerf.X, b: c.Kerf.Right) : (a: c.Kerf.Y, b: c.Kerf.Top))
                .OrderBy(x => x.a);
            double pos = from;
            foreach (var sp in spans)
            {
                if (sp.a > pos + Eps) break;
                pos = Math.Max(pos, sp.b);
                if (pos >= to - Eps) return true;
            }
            return pos >= to - Eps;
        }

        private static bool Inside(RectD r, RectD outer)
            => r.X >= outer.X - Eps && r.Y >= outer.Y - Eps && r.Right <= outer.Right + Eps && r.Top <= outer.Top + Eps;

        private static bool Overlaps(RectD a, RectD b)
            => a.X < b.Right - Eps && b.X < a.Right - Eps && a.Y < b.Top - Eps && b.Y < a.Top - Eps;

        private static bool Separable(List<RectD> rects)
        {
            if (rects.Count <= 1) return true;
            return TrySplit(rects, true) || TrySplit(rects, false);
        }

        private static bool TrySplit(List<RectD> rects, bool alongX)
        {
            var sorted = rects.OrderBy(r => alongX ? r.X : r.Y).ToList();
            double maxEnd = double.MinValue;
            for (int i = 0; i < sorted.Count - 1; i++)
            {
                var r = sorted[i];
                maxEnd = Math.Max(maxEnd, alongX ? r.Right : r.Top);
                double nextStart = alongX ? sorted[i + 1].X : sorted[i + 1].Y;
                if (nextStart >= maxEnd - Eps)
                {
                    var left = sorted.Take(i + 1).ToList();
                    var right = sorted.Skip(i + 1).ToList();
                    return Separable(left) && Separable(right);
                }
            }
            return false;
        }
    }
}

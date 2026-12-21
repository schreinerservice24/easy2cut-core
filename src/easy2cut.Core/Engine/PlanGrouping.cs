using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace easy2cut.Engine
{
    /// <summary>
    /// Detects identical cutting layouts and puts them one after another. Identical means: the same sheet (format entry), the same
    /// structure, the same part (source part, not just equal dimensions) at every position with the same position and rotation,
    /// the same offcuts. Such sheets can be cut together (also in a stack); their remnants get the same code.
    /// Sheets with defects are never identical – the defects belong to the individual sheet.
    /// </summary>
    internal static class PlanGrouping
    {
        /// <summary>
        /// Sets <see cref="SheetLayout.PlanGroup"/> (1, 2, … in order of first occurrence) and orders the layouts so that identical ones
        /// follow each other directly; otherwise the order is kept. <see cref="SheetLayout.SheetInstance"/> is then renumbered.
        /// </summary>
        public static void Apply(List<SheetLayout> layouts)
        {
            var groups = new List<List<SheetLayout>>();
            var byKey = new Dictionary<string, List<SheetLayout>>();
            var sheetNo = new Dictionary<Sheet, int>();
            foreach (var l in layouts)
            {
                if (!sheetNo.TryGetValue(l.Sheet, out int s)) sheetNo[l.Sheet] = s = sheetNo.Count;
                string key = Key(l, s);
                if (key == null || !byKey.TryGetValue(key, out var g))
                {
                    g = new List<SheetLayout>();
                    groups.Add(g);
                    if (key != null) byKey[key] = g;
                }
                g.Add(l);
            }

            layouts.Clear();
            var instance = new Dictionary<Sheet, int>();
            for (int i = 0; i < groups.Count; i++)
                foreach (var l in groups[i])
                {
                    l.PlanGroup = i + 1;
                    instance.TryGetValue(l.Sheet, out int n);
                    instance[l.Sheet] = n + 1;
                    l.SheetInstance = n;
                    layouts.Add(l);
                }
        }

        /// <summary>Description of the layout, equal for identical layouts; null if the layout cannot be identical to any other.</summary>
        private static string Key(SheetLayout l, int sheetIndex)
        {
            if (l.Sheet.Defects.Count > 0 || l.Pattern == null) return null;
            var sb = new StringBuilder();
            sb.Append(sheetIndex).Append('|');
            Append(sb, l.Pattern);
            sb.Append('|');
            foreach (var p in l.Parts)
                sb.Append(p.PartId).Append(p.Rotated ? "r" : "").Append(';');
            sb.Append('|');
            foreach (var o in l.Offcuts)
                sb.Append(o.IsRemnant ? 'R' : 'W').Append(o.ContainsDefect ? "d" : "").Append(';');
            return sb.ToString();
        }

        /// <summary>Structure with all rectangles; parts and offcuts by their index (dimensions are in the rectangle).</summary>
        private static void Append(StringBuilder sb, PatternNode n)
        {
            switch (n)
            {
                case PatternArea a:
                    sb.Append(a.CutOrientation == CutOrientation.AlongX ? 'X' : 'Y').Append(a.Level).Append(a.IsHead ? "H" : "");
                    Rect(sb, a.Rect);
                    sb.Append('[');
                    foreach (var c in a.Children) Append(sb, c);
                    sb.Append(']');
                    break;
                case PatternPart p:
                    sb.Append('P').Append(p.PartIndex);
                    Rect(sb, p.Rect);
                    break;
                case PatternOffcut o:
                    sb.Append('O').Append(o.OffcutIndex);
                    Rect(sb, o.Rect);
                    break;
            }
        }

        private static void Rect(StringBuilder sb, RectD r)
        {
            sb.Append('(').Append(r.X.ToString("R", CultureInfo.InvariantCulture)).Append(' ').Append(r.Y.ToString("R", CultureInfo.InvariantCulture))
              .Append(' ').Append(r.SizeX.ToString("R", CultureInfo.InvariantCulture)).Append(' ').Append(r.SizeY.ToString("R", CultureInfo.InvariantCulture)).Append(')');
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using easy2cut.Resources;

namespace easy2cut.Contours
{
    /// <summary>
    /// Storage format of a contour: one line per element, numbers culture-invariant. O/H = outer contour/cut-out with x y bulge per point,
    /// D = drilling, P = pocket, G = groove. The format is part of the database; changes require a migration.
    /// </summary>
    public static class ContourText
    {
        private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        private static string B(bool v) => v ? "1" : "0";

        private static string Ring(BulgeRing r) => string.Join(" ", r.Vertices.Select(v => N(v.X) + " " + N(v.Y) + " " + N(v.Bulge)));

        /// <summary>Empty for null (no contour).</summary>
        public static string Write(PartContour c)
        {
            if (c == null)
                return "";
            var sb = new StringBuilder();
            sb.Append("O ").Append(Ring(c.Outer)).Append('\n');
            foreach (var h in c.Holes)
                sb.Append("H ").Append(Ring(h)).Append('\n');
            foreach (var d in c.Drillings)
                sb.Append("D ").Append(string.Join(" ", N(d.X), N(d.Y), N(d.Diameter), N(d.Depth), B(d.FromBack))).Append('\n');
            foreach (var p in c.Pockets)
                sb.Append("P ").Append(N(p.Depth)).Append(' ').Append(B(p.FromBack)).Append(' ').Append(Ring(p.Ring)).Append('\n');
            foreach (var g in c.Grooves)
                sb.Append("G ").Append(string.Join(" ", N(g.X1), N(g.Y1), N(g.X2), N(g.Y2), N(g.Depth), N(g.Width), B(g.FromBack))).Append('\n');
            return sb.ToString();
        }

        /// <summary>Null for empty text. Throws <see cref="FormatException"/> for corrupt data.</summary>
        public static PartContour Read(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;
            var c = new PartContour();
            foreach (string line in text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim().Split(' ');
                var n = t.Skip(1).Select(Num).ToArray();
                switch (t[0])
                {
                    case "O": c.Outer = ToRing(n, 0); break;
                    case "H": c.Holes.Add(ToRing(n, 0)); break;
                    case "D": Need(n, 5); c.Drillings.Add(new Drilling { X = n[0], Y = n[1], Diameter = n[2], Depth = n[3], FromBack = n[4] != 0 }); break;
                    case "P": Need(n, 2); c.Pockets.Add(new Pocket { Depth = n[0], FromBack = n[1] != 0, Ring = ToRing(n, 2) }); break;
                    case "G": Need(n, 7); c.Grooves.Add(new Groove { X1 = n[0], Y1 = n[1], X2 = n[2], Y2 = n[3], Depth = n[4], Width = n[5], FromBack = n[6] != 0 }); break;
                    default: throw new FormatException(string.Format(CultureInfo.CurrentCulture, Messages.ContourUnknownLine, t[0]));
                }
            }
            if (c.Outer == null)
                throw new FormatException(Messages.ContourOuterMissing);
            return c;
        }

        private static double Num(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

        private static void Need(double[] n, int count)
        {
            if (n.Length != count && !(count == 2 && n.Length > 2))
                throw new FormatException(Messages.ContourWrongValueCount);
        }

        private static BulgeRing ToRing(double[] n, int from)
        {
            if ((n.Length - from) % 3 != 0 || n.Length == from)
                throw new FormatException(Messages.ContourWrongPointCount);
            var list = new List<BulgeVertex>();
            for (int i = from; i < n.Length; i += 3)
                list.Add(new BulgeVertex(n[i], n[i + 1], n[i + 2]));
            return new BulgeRing(list);
        }
    }
}

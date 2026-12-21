using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using easy2cut.Contours;
using easy2cut.Nesting.Resources;

namespace easy2cut.Nesting.Dxf
{
    /// <summary>
    /// Reads a DXF file containing exactly one part, following the layer convention of this library (see README). Layers outside the convention
    /// are ignored; anything on a known layer that does not match the convention is an error.
    /// </summary>
    public sealed class ContourDxfReader : IContourReader
    {
        public string Extension => "dxf";

        private sealed class Entity
        {
            public string Type;
            public readonly List<(int Code, string Value)> Data = new List<(int, string)>();

            public string Layer => Data.Where(d => d.Code == 8).Select(d => d.Value).FirstOrDefault() ?? "";

            public double Num(int code) => Num(Data.Where(d => d.Code == code).Select(d => d.Value).FirstOrDefault());

            private static double Num(string s) => s != null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

            public BulgeRing ToRing()
            {
                var vs = new List<(double X, double Y, double B)>();
                foreach (var (code, value) in Data)
                {
                    if (code == 10)
                        vs.Add((Num(value), 0, 0));
                    else if (code == 20 && vs.Count > 0)
                        vs[vs.Count - 1] = (vs[vs.Count - 1].X, Num(value), 0);
                    else if (code == 42 && vs.Count > 0)
                        vs[vs.Count - 1] = (vs[vs.Count - 1].X, vs[vs.Count - 1].Y, Num(value));
                }
                return new BulgeRing(vs.Select(v => new BulgeVertex(v.X, v.Y, v.B)));
            }

            public bool Closed => ((int)Num(70) & 1) == 1;
        }

        public ContourReadResult Read(byte[] data)
        {
            var result = new ContourReadResult();
            var part = new PartContour();
            var entities = Parse(data, out int? units);
            if (units.HasValue && units.Value != 4 && units.Value != 0)
                result.Errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.DxfUnitNotMillimeters, units.Value));

            var outer = new List<BulgeRing>();
            foreach (var e in entities)
            {
                string layer = e.Layer.ToUpperInvariant();
                bool back = layer.StartsWith("RS_", StringComparison.Ordinal);
                string kind = back ? layer.Substring(3) : layer;
                if (layer == "AUSSEN" || layer == "AUSSCHNITT")
                {
                    if (e.Type != "LWPOLYLINE" || !e.Closed)
                    {
                        result.Errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.DxfOnlyClosedPolylines, layer, e.Type));
                        continue;
                    }
                    if (layer == "AUSSEN")
                        outer.Add(e.ToRing());
                    else
                        part.Holes.Add(e.ToRing());
                }
                else if (kind.StartsWith("BOHRUNG_T", StringComparison.Ordinal))
                {
                    if (!TryDepth(kind.Substring(9), out double depth) || e.Type != "CIRCLE")
                    {
                        result.Errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.DxfDrillingInvalid, layer, e.Type));
                        continue;
                    }
                    part.Drillings.Add(new Drilling { X = e.Num(10), Y = e.Num(20), Diameter = 2 * e.Num(40), Depth = depth, FromBack = back });
                }
                else if (kind.StartsWith("TASCHE_T", StringComparison.Ordinal))
                {
                    if (!TryDepth(kind.Substring(8), out double depth) || e.Type != "LWPOLYLINE" || !e.Closed)
                    {
                        result.Errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.DxfPocketInvalid, layer, e.Type));
                        continue;
                    }
                    part.Pockets.Add(new Pocket { Ring = e.ToRing(), Depth = depth, FromBack = back });
                }
                else if (kind.StartsWith("NUT_T", StringComparison.Ordinal))
                {
                    var fields = kind.Substring(5).Split(new[] { "_B" }, StringSplitOptions.None);
                    if (fields.Length != 2 || !TryDepth(fields[0], out double depth) || !TryDepth(fields[1], out double width) || e.Type != "LINE")
                    {
                        result.Errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.DxfGrooveInvalid, layer, e.Type));
                        continue;
                    }
                    part.Grooves.Add(new Groove { X1 = e.Num(10), Y1 = e.Num(20), X2 = e.Num(11), Y2 = e.Num(21), Depth = depth, Width = width, FromBack = back });
                }
            }

            if (outer.Count != 1)
                result.Errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.DxfOuterContourCount, outer.Count));
            else
                part.Outer = outer[0];

            if (part.Outer != null)
                ContourChecks.Check(part, result.Errors);
            if (result.Errors.Count == 0)
                result.Contour = part;
            return result;
        }

        private static bool TryDepth(string s, out double value) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0;

        private static List<Entity> Parse(byte[] data, out int? units)
        {
            // The convention requires plain ASCII only in the values we evaluate.
            var lines = Encoding.UTF8.GetString(data).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var list = new List<Entity>();
            units = null;
            string section = null;
            string headerVar = null;
            Entity cur = null;
            for (int i = 0; i + 1 < lines.Length; i += 2)
            {
                if (!int.TryParse(lines[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int code))
                    continue;
                string value = lines[i + 1].Trim();
                if (code == 0 && value == "SECTION")
                {
                    section = null;
                    cur = null;
                    continue;
                }
                if (code == 2 && section == null)
                {
                    section = value;
                    continue;
                }
                if (code == 0 && value == "ENDSEC")
                {
                    section = "";
                    cur = null;
                    continue;
                }
                if (section == "HEADER")
                {
                    if (code == 9)
                        headerVar = value;
                    else if (headerVar == "$INSUNITS" && code == 70 && int.TryParse(value, out int u))
                        units = u;
                }
                else if (section == "ENTITIES")
                {
                    if (code == 0)
                    {
                        cur = new Entity { Type = value };
                        list.Add(cur);
                    }
                    else
                    {
                        cur?.Data.Add((code, value));
                    }
                }
            }
            return list;
        }
    }
}

using System.Collections.Generic;

namespace easy2cut.Contours
{
    /// <summary>Point of a contour. Bulge = tan(included angle/4) of the arc to the next point, 0 = line, positive = counter-clockwise (as in DXF).</summary>
    public readonly struct BulgeVertex
    {
        public BulgeVertex(double x, double y, double bulge = 0)
        {
            X = x;
            Y = y;
            Bulge = bulge;
        }

        public double X { get; }
        public double Y { get; }
        public double Bulge { get; }
    }

    /// <summary>Closed contour made of lines and arcs.</summary>
    public sealed class BulgeRing
    {
        public BulgeRing(IEnumerable<BulgeVertex> vertices)
        {
            Vertices = new List<BulgeVertex>(vertices);
        }

        public IReadOnlyList<BulgeVertex> Vertices { get; }
    }

    /// <summary>Vertical drilling.</summary>
    public sealed class Drilling
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Diameter { get; set; }
        public double Depth { get; set; }
        public bool FromBack { get; set; }
    }

    /// <summary>Pocket.</summary>
    public sealed class Pocket
    {
        public BulgeRing Ring { get; set; }
        public double Depth { get; set; }
        public bool FromBack { get; set; }
    }

    /// <summary>Straight, sawn groove; the line is the groove centre line.</summary>
    public sealed class Groove
    {
        public double X1 { get; set; }
        public double Y1 { get; set; }
        public double X2 { get; set; }
        public double Y2 { get; set; }
        public double Depth { get; set; }
        public double Width { get; set; }
        public bool FromBack { get; set; }
    }

    /// <summary>
    /// Shape of a part, independent of the file format it comes from: outer contour, cut-outs and machining operations in mm, grain parallel to the X axis.
    /// Nesting only evaluates the outer contour and cut-outs; the machining operations are carried along.
    /// </summary>
    public sealed class PartContour
    {
        public BulgeRing Outer { get; set; }
        public List<BulgeRing> Holes { get; } = new List<BulgeRing>();
        public List<Drilling> Drillings { get; } = new List<Drilling>();
        public List<Pocket> Pockets { get; } = new List<Pocket>();
        public List<Groove> Grooves { get; } = new List<Groove>();

        /// <summary>Area in mm², arcs calculated as chords: for contours that are already given as a polygon.</summary>
        public double PolygonArea()
        {
            double Ring(BulgeRing r)
            {
                double s = 0;
                for (int i = 0, n = r.Vertices.Count; i < n; i++)
                {
                    var a = r.Vertices[i];
                    var b = r.Vertices[(i + 1) % n];
                    s += a.X * b.Y - b.X * a.Y;
                }
                return System.Math.Abs(s) / 2;
            }

            double area = Ring(Outer);
            foreach (var h in Holes)
                area -= Ring(h);
            return area;
        }
    }
}

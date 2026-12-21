using System.Collections.Generic;
using System.Linq;
using easy2cut.Contours;
using easy2cut.Nesting.Dxf;
using easy2cut.Nesting.Engine;

namespace easy2cut.Nesting
{
    /// <summary>Geometry of a contour for user interfaces and checks.</summary>
    public static class ContourGeometry
    {
        private const double Tolerance = 0.05;

        /// <summary>Points of the contour with arcs approximated by line segments; chord error at most <paramref name="tolerance"/> mm.</summary>
        public static List<(double X, double Y)> Flatten(BulgeRing ring, double tolerance) =>
            Geo.Polygonize(ring, tolerance).Select(p => (p.X, p.Y)).ToList();

        /// <summary>Bounding box of the outer contour, accurate to 0.05 mm.</summary>
        public static (double MinX, double MinY, double MaxX, double MaxY) Bounds(PartContour contour)
        {
            var b = Geo.BoxOf(Geo.Polygonize(contour.Outer, Tolerance));
            return (b.MinX, b.MinY, b.MaxX, b.MaxY);
        }
    }

    /// <summary>The available contour readers, one per file format.</summary>
    public static class ContourReaders
    {
        public static IReadOnlyList<IContourReader> All { get; } = new IContourReader[] { new ContourDxfReader() };

        /// <summary>Reader for this file extension (with or without the leading dot); null if there is none.</summary>
        public static IContourReader For(string extension)
        {
            string e = (extension ?? "").TrimStart('.').ToLowerInvariant();
            return All.FirstOrDefault(r => r.Extension == e);
        }
    }
}

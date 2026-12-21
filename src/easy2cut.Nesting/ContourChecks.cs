using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using easy2cut.Contours;
using easy2cut.Nesting.Engine;
using easy2cut.Nesting.Resources;

namespace easy2cut.Nesting
{
    /// <summary>Checks that apply to every contour read in, regardless of the file format.</summary>
    public static class ContourChecks
    {
        private const double ArcTolerance = 0.05;

        /// <summary>Appends one message per violation. The outer contour must be set.</summary>
        public static void Check(PartContour contour, List<string> errors)
        {
            var outer = Geo.CleanRing(Geo.Polygonize(contour.Outer, ArcTolerance));
            if (outer.Count < 3 || Math.Abs(Geo.RingArea(outer)) < 1e-6)
            {
                errors.Add(Messages.ContourOuterDegenerate);
                return;
            }
            if (!Geo.IsSimple(outer))
                errors.Add(Messages.ContourOuterSelfIntersecting);
            for (int i = 0; i < contour.Holes.Count; i++)
            {
                var h = Geo.CleanRing(Geo.Polygonize(contour.Holes[i], ArcTolerance));
                if (h.Count < 3 || !Geo.IsSimple(h))
                    errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ContourHoleInvalid, i + 1));
                else if (!h.All(p => Geo.PointInRing(outer, p.X, p.Y)))
                    errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.ContourHoleOutsideOuter, i + 1));
            }
        }
    }
}

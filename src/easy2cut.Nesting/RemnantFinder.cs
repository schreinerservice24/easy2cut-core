using System;
using System.Collections.Generic;
using System.Linq;

namespace easy2cut.Nesting
{
    /// <summary>Rectangle in mm; X/Y = lower left corner.</summary>
    public readonly struct NestRect
    {
        public NestRect(double x, double y, double sizeX, double sizeY)
        {
            X = x;
            Y = y;
            SizeX = sizeX;
            SizeY = sizeY;
        }

        public double X { get; }
        public double Y { get; }
        public double SizeX { get; }
        public double SizeY { get; }
        public double Right => X + SizeX;
        public double Top => Y + SizeY;
        public double Area => SizeX * SizeY;

        public bool Contains(NestRect o) => o.X >= X - 1e-6 && o.Y >= Y - 1e-6 && o.Right <= Right + 1e-6 && o.Top <= Top + 1e-6;
    }

    /// <summary>
    /// Finds the largest rectangular remnants on a fully nested sheet. Parts count with their bounding box; a remnant keeps the distance of two
    /// tool paths to parts and to other remnants. The placement of the parts does not change.
    /// </summary>
    public static class RemnantFinder
    {
        /// <param name="net">Usable area of the sheet.</param>
        /// <param name="parts">Bounding boxes of the parts.</param>
        /// <param name="gap">Distance between two contours (router bit + web).</param>
        /// <param name="minSide">Minimum length of both sides; 0 = no remnants.</param>
        /// <param name="minArea">Minimum area in mm²; 0 = off.</param>
        /// <param name="maxCount">Maximum number of remnants, largest first.</param>
        public static List<NestRect> Find(NestRect net, IEnumerable<NestRect> parts, double gap, double minSide, double minArea, int maxCount)
        {
            var remnants = new List<NestRect>();
            if (minSide <= 0)
                return remnants;
            var occupied = parts.ToList();
            while (remnants.Count < maxCount)
            {
                var free = new List<NestRect> { net };
                foreach (var t in occupied)
                    Subtract(free, new NestRect(t.X - gap, t.Y - gap, t.SizeX + 2 * gap, t.SizeY + 2 * gap), minSide);
                var candidates = free.Where(f => f.SizeX >= minSide && f.SizeY >= minSide && f.Area >= minArea).ToList();
                if (candidates.Count == 0)
                    break;
                var largest = candidates.OrderByDescending(f => f.Area).ThenBy(f => f.X).ThenBy(f => f.Y).First();
                remnants.Add(largest);
                occupied.Add(largest);
            }
            return remnants;
        }

        /// <summary>Subtracts <paramref name="cut"/> from the free rectangles; pieces narrower than <paramref name="minSide"/> and contained pieces are dropped.</summary>
        private static void Subtract(List<NestRect> free, NestRect cut, double minSide)
        {
            var added = new List<NestRect>();
            for (int i = free.Count - 1; i >= 0; i--)
            {
                var f = free[i];
                if (cut.X >= f.Right || cut.Right <= f.X || cut.Y >= f.Top || cut.Top <= f.Y)
                    continue;
                free.RemoveAt(i);
                if (cut.X - f.X >= minSide)
                    added.Add(new NestRect(f.X, f.Y, cut.X - f.X, f.SizeY));
                if (f.Right - cut.Right >= minSide)
                    added.Add(new NestRect(cut.Right, f.Y, f.Right - cut.Right, f.SizeY));
                if (cut.Y - f.Y >= minSide)
                    added.Add(new NestRect(f.X, f.Y, f.SizeX, cut.Y - f.Y));
                if (f.Top - cut.Top >= minSide)
                    added.Add(new NestRect(f.X, cut.Top, f.SizeX, f.Top - cut.Top));
            }
            foreach (var n in added)
                if (!free.Any(f => f.Contains(n)))
                    free.Add(n);
        }
    }
}

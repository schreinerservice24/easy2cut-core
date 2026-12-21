using System;
using System.Collections.Generic;

namespace easy2cut.Engine
{
    /// <summary>Internal integer units (1/100 mm), so that no rounding errors occur when comparing.</summary>
    internal static class Units
    {
        public const int Scale = 100;
        public static int ToInt(double mm) => (int)Math.Round(mm * Scale);
        public static double ToMm(int v) => v / (double)Scale;
        public static double ToMm(long v) => v / (double)Scale;
    }

    internal struct IRect
    {
        public int X, Y, W, H;

        public IRect(int x, int y, int w, int h) { X = x; Y = y; W = w; H = h; }

        public int Right => X + W;
        public int Top => Y + H;
        public long Area => (long)W * H;
        public bool IsEmpty => W <= 0 || H <= 0;

        /// <summary>Real overlap (merely touching does not count).</summary>
        public bool Intersects(IRect o) => X < o.Right && o.X < Right && Y < o.Top && o.Y < Top;

        // --- Axis helpers: "horiz" = cuts parallel to X, slices are stacked along Y ---
        public int StackStart(bool horiz) => horiz ? Y : X;
        public int StackEnd(bool horiz) => horiz ? Top : Right;
        public int Extent(bool horiz) => horiz ? W : H;
        public int CrossStart(bool horiz) => horiz ? X : Y;

        public static IRect Slice(IRect r, bool horiz, int pos, int thickness)
            => horiz ? new IRect(r.X, pos, r.W, thickness) : new IRect(pos, r.Y, thickness, r.H);

        public RectD ToMm() => new RectD(Units.ToMm(X), Units.ToMm(Y), Units.ToMm(W), Units.ToMm(H));

        public override string ToString() => $"[{X},{Y} {W}x{H}]";
    }

    internal sealed class PartType
    {
        public int Index;
        public int SX;          // unrotated: extent in X (part length)
        public int SY;          // unrotated: extent in Y (part width)
        public bool CanRotate;
        public long Area;
        public int Count;
        public List<Part> Sources = new List<Part>();
    }

    // ------------------------------------------------------------------
    // Cut tree
    // ------------------------------------------------------------------

    internal abstract class Node
    {
        public IRect Slot;
    }

    /// <summary>A part. It lies in the corner (X/Y) of its slot; if the slot is wider, a recut is made.</summary>
    internal sealed class PartNode : Node
    {
        public int Type;
        public bool Rotated;
        public int SX, SY;
    }

    /// <summary>Deliberately skipped area (e.g. because of a defect).</summary>
    internal sealed class WasteNode : Node { }

    /// <summary>Area that is divided into slices by parallel cuts of one stage.</summary>
    internal sealed class ContainerNode : Node
    {
        public bool Horiz;      // true: cuts parallel to X
        public int Level;       // stage of the cuts of this container (0 = head cut)
        public bool IsHead;
        public long Placed;     // part area in the container
        public List<Slice> Slices = new List<Slice>();
    }

    internal struct Slice
    {
        public int Offset;
        public int Thickness;
        public Node Child;

        public Slice(int offset, int thickness, Node child) { Offset = offset; Thickness = thickness; Child = child; }
    }
}

using System.Collections.Generic;

namespace easy2cut
{
    /// <summary>
    /// Structure of a cutting layout as a tree: areas are divided by parallel cuts into sub-areas, parts and remnants.
    /// Basis for machine exports that transfer the cut structure instead of coordinates.
    /// Trim cuts are not part of the structure (the saw trims according to its own parameters).
    /// </summary>
    public abstract class PatternNode
    {
        /// <summary>Position on the raw sheet (mm).</summary>
        public RectD Rect { get; set; }
    }

    /// <summary>Area that is divided by parallel cuts of one stage.</summary>
    public sealed class PatternArea : PatternNode
    {
        /// <summary>Direction of the cuts that divide this area. The children lie one after another across it.</summary>
        public CutOrientation CutOrientation { get; set; }

        /// <summary>Stage of the cuts (0 = head cuts, 1 = first stage …), like <see cref="Cut.Level"/>.</summary>
        public int Level { get; set; }

        /// <summary>Head cut level: the children are sections that are processed like separate sheets.</summary>
        public bool IsHead { get; set; }

        /// <summary>Sub-areas, parts and remnants in order from the beginning of the area (smaller coordinate).</summary>
        public List<PatternNode> Children { get; } = new List<PatternNode>();
    }

    /// <summary>A part. Refers to <see cref="SheetLayout.Parts"/>.</summary>
    public sealed class PatternPart : PatternNode
    {
        public int PartIndex { get; set; }
    }

    /// <summary>An offcut (reusable remnant or waste). Refers to <see cref="SheetLayout.Offcuts"/>.</summary>
    public sealed class PatternOffcut : PatternNode
    {
        public int OffcutIndex { get; set; }
    }
}

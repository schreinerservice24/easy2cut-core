using System;

namespace easy2cut.Engine
{
    /// <summary>
    /// Saw and material rules in internal units (1/100 mm), derived once from the <see cref="OptimizationSettings"/>.
    /// Filler, SheetPlanner and LayoutBuilder ask here what the saw can do and what counts as remnant/waste.
    /// </summary>
    internal sealed class CutRules
    {
        /// <summary>Kerf.</summary>
        public int Kerf { get; private set; }

        /// <summary>Maximum cut length; 0 = unlimited.</summary>
        public int MaxCut { get; private set; }

        /// <summary>Waste strips must be 0 or at least this wide; 0 = off.</summary>
        public int MinWaste { get; private set; }

        /// <summary>At most this much may be separated from a part by a recut; int.MaxValue = unlimited.</summary>
        public int MaxTrimWaste { get; private set; }

        /// <summary>Recuts allowed (parts of different heights in one slice of the last stage).</summary>
        public bool AllowTrim { get; private set; }

        /// <summary>Highest stage.</summary>
        public int MaxLevel { get; private set; }

        /// <summary>Both sides at least this large ⇒ reusable remnant; 0 = there are no remnants.</summary>
        public int MinRemnant { get; private set; }

        /// <summary>Additional minimum area for remnants (internal units²); 0 = off.</summary>
        public long MinRemnantArea { get; private set; }

        /// <summary>Trim at the head cut edge of the following sections (including saw blade); 0 = edge counts as clean.</summary>
        public int HeadCutTrim { get; private set; }

        /// <summary>A recut removes 0 or at least this much (including saw blade); 0 = off.</summary>
        public int MinRecutTrim { get; private set; }

        public static CutRules From(OptimizationSettings s)
        {
            return new CutRules
            {
                Kerf = Units.ToInt(s.KerfWidth),
                MaxCut = s.MaxCutLength > 0 ? Units.ToInt(s.MaxCutLength) : 0,
                MinWaste = s.MinWasteWidth > 0 ? Units.ToInt(s.MinWasteWidth) : 0,
                MaxTrimWaste = s.MaxTrimWaste > 0 ? Units.ToInt(s.MaxTrimWaste) : int.MaxValue,
                AllowTrim = s.AllowTrimCuts,
                MaxLevel = s.Mode == OptimizationMode.Strips ? s.Stages : Math.Max(2, s.GuillotineMaxStages),
                MinRemnant = s.MinRemnantSize > 0 ? Units.ToInt(s.MinRemnantSize) : 0,
                MinRemnantArea = s.MinRemnantArea > 0 ? (long)Math.Round(s.MinRemnantArea * 1e6 * Units.Scale * Units.Scale) : 0,
                HeadCutTrim = s.HeadCutTrim > 0 ? Units.ToInt(s.HeadCutTrim) : 0,
                MinRecutTrim = s.MinRecutTrim > 0 ? Units.ToInt(s.MinRecutTrim) : 0,
            };
        }

        /// <summary>Is a cut of this length too long for the saw?</summary>
        public bool TooLong(int length) => MaxCut > 0 && length > MaxCut;

        /// <summary>May an offcut of this thickness (including kerf) be left behind a cut?</summary>
        public bool WasteOk(int after)
        {
            if (after <= 0 || MinWaste <= 0) return true;
            int leftover = after - Kerf;
            if (leftover <= 0) return true;    // the saw blade removes the rest completely
            return leftover >= MinWaste;
        }

        /// <summary>May a part have this much excess in its slice (including kerf), which is then separated by a recut?</summary>
        public bool RecutOk(int gap)
        {
            if (gap <= 0) return true;
            if (!AllowTrim || gap > MaxTrimWaste) return false;
            return RecutGapOk(gap);
        }

        /// <summary>Is the width of a recut section (including kerf) permissible? Without the limits for recuts in general.</summary>
        public bool RecutGapOk(int gap) => gap <= 0 || (gap >= MinRecutTrim && WasteOk(gap));

        /// <summary>Smallest permissible recut section (including kerf) greater than 0.</summary>
        public int MinRecutGap => Math.Max(MinRecutTrim, MinWaste > 0 ? Kerf + MinWaste : 0);

        /// <summary>Does an offcut of this size count as a reusable remnant?</summary>
        public bool IsRemnant(int w, int h)
            => MinRemnant > 0 && Math.Min(w, h) >= MinRemnant && (MinRemnantArea <= 0 || (long)w * h >= MinRemnantArea);
    }
}

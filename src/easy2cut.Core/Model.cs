using System;
using System.Collections.Generic;

namespace easy2cut
{
    // ------------------------------------------------------------------
    // Coordinate system (applies to input and result):
    //   X runs along the sheet length (= grain direction), Y along the sheet width.
    //   The origin (0/0) is a corner of the raw sheet. All dimensions in millimetres.
    // ------------------------------------------------------------------

    /// <summary>A part to be cut (demand).</summary>
    public sealed class Part
    {
        /// <summary>Arbitrary ID chosen by the caller (e.g. index in its own list).</summary>
        public int Id { get; set; }

        /// <summary>Dimension in grain direction (unrotated, parallel to the sheet length / X).</summary>
        public double Length { get; set; }

        /// <summary>Dimension across the grain (unrotated, parallel to the sheet width / Y).</summary>
        public double Width { get; set; }

        public int Quantity { get; set; } = 1;

        /// <summary>May the part be rotated by 90°? (false for grain direction/decor)</summary>
        public bool CanRotate { get; set; } = true;

        /// <summary>Arbitrary object of the caller, passed through to the result.</summary>
        public object Tag { get; set; }

        public Part() { }

        public Part(int id, double length, double width, int quantity = 1, bool canRotate = true)
        {
            Id = id; Length = length; Width = width; Quantity = quantity; CanRotate = canRotate;
        }

        public override string ToString() => $"Part {Id}: {Length} x {Width} (x{Quantity}{(CanRotate ? "" : ", fix")})";
    }

    /// <summary>Defect on a sheet (raw sheet coordinates). May lie anywhere except inside a part.</summary>
    public sealed class Defect
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double SizeX { get; set; }
        public double SizeY { get; set; }

        public Defect() { }
        public Defect(double x, double y, double sizeX, double sizeY) { X = x; Y = y; SizeX = sizeX; SizeY = sizeY; }
    }

    /// <summary>A sheet or sheet format in stock (raw size).</summary>
    public sealed class Sheet
    {
        public int Id { get; set; }

        /// <summary>Raw length (X, grain direction).</summary>
        public double Length { get; set; }

        /// <summary>Raw width (Y).</summary>
        public double Width { get; set; }

        /// <summary>Available quantity. Very large value = unlimited.</summary>
        public int Quantity { get; set; } = 1;

        /// <summary>Smaller number = used first (e.g. remnants = 0, new sheets = 9).</summary>
        public int Priority { get; set; }

        /// <summary>Edge trim per side. TrimStartX = at X=0, TrimEndX = at X=length, etc.</summary>
        public double TrimStartX { get; set; }
        public double TrimEndX { get; set; }
        public double TrimStartY { get; set; }
        public double TrimEndY { get; set; }

        public List<Defect> Defects { get; } = new List<Defect>();

        public object Tag { get; set; }

        public Sheet() { }

        public Sheet(int id, double length, double width, int quantity = 1, double trim = 0, int priority = 0)
        {
            Id = id; Length = length; Width = width; Quantity = quantity; Priority = priority;
            SetTrim(trim);
        }

        /// <summary>Sets the same edge trim on all four sides.</summary>
        public void SetTrim(double trim)
        {
            TrimStartX = TrimEndX = TrimStartY = TrimEndY = trim;
        }

        public override string ToString() => $"Sheet {Id}: {Length} x {Width} (x{Quantity}, Prio {Priority})";
    }

    public enum OptimizationMode
    {
        /// <summary>Strip optimization with a fixed number of stages and a fixed direction of the first stage.</summary>
        Strips = 0,

        /// <summary>Free guillotine: up to GuillotineMaxStages stages; the direction of the first stage is optimized.</summary>
        Guillotine = 1,
    }

    /// <summary>Direction of the cuts of the first stage.</summary>
    public enum FirstCutDirection
    {
        /// <summary>Rip cuts (parallel to X / grain direction) → strips run lengthwise. Head cuts are then crosswise.</summary>
        AlongLength = 0,

        /// <summary>Cross cuts (parallel to Y) first.</summary>
        AlongWidth = 1,

        /// <summary>Try both directions and take the better one (also in Strips mode).</summary>
        Auto = 2,
    }

    public enum CutSequence
    {
        /// <summary>Cut off a strip and divide it immediately, then the next strip.</summary>
        StripByStrip = 0,

        /// <summary>First all cuts of a stage, then divide the strips (corresponds to CutAllStripsFirst).</summary>
        AllStripsFirst = 1,
    }

    /// <summary>All optimization settings. Dimensions in mm.</summary>
    public sealed class OptimizationSettings
    {
        public OptimizationMode Mode { get; set; } = OptimizationMode.Strips;

        /// <summary>Number of stages (Strips only). 2 = strips + cross cuts.</summary>
        public int Stages { get; set; } = 2;

        /// <summary>Maximum number of stages in Guillotine mode. More than 5 hardly helps in practice but costs computing time.</summary>
        public int GuillotineMaxStages { get; set; } = 5;

        /// <summary>
        /// Allows an additional recut in the last stage to separate waste from a part
        /// (parts of different heights in the same strip). false = exact stages.
        /// </summary>
        public bool AllowTrimCuts { get; set; } = true;

        /// <summary>At most this much waste may be separated from a part by a recut. 0 = unlimited.
        /// Corresponds to "only parts of equal height in a strip" with a tolerance.</summary>
        public double MaxTrimWaste { get; set; } = 0;

        public FirstCutDirection FirstCutDirection { get; set; } = FirstCutDirection.AlongLength;

        /// <summary>Kerf (saw blade thickness).</summary>
        public double KerfWidth { get; set; } = 4.4;

        /// <summary>Maximum cutting length of the saw. Longer sheets get variable head cuts. 0 = unlimited.</summary>
        public double MaxCutLength { get; set; } = 0;

        /// <summary>Waste strips must be 0 or at least this wide (risk of breaking / the saw cannot handle them). 0 = off.</summary>
        public double MinWasteWidth { get; set; } = 0;

        /// <summary>
        /// Trim after head cut (including saw blade): sections behind a head cut are trimmed again at the cut edge
        /// (some saws require this because the head cut edge is not suitable as a reference edge). 0 = head cut edge counts as clean.
        /// </summary>
        public double HeadCutTrim { get; set; } = 0;

        /// <summary>
        /// Minimum recut (including saw blade): a recut removes either nothing or at least this much – narrower strips cannot be
        /// recut cleanly. 0 = off.
        /// </summary>
        public double MinRecutTrim { get; set; } = 0;

        /// <summary>Offcuts whose sides are both at least this large count as reusable remnants.</summary>
        public double MinRemnantSize { get; set; } = 300;

        /// <summary>Reusable remnants must additionally have at least this area (m²). 0 = off.</summary>
        public double MinRemnantArea { get; set; } = 0;

        public CutSequence CutSequence { get; set; } = CutSequence.AllStripsFirst;

        /// <summary>Number of optimization passes (more = better, slower).</summary>
        public int Iterations { get; set; } = 200;

        /// <summary>Optional time limit; after it the best result so far is returned.</summary>
        public TimeSpan? TimeLimit { get; set; }

        /// <summary>Seed of the random number generator; same input + same seed = same result.</summary>
        public int Seed { get; set; } = 1;

        /// <summary>How far each decision looks ahead (0–3). Higher = better, considerably slower.</summary>
        public int Lookahead { get; set; } = 2;

        /// <summary>Weight of reusable remnants in the scoring (0 = remnants count for nothing, 1 = like a new sheet).</summary>
        public double RemnantValue { get; set; } = 0.5;

        /// <summary>
        /// Consolidate remnants: if the strips end at different positions, an additional cross cut may be placed behind the
        /// longest strip so that one large remnant is created instead of many narrow ones.
        /// Only used if a reusable remnant results behind it and the score is better.
        /// On the last sheet the parts are additionally pushed together as short as possible.
        /// </summary>
        public bool ConsolidateRemnants { get; set; } = true;

        /// <summary>Independent copy (all settings are value types, so a shallow copy suffices).</summary>
        public OptimizationSettings Clone() => (OptimizationSettings)MemberwiseClone();

        /// <summary>Use multiple cores.</summary>
        public bool Parallel { get; set; } = true;
    }

    // ------------------------------------------------------------------
    // Result
    // ------------------------------------------------------------------

    public enum CutType
    {
        /// <summary>Trim cut (edge trim).</summary>
        Trim = 0,

        /// <summary>Head cut on sheets that are longer than the maximum cutting length.</summary>
        HeadCut = 1,

        /// <summary>Normal stage cut (strip, cross cut, ...).</summary>
        Stage = 2,

        /// <summary>Recut: separates waste from a part.</summary>
        Recut = 3,
    }

    public enum CutOrientation
    {
        /// <summary>Cut runs parallel to X (rip cut).</summary>
        AlongX = 0,

        /// <summary>Cut runs parallel to Y (cross cut).</summary>
        AlongY = 1,
    }

    /// <summary>Axis-aligned rectangle in mm.</summary>
    public struct RectD
    {
        public double X, Y, SizeX, SizeY;
        public RectD(double x, double y, double sizeX, double sizeY) { X = x; Y = y; SizeX = sizeX; SizeY = sizeY; }
        public double Right => X + SizeX;
        public double Top => Y + SizeY;
        public double Area => SizeX * SizeY;
        public override string ToString() => $"[{X:0.##},{Y:0.##} {SizeX:0.##}x{SizeY:0.##}]";
    }

    public sealed class Cut
    {
        /// <summary>Order at the saw (0-based).</summary>
        public int Sequence { get; set; }

        /// <summary>0 = trim/head cut, 1 = first stage, 2 = second stage, ...</summary>
        public int Level { get; set; }

        public CutType Type { get; set; }
        public CutOrientation Orientation { get; set; }

        /// <summary>The material removed by the saw blade (kerf) as a rectangle.</summary>
        public RectD Kerf { get; set; }

        /// <summary>Actual cut thickness (at the edge possibly smaller than the saw blade).</summary>
        public double Thickness => Orientation == CutOrientation.AlongX ? Kerf.SizeY : Kerf.SizeX;

        /// <summary>Cut length.</summary>
        public double Length => Orientation == CutOrientation.AlongX ? Kerf.SizeX : Kerf.SizeY;

        /// <summary>Centre line of the cut.</summary>
        public double StartX => Orientation == CutOrientation.AlongX ? Kerf.X : Kerf.X + Kerf.SizeX / 2;
        public double StartY => Orientation == CutOrientation.AlongX ? Kerf.Y + Kerf.SizeY / 2 : Kerf.Y;
        public double EndX => Orientation == CutOrientation.AlongX ? Kerf.Right : StartX;
        public double EndY => Orientation == CutOrientation.AlongX ? StartY : Kerf.Top;

        public override string ToString() => $"#{Sequence} L{Level} {Type} {Orientation} kerf={Kerf}";
    }

    public sealed class PlacedPart
    {
        public Part Part { get; set; }
        public int PartId => Part.Id;

        /// <summary>Position on the raw sheet.</summary>
        public RectD Rect { get; set; }

        /// <summary>true = part is rotated by 90° (part length parallel to Y).</summary>
        public bool Rotated { get; set; }

        /// <summary>Nesting: rotation angle in degrees; for free angles <see cref="Rect"/> is the bounding rectangle.</summary>
        public int Angle { get; set; }

        /// <summary>Nesting: contour in its position on the raw sheet, arcs as polygon; null = rectangle.</summary>
        public easy2cut.Contours.PartContour Contour { get; set; }

        /// <summary>Area of the part.</summary>
        public double Area => Contour != null ? Contour.PolygonArea() : Rect.Area;

        public override string ToString() => $"Part {PartId} {Rect}{(Rotated ? " rot" : "")}";
    }

    public sealed class Offcut
    {
        public RectD Rect { get; set; }

        /// <summary>Reusable remnant (both sides ≥ MinRemnantSize, no defect).</summary>
        public bool IsRemnant { get; set; }

        public bool ContainsDefect { get; set; }

        public override string ToString() => $"{(IsRemnant ? "Remnant" : "Waste")} {Rect}";
    }

    /// <summary>Cutting layout of a single sheet.</summary>
    public sealed class SheetLayout
    {
        public Sheet Sheet { get; set; }

        /// <summary>Sequential number of the used sheet of this format (0-based).</summary>
        public int SheetInstance { get; set; }

        /// <summary>
        /// Identical layouts carry the same number (1, 2, … in the order of the result) and follow each other directly:
        /// same sheet, same structure, the same part at every position, the same offcuts; sheets with defects always have their own.
        /// Identical layouts can be cut together (also in a stack); their remnants get the same code.
        /// </summary>
        public int PlanGroup { get; set; }

        public List<PlacedPart> Parts { get; } = new List<PlacedPart>();
        public List<Cut> Cuts { get; } = new List<Cut>();
        public List<Offcut> Offcuts { get; } = new List<Offcut>();

        /// <summary>Structure of the layout (areas, parts, offcuts). Indices refer to <see cref="Parts"/> and <see cref="Offcuts"/>.</summary>
        public PatternArea Pattern { get; set; }

        public double SheetArea => Sheet.Length * Sheet.Width;

        public double PartArea
        {
            get { double a = 0; foreach (var p in Parts) a += p.Area; return a; }
        }

        public double RemnantArea
        {
            get { double a = 0; foreach (var o in Offcuts) if (o.IsRemnant) a += o.Rect.Area; return a; }
        }

        /// <summary>Share of part area in the raw sheet.</summary>
        public double Utilization => SheetArea <= 0 ? 0 : PartArea / SheetArea;

        public int HeadCutCount
        {
            get { int n = 0; foreach (var c in Cuts) if (c.Type == CutType.HeadCut) n++; return n; }
        }
    }

    public sealed class UnplacedPart
    {
        public Part Part { get; set; }
        public int Count { get; set; }
        public override string ToString() => $"{Part} not placed: {Count}";
    }

    public sealed class OptimizationResult
    {
        public List<SheetLayout> Layouts { get; } = new List<SheetLayout>();
        public List<UnplacedPart> Unplaced { get; } = new List<UnplacedPart>();

        public int IterationsDone { get; set; }
        public TimeSpan Duration { get; set; }

        /// <summary>Internal score (smaller = better).</summary>
        public double Score { get; set; }

        public bool AllPartsPlaced => Unplaced.Count == 0;

        public double TotalSheetArea { get { double a = 0; foreach (var l in Layouts) a += l.SheetArea; return a; } }
        public double TotalPartArea { get { double a = 0; foreach (var l in Layouts) a += l.PartArea; return a; } }
        public double TotalRemnantArea { get { double a = 0; foreach (var l in Layouts) a += l.RemnantArea; return a; } }
        public double Utilization => TotalSheetArea <= 0 ? 0 : TotalPartArea / TotalSheetArea;
    }

    public sealed class OptimizationProgress
    {
        public int Iteration { get; set; }
        public int TotalIterations { get; set; }
        public int BestSheetCount { get; set; }
        public double BestUtilization { get; set; }

        /// <summary>Iteration/TotalIterations are tenths of a second instead of passes; there are no intermediate results (nesting).</summary>
        public bool TimeBased { get; set; }
    }
}

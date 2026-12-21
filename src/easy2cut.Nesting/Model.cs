using System;
using System.Collections.Generic;
using System.Threading;
using easy2cut.Contours;

namespace easy2cut.Nesting
{
    /// <summary>Part to be nested: shape, quantity and grain.</summary>
    public sealed class NestPart
    {
        public string Name { get; set; }
        public PartContour Contour { get; set; }
        public int Quantity { get; set; } = 1;

        /// <summary>Grain runs parallel to the X axis of the contour: the part may only be rotated by 0° or 180°.</summary>
        public bool FollowsGrain { get; set; }
    }

    /// <summary>Settings of a nesting run. Dimensions in mm.</summary>
    public sealed class NestSettings
    {
        public double SheetLength { get; set; } = 2800;
        public double SheetWidth { get; set; } = 2070;
        public double ToolDiameter { get; set; } = 12;

        /// <summary>Minimum web: material left standing between two tool paths. Distance between two contours = router bit diameter + web.</summary>
        public double MinWeb { get; set; } = 4;

        /// <summary>Edge margin: distance of the contours from the sheet edge.</summary>
        public double Margin { get; set; } = 15;

        /// <summary>Rotation step in degrees; 0 = no rotation.</summary>
        public int RotationStep { get; set; } = 90;

        public bool AllowMirror { get; set; }

        /// <summary>Parts may be placed inside cutouts of other parts.</summary>
        public bool PartInPart { get; set; } = true;

        /// <summary>Maximum distance between the approximating polygons and the true arcs.</summary>
        public double ArcTolerance { get; set; } = 0.25;

        /// <summary>Total time limit in seconds for search and compaction together; 0 = no limit.</summary>
        public double TimeLimitSeconds { get; set; } = 30;

        /// <summary>Number of variants evaluated per search run; 0 = no limit. Use for reproducible runs.</summary>
        public int MaxEvaluations { get; set; }

        /// <summary>Compact the search result afterwards (temporarily allow overlaps and resolve them).</summary>
        public bool Compress { get; set; } = true;

        public int Seed { get; set; } = 1;

        /// <summary>Ends the search early; the best result found so far is returned.</summary>
        public CancellationToken Cancel { get; set; }

        /// <summary>Number of concurrent search runs with different seeds.</summary>
        public int Parallelism { get; set; } = Environment.ProcessorCount;
    }

    /// <summary>
    /// Placement of a part on the sheet. The part is mirrored about the Y axis (if mirrored), rotated by <see cref="Angle"/> and translated
    /// so that the lower left corner of its bounding box lies at X/Y.
    /// </summary>
    public sealed class Placement
    {
        public int PartIndex { get; internal set; }
        public int Angle { get; internal set; }
        public bool Mirrored { get; internal set; }
        public double X { get; internal set; }
        public double Y { get; internal set; }
        public double SizeX { get; internal set; }
        public double SizeY { get; internal set; }

        /// <summary>Polygons in the placed orientation of the part, relative to X/Y; [0] = outer contour, the rest = cutouts. X/Y of each point as a pair.</summary>
        public IReadOnlyList<double[]> Rings { get; internal set; }
    }

    /// <summary>Independent check of a result against the polygonized contours.</summary>
    public sealed class NestValidation
    {
        public bool Ok => Errors == 0;
        public int Errors { get; internal set; }

        /// <summary>Smallest measured distance between two neighbouring parts; infinity if no parts are neighbours.</summary>
        public double MinGap { get; internal set; }

        public double MinEdge { get; internal set; }
    }

    public sealed class NestResult
    {
        public List<List<Placement>> Sheets { get; } = new List<List<Placement>>();

        /// <summary>Parts (index in the input) that do not fit on any sheet; one entry per piece.</summary>
        public List<int> Unplaced { get; } = new List<int>();

        /// <summary>Used length of the last sheet, measured from the start of the sheet.</summary>
        public double LastSheetLength { get; internal set; }

        public double Fitness { get; internal set; }
        public int Evaluations { get; internal set; }
        public TimeSpan Elapsed { get; internal set; }
        public NestValidation Validation { get; internal set; }

        /// <summary>Area of all placed parts in mm².</summary>
        public double PlacedArea { get; internal set; }
    }
}

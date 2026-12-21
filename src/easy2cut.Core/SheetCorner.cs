namespace easy2cut
{
    /// <summary>
    /// Corner of a sheet as drawn (length X horizontal, Y upwards). The optimizer always calculates with origin
    /// <see cref="BottomLeft"/>; other corners are for display only (e.g. the fence/zero point of a machine).
    /// </summary>
    public enum SheetCorner
    {
        BottomLeft = 0,
        TopLeft = 1,
        BottomRight = 2,
        TopRight = 3,
    }

    /// <summary>
    /// Mirrors the coordinates of a sheet so that the chosen corner becomes the origin (0/0) – e.g. to draw and dimension a layout the
    /// way the operator sees it at a saw with this fence position. General geometry without reference to a specific machine.
    /// The mirroring is its own inverse.
    /// </summary>
    public readonly struct CornerTransform
    {
        private readonly double _length, _width;
        private readonly bool _flipX, _flipY;

        public CornerTransform(SheetCorner origin, double sheetLength, double sheetWidth)
        {
            Origin = origin;
            _length = sheetLength;
            _width = sheetWidth;
            _flipX = origin == SheetCorner.BottomRight || origin == SheetCorner.TopRight;
            _flipY = origin == SheetCorner.TopLeft || origin == SheetCorner.TopRight;
        }

        public SheetCorner Origin { get; }

        /// <summary>true = nothing to do (origin bottom left as in the optimizer).</summary>
        public bool IsIdentity => !_flipX && !_flipY;

        public double X(double x) => _flipX ? _length - x : x;

        public double Y(double y) => _flipY ? _width - y : y;

        /// <summary>Rectangle in the mirrored coordinates (again with bottom-left corner and positive size).</summary>
        public RectD Apply(RectD r) => new RectD(
            _flipX ? _length - r.Right : r.X,
            _flipY ? _width - r.Top : r.Y,
            r.SizeX, r.SizeY);
    }
}

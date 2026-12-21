using System;
using System.Collections.Generic;

namespace easy2cut.Engine
{
    /// <summary>Placed part with internal type index (before assignment to the Part objects).</summary>
    internal struct RawPlacement
    {
        public int Type;
        public bool Rotated;
        public IRect Rect;
    }

    internal sealed class RawLayout
    {
        public SheetInfo Info;
        public List<RawPlacement> Parts = new List<RawPlacement>();
        public List<Cut> Cuts = new List<Cut>();
        public List<Offcut> Offcuts = new List<Offcut>();
        public long PartArea;
        public long RemnantArea;

        /// <summary>Structure of the layout; indices refer to <see cref="Parts"/> and <see cref="Offcuts"/>.</summary>
        public PatternArea Pattern;

        /// <summary>Remnant area weighted by shape: area × min(1, shorter side / reference size). Narrow strips count less.</summary>
        public double RemnantQuality;

        /// <summary>Sum of all cut lengths in mm.</summary>
        public double CutLength
        {
            get { double l = 0; foreach (var c in Cuts) l += c.Length; return l; }
        }

        /// <summary>Public result; <paramref name="partOfType"/> assigns each placement its part (in placement order).</summary>
        public SheetLayout ToSheetLayout(Sheet sheet, int instance, Func<int, Part> partOfType)
        {
            var layout = new SheetLayout { Sheet = sheet, SheetInstance = instance, Pattern = Pattern };
            foreach (var p in Parts)
                layout.Parts.Add(new PlacedPart { Part = partOfType(p.Type), Rect = p.Rect.ToMm(), Rotated = p.Rotated });
            layout.Cuts.AddRange(Cuts);
            layout.Offcuts.AddRange(Offcuts);
            return layout;
        }
    }

    /// <summary>
    /// The piece currently being processed (sheet, segment, strip, part): position within the net area and, per edge, the
    /// **margin** that still has to be cut off there (0 = clean edge). The margin lies outside <see cref="Area"/>:
    /// edge trim at the raw edge or trim after a head cut.
    /// </summary>
    /// <remarks>
    /// "Start/End(h)" means the edges at the start/end of the stacking direction of cuts in direction h,
    /// i.e. the edges parallel to cuts in direction h (h = true: bottom/top edge).
    /// </remarks>
    internal struct Piece
    {
        public IRect Area;
        public int MarginX0, MarginX1, MarginY0, MarginY1;

        public int MarginStart(bool h) => h ? MarginY0 : MarginX0;
        public int MarginEnd(bool h) => h ? MarginY1 : MarginX1;
        public bool NeedsTrimStart(bool h) => MarginStart(h) > 0;
        public bool NeedsTrimEnd(bool h) => MarginEnd(h) > 0;

        public Piece WithMargins(bool h, int start, int end)
        {
            var p = this;
            if (h) { p.MarginY0 = start; p.MarginY1 = end; } else { p.MarginX0 = start; p.MarginX1 = end; }
            return p;
        }

        /// <summary>Slice in stacking direction h with the given margins at start and end; the edges across it are kept.</summary>
        public Piece Slice(bool h, int offset, int thickness, int marginStart, int marginEnd)
        {
            var p = WithMargins(h, marginStart, marginEnd);
            p.Area = IRect.Slice(Area, h, offset, thickness);
            return p;
        }
    }

    /// <summary>
    /// Translates the cut tree into parts, cuts (with sequence) and offcuts.
    /// </summary>
    /// <remarks>
    /// Trimming as at the saw – every piece is treated like a small sheet of its own:
    /// <list type="number">
    /// <item>A stage trims the raw edges parallel to its cuts: the start edge first, the end edge
    /// only if the content reaches it (otherwise the last cut separates the rest), and then as the
    /// last cut of the stage. The raw edges across it are passed on to the resulting pieces.</item>
    /// <item>Head cuts do not trim, they only divide. Each segment is then processed like a sheet of its own.</item>
    /// <item>If a cut would be too long for the saw because of cross edges that are not yet trimmed, those cross edges are trimmed first.</item>
    /// </list>
    /// Cuts extend over the whole piece including any remaining edge trims.
    /// </remarks>
    internal sealed class LayoutBuilder
    {
        private readonly CutRules _r;
        private readonly int _kerf;
        private readonly bool _allStripsFirst;

        private RawLayout _l;
        private IRect _raw, _net;
        private IRect[] _defects;

        public LayoutBuilder(CutRules rules, bool allStripsFirst)
        {
            _r = rules; _kerf = rules.Kerf; _allStripsFirst = allStripsFirst;
        }

        public RawLayout Build(SheetPlan plan)
        {
            _l = new RawLayout { Info = plan.Info };
            _raw = plan.Info.Raw;
            _net = plan.Info.Net;
            _defects = plan.Info.Defects;

            var sheet = new Piece
            {
                Area = _net,
                MarginX0 = SheetMarginStart(false), MarginX1 = SheetMarginEnd(false),
                MarginY0 = SheetMarginStart(true), MarginY1 = SheetMarginEnd(true),
            };
            var node = EmitContainer(plan.Root, sheet);
            _l.Pattern = node as PatternArea ?? EmptyArea(plan, node);

            for (int i = 0; i < _l.Cuts.Count; i++) _l.Cuts[i].Sequence = i;
            return _l;
        }

        // ------------------------------------------------------------------
        // Stages
        // ------------------------------------------------------------------

        /// <summary>Sheet without content: an area that consists only of the offcut.</summary>
        private PatternArea EmptyArea(SheetPlan plan, PatternNode offcut)
        {
            var area = new PatternArea { Rect = _net.ToMm(), CutOrientation = Orientation(plan.Root.Horiz), Level = plan.Root.Level, IsHead = plan.Root.IsHead };
            if (offcut != null) area.Children.Add(offcut);
            return area;
        }

        private static CutOrientation Orientation(bool horiz) => horiz ? CutOrientation.AlongX : CutOrientation.AlongY;

        private PatternNode EmitContainer(ContainerNode c, Piece piece)
        {
            bool h = c.Horiz;
            int n = c.Slices.Count;
            if (n == 0) return AddOffcut(c.Slot, piece);
            var area = new PatternArea { Rect = c.Slot.ToMm(), CutOrientation = Orientation(h), Level = c.Level, IsHead = c.IsHead };

            if (_r.TooLong(CutLength(piece, h)) && (piece.NeedsTrimStart(!h) || piece.NeedsTrimEnd(!h)))
                piece = TrimCrossEdgesFirst(piece, h);

            int start = c.Slot.StackStart(h), end = c.Slot.StackEnd(h);
            bool trims = !c.IsHead;   // head cuts only divide

            // start edge
            if (trims && piece.NeedsTrimStart(h))
            {
                AddTrim(piece, h, atStart: true);
                piece = piece.WithMargins(h, 0, piece.MarginEnd(h));
            }

            // cuts between the slices or behind the last slice
            var cuts = new IRect?[n];
            var children = new Piece[n];
            bool closingTrim = false;
            PatternOffcut tail = null;   // offcut behind the last slice – goes to the end of the structure
            IRect? tailTrim = null;      // trim after head cut on the offcut
            for (int i = 0; i < n; i++)
            {
                var s = c.Slices[i];
                int sliceEnd = s.Offset + s.Thickness;
                int next = i < n - 1 ? c.Slices[i + 1].Offset : end;
                int gap = next - sliceEnd;
                bool last = i == n - 1;
                bool reachesEnd = last && gap == 0;

                if (gap > 0) cuts[i] = KerfRect(h, sliceEnd, Math.Min(_kerf, gap), piece);
                else if (reachesEnd && trims && piece.NeedsTrimEnd(h)) { cuts[i] = TrimRect(piece, h, atStart: false); closingTrim = true; }
                if (last && gap > _kerf) tail = Tail(c, piece, sliceEnd, gap, ref tailTrim);

                // Margins are passed on to the sections only for head cuts; a stage has trimmed its own.
                // Behind a head cut the section carries the trim after head cut as a margin.
                int marginStart = trims ? 0 : s.Offset == start ? piece.MarginStart(h) : _r.HeadCutTrim;
                int marginEnd = !trims && reachesEnd ? piece.MarginEnd(h) : 0;
                children[i] = piece.Slice(h, s.Offset, s.Thickness, marginStart, marginEnd);
            }

            var type = c.IsHead ? CutType.HeadCut : CutType.Stage;
            void Cut(int i)
            {
                if (!cuts[i].HasValue) return;
                if (closingTrim && i == n - 1) AddCut(cuts[i].Value, h, 0, CutType.Trim);
                else AddCut(cuts[i].Value, h, c.Level, type);
            }

            void Child(int i)
            {
                var node = EmitChild(c, c.Slices[i].Child, children[i]);
                if (node != null) area.Children.Add(node);
            }

            if (_allStripsFirst)
            {
                for (int i = 0; i < n; i++) Cut(i);
                for (int i = 0; i < n; i++) Child(i);
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    Cut(i);
                    Child(i);
                }
            }
            if (tailTrim.HasValue) AddCut(tailTrim.Value, h, 0, CutType.Trim);
            if (tail != null) area.Children.Add(tail);
            return area;
        }

        /// <summary>
        /// Offcut behind the last slice. Behind a head cut it is trimmed again like any section
        /// (trim after head cut), provided something is left afterwards.
        /// </summary>
        private PatternOffcut Tail(ContainerNode c, Piece piece, int sliceEnd, int gap, ref IRect? trim)
        {
            bool h = c.Horiz;
            int start = sliceEnd + _kerf, length = gap - _kerf;
            int allowance = c.IsHead ? _r.HeadCutTrim : 0;
            if (allowance > 0 && length > allowance)
            {
                int th = Math.Min(_kerf, allowance);
                trim = KerfRect(h, start + allowance - th, th, piece);
                start += allowance;
                length -= allowance;
            }
            return AddOffcut(IRect.Slice(c.Slot, h, start, length), piece);
        }

        private PatternNode EmitChild(ContainerNode parent, Node child, Piece piece)
        {
            switch (child)
            {
                case PartNode p: return EmitPart(parent, p, piece);
                case WasteNode w: return AddOffcut(w.Slot, piece);
                case ContainerNode c: return EmitContainer(c, piece);
                default: return null;
            }
        }

        /// <summary>
        /// Part in a slice of stage <paramref name="parent"/>. Across the slice (direction !h) it is processed like a
        /// mini stage: trim the raw edge at the start, then a recut behind the part or – if the part
        /// reaches the raw edge – trimming at the end.
        /// In the structure a recut part is an area of its own (part + offcut, if any).
        /// </summary>
        private PatternNode EmitPart(ContainerNode parent, PartNode p, Piece piece)
        {
            var rect = new IRect(p.Slot.X, p.Slot.Y, p.SX, p.SY);
            var partNode = new PatternPart { Rect = rect.ToMm(), PartIndex = _l.Parts.Count };
            _l.Parts.Add(new RawPlacement { Type = p.Type, Rotated = p.Rotated, Rect = rect });
            _l.PartArea += rect.Area;

            bool h = parent.Horiz;
            bool v = !h;   // direction of the cuts across the slice
            if (piece.NeedsTrimStart(v))
            {
                AddTrim(piece, v, atStart: true);
                piece = piece.WithMargins(v, 0, piece.MarginEnd(v));
            }

            int partCross = h ? p.SX : p.SY;
            int gap = p.Slot.Extent(h) - partCross;
            if (gap <= 0)
            {
                if (piece.NeedsTrimEnd(v)) AddTrim(piece, v, atStart: false);
                return partNode;
            }

            var area = new PatternArea { Rect = p.Slot.ToMm(), CutOrientation = Orientation(v), Level = parent.Level + 1 };
            area.Children.Add(partNode);
            int pos = p.Slot.CrossStart(h) + partCross;
            AddCut(KerfRect(v, pos, Math.Min(_kerf, gap), piece), v, parent.Level + 1, CutType.Recut);
            if (gap > _kerf)
            {
                var waste = AddOffcut(IRect.Slice(p.Slot, v, pos + _kerf, gap - _kerf), piece);
                if (waste != null) area.Children.Add(waste);
            }
            return area;
        }

        // ------------------------------------------------------------------
        // Trimming
        // ------------------------------------------------------------------

        /// <summary>Edge trim of the sheet at start/end in stacking direction h.</summary>
        private int SheetMarginStart(bool h) => _net.StackStart(h) - _raw.StackStart(h);
        private int SheetMarginEnd(bool h) => _raw.StackEnd(h) - _net.StackEnd(h);

        /// <summary>Length of a cut in direction h through the piece, including any remaining edge trims.</summary>
        private int CutLength(Piece piece, bool h)
            => piece.Area.Extent(h) + piece.MarginStart(!h) + piece.MarginEnd(!h);

        /// <summary>
        /// Cuts in direction h would be too long for the saw including the edge trims: trim the cross edges first
        /// (e.g. raw sheet slightly longer than the maximum cut length).
        /// </summary>
        private Piece TrimCrossEdgesFirst(Piece piece, bool h)
        {
            if (piece.NeedsTrimStart(!h)) AddTrim(piece, !h, atStart: true);
            if (piece.NeedsTrimEnd(!h)) AddTrim(piece, !h, atStart: false);
            return piece.WithMargins(!h, 0, 0);
        }

        private void AddTrim(Piece piece, bool h, bool atStart) => AddCut(TrimRect(piece, h, atStart), h, 0, CutType.Trim);

        /// <summary>Kerf of the trim cut (direction h) at the start or end edge of the piece.</summary>
        private IRect TrimRect(Piece piece, bool h, bool atStart)
        {
            if (atStart)
            {
                int th = Math.Min(_kerf, piece.MarginStart(h));
                return KerfRect(h, piece.Area.StackStart(h) - th, th, piece);
            }
            return KerfRect(h, piece.Area.StackEnd(h), Math.Min(_kerf, piece.MarginEnd(h)), piece);
        }

        /// <summary>Kerf of a cut in direction h at position <paramref name="stackPos"/>, across the whole piece.</summary>
        private IRect KerfRect(bool h, int stackPos, int thickness, Piece piece)
        {
            int spanStart = piece.Area.CrossStart(h) - piece.MarginStart(!h);
            int spanLen = CutLength(piece, h);
            return h ? new IRect(spanStart, stackPos, spanLen, thickness) : new IRect(stackPos, spanStart, thickness, spanLen);
        }

        private void AddCut(IRect kerf, bool horiz, int level, CutType type)
        {
            _l.Cuts.Add(new Cut
            {
                Level = level,
                Type = type,
                Orientation = horiz ? CutOrientation.AlongX : CutOrientation.AlongY,
                Kerf = kerf.ToMm(),
            });
        }

        // ------------------------------------------------------------------
        // Offcuts
        // ------------------------------------------------------------------

        /// <summary>Extends <paramref name="r"/> by the not yet removed margins of the edges of <paramref name="piece"/> it touches.</summary>
        private IRect WithUntrimmedMargins(IRect r, Piece piece)
        {
            int x0 = r.X, y0 = r.Y, x1 = r.Right, y1 = r.Top;
            if (x0 == piece.Area.X) x0 -= piece.MarginX0;
            if (x1 == piece.Area.Right) x1 += piece.MarginX1;
            if (y0 == piece.Area.Y) y0 -= piece.MarginY0;
            if (y1 == piece.Area.Top) y1 += piece.MarginY1;
            return new IRect(x0, y0, x1 - x0, y1 - y0);
        }

        /// <summary>From this shorter side on a remnant counts fully (2 × minimum remnant size, otherwise 600 mm).</summary>
        internal static int QualityReference(int minRemnant) => minRemnant > 0 ? 2 * minRemnant : 600 * Units.Scale;

        /// <summary>
        /// Offcut <paramref name="r"/> (in the net area) from the piece <paramref name="piece"/>. Where the piece still has a
        /// margin (e.g. raw edge), the offcut extends up to there – no trimming was done there.
        /// </summary>
        private PatternOffcut AddOffcut(IRect r, Piece piece)
        {
            if (r.IsEmpty) return null;
            r = WithUntrimmedMargins(r, piece);
            bool defect = false;
            foreach (var d in _defects) if (d.Intersects(r)) { defect = true; break; }
            bool remnant = !defect && _r.IsRemnant(r.W, r.H);
            var node = new PatternOffcut { Rect = r.ToMm(), OffcutIndex = _l.Offcuts.Count };
            _l.Offcuts.Add(new Offcut { Rect = r.ToMm(), IsRemnant = remnant, ContainsDefect = defect });
            if (remnant)
            {
                _l.RemnantArea += r.Area;
                _l.RemnantQuality += r.Area * Math.Min(1.0, Math.Min(r.W, r.H) / (double)QualityReference(_r.MinRemnant));
            }
            return node;
        }
    }
}

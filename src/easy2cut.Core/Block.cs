using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using easy2cut.Resources;

namespace easy2cut
{
    // ------------------------------------------------------------------
    // Block: parts that are cut as one piece (master) and then split up by a fixed recut plan – e.g. the fronts of a cabinet with
    // continuous grain. The arrangement is given as a path on each part (BlockPath); the cut tree is derived from it
    // (BlockPlanner).
    // ------------------------------------------------------------------

    /// <summary>
    /// Position of a part within the block as a path, e.g. "1.2.1". The levels alternate direction: the first number counts sections
    /// along the grain (X, part length), the second counts across it (Y) within that section, the third along it again, and so on.
    /// Counting starts at 1 from the beginning (smaller coordinate); gaps are allowed, only the order matters. Independent of
    /// dimensions.
    /// </summary>
    public sealed class BlockPath : IEquatable<BlockPath>, IComparable<BlockPath>
    {
        private readonly int[] _steps;

        private BlockPath(int[] steps) { _steps = steps; }

        /// <summary>Number per level, each at least 1.</summary>
        public IReadOnlyList<int> Steps => _steps;

        public int Depth => _steps.Length;

        public static BlockPath Of(params int[] steps)
        {
            if (steps == null || steps.Length == 0 || steps.Any(s => s < 1))
                throw new ArgumentException(Messages.BlockPathInvalidSteps);
            return new BlockPath((int[])steps.Clone());
        }

        /// <summary>Parses "1.2.1" (leading and trailing whitespace allowed). Invalid: empty, numbers below 1, empty levels, other characters.</summary>
        public static bool TryParse(string text, out BlockPath path)
        {
            path = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var parts = text.Trim().Split('.');
            var steps = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i];
                if (p.Length == 0 || p.Length > 4 || !p.All(c => c >= '0' && c <= '9')) return false;
                steps[i] = int.Parse(p);
                if (steps[i] < 1) return false;
            }
            path = new BlockPath(steps);
            return true;
        }

        public static BlockPath Parse(string text)
            => TryParse(text, out var p) ? p : throw new FormatException(string.Format(CultureInfo.CurrentCulture, Messages.BlockPathInvalidText, text));

        /// <summary>Does <paramref name="other"/> lie within this slot (i.e. is this path a proper prefix of the other)?</summary>
        public bool IsPrefixOf(BlockPath other)
        {
            if (other == null || other._steps.Length <= _steps.Length) return false;
            for (int i = 0; i < _steps.Length; i++)
                if (_steps[i] != other._steps[i]) return false;
            return true;
        }

        public int CompareTo(BlockPath other)
        {
            if (other == null) return 1;
            int n = Math.Min(_steps.Length, other._steps.Length);
            for (int i = 0; i < n; i++)
                if (_steps[i] != other._steps[i]) return _steps[i].CompareTo(other._steps[i]);
            return _steps.Length.CompareTo(other._steps.Length);
        }

        public bool Equals(BlockPath other) => other != null && _steps.SequenceEqual(other._steps);
        public override bool Equals(object obj) => Equals(obj as BlockPath);
        public override int GetHashCode() => _steps.Aggregate(17, (h, s) => unchecked(h * 31 + s));
        public override string ToString() => string.Join(".", _steps);
    }

    /// <summary>A part of the block together with its slot. The part lies unrotated (length along X).</summary>
    public sealed class BlockMember
    {
        public Part Part { get; set; }
        public BlockPath Path { get; set; }

        public BlockMember() { }
        public BlockMember(Part part, BlockPath path) { Part = part; Path = path; }

        public override string ToString() => $"{Path}: {Part}";
    }

    /// <summary>
    /// Parts that are cut together as a master. All parts have the same quantity = number of identical blocks.
    /// </summary>
    public sealed class PartBlock
    {
        /// <summary>Arbitrary ID chosen by the caller.</summary>
        public int Id { get; set; }

        public List<BlockMember> Members { get; } = new List<BlockMember>();

        /// <summary>Allowance all around the master (mm); trimmed off in the recut plan like an edge trim; 0 = only split up.</summary>
        public double Allowance { get; set; }

        /// <summary>Arbitrary object of the caller.</summary>
        public object Tag { get; set; }

        /// <summary>Number of identical blocks (quantity of the parts); 0 if the parts have different quantities or there are none.</summary>
        public int Quantity
        {
            get
            {
                if (Members.Count == 0 || Members.Any(m => m.Part == null)) return 0;
                int q = Members[0].Part.Quantity;
                return Members.All(m => m.Part.Quantity == q) ? q : 0;
            }
        }

        /// <summary>Checks parts, slots and quantity. Empty list = the block can be planned.</summary>
        public List<string> Validate()
        {
            var errors = new List<string>();
            if (Members.Count == 0) { errors.Add(Messages.BlockHasNoParts); return errors; }
            if (Allowance < 0) errors.Add(Messages.BlockAllowanceNegative);
            foreach (var m in Members)
            {
                if (m.Part == null) { errors.Add(Messages.BlockSlotWithoutPart); continue; }
                if (m.Path == null) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.BlockPartWithoutSlot, m.Part.Id));
                if (m.Part.Length <= 0 || m.Part.Width <= 0) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.PartSizeNotPositive, m.Part.Id));
            }
            if (errors.Count > 0) return errors;

            if (Quantity <= 0) errors.Add(Messages.BlockQuantityMismatch);
            var sorted = Members.OrderBy(m => m.Path).ToList();
            for (int i = 1; i < sorted.Count; i++)
            {
                var a = sorted[i - 1].Path;
                var b = sorted[i].Path;
                if (a.Equals(b)) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.BlockSlotDuplicate, a));
                else if (a.IsPrefixOf(b)) errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.BlockSlotPartAndArea, a, b));
            }
            return errors;
        }
    }

    /// <summary>Result of <see cref="BlockPlanner.Plan"/>: size of the master and recut plan.</summary>
    public sealed class BlockPlan
    {
        public PartBlock Block { get; set; }

        /// <summary>Size of the master in X (grain direction) including allowance.</summary>
        public double Length { get; set; }

        /// <summary>Size of the master in Y including allowance.</summary>
        public double Width { get; set; }

        /// <summary>Number of identical blocks.</summary>
        public int Quantity => Block.Quantity;

        /// <summary>The master may only be rotated if all parts may be rotated.</summary>
        public bool CanRotate => Block.Members.All(m => m.Part.CanRotate);

        /// <summary>
        /// Recut plan: <see cref="SheetLayout.Sheet"/> is the master (edge trim = allowance); the parts lie unrotated in their slots.
        /// </summary>
        public SheetLayout Layout { get; set; }

        /// <summary>
        /// Places that violate the saw rules (e.g. waste strips narrower than the minimum waste width). The plan is fixed – it is
        /// returned anyway; the caller decides whether to have it cut as is.
        /// </summary>
        public List<string> Warnings { get; } = new List<string>();
    }
}

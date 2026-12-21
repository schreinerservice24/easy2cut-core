using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using easy2cut.Resources;

namespace easy2cut.Engine
{
    /// <summary>
    /// Derives the fixed cut tree from the slots of a block: each level of the path is an area whose children lie one after another in
    /// its direction (level 1 along X, level 2 along Y …), with a kerf in between. Across, an area is as large as its largest child;
    /// smaller children are flush at the beginning; the rest behind them is recut or is waste.
    /// </summary>
    internal sealed class BlockTree
    {
        private abstract class Item
        {
            public int SX, SY;
            public int Extent(bool alongX) => alongX ? SX : SY;
        }

        private sealed class Leaf : Item
        {
            public int Member;
            public BlockPath Path;
        }

        private sealed class Group : Item
        {
            /// <summary>Children lie one after another along X (cuts parallel to Y).</summary>
            public bool AlongX;
            /// <summary>Common prefix of the slots in this area, e.g. "1.2"; empty = whole block.</summary>
            public string Prefix;
            public List<Item> Children = new List<Item>();
        }

        private readonly IList<BlockMember> _members;
        private readonly CutRules _r;
        private readonly List<string> _warnings;

        private BlockTree(IList<BlockMember> members, CutRules rules, List<string> warnings)
        {
            _members = members; _r = rules; _warnings = warnings;
        }

        /// <summary>
        /// Cut tree for a validated block (<see cref="PartBlock.Validate"/>); the net area starts at (<paramref name="origin"/>,
        /// <paramref name="origin"/>) and is as large as the content. <see cref="PartNode.Type"/> is the index of the part in
        /// <paramref name="members"/>. Violations of the saw rules are added to <paramref name="warnings"/>.
        /// </summary>
        public static ContainerNode Build(IList<BlockMember> members, CutRules rules, int origin, List<string> warnings)
        {
            var t = new BlockTree(members, rules, warnings);
            var root = Simplify(t.Collect(Enumerable.Range(0, members.Count).ToList(), 0, ""));
            if (!(root is Group g))
            {
                // a single part: an area with one slice, so that it is trimmed like any other
                g = new Group { AlongX = true, Prefix = "" };
                g.Children.Add(root);
            }
            t.Measure(g);
            return (ContainerNode)t.Emit(g, new IRect(origin, origin, g.SX, g.SY), 1);
        }

        /// <summary>Area made of the parts whose slots match up to (excluding) level <paramref name="depth"/>.</summary>
        private Group Collect(List<int> entries, int depth, string prefix)
        {
            var g = new Group { AlongX = depth % 2 == 0, Prefix = prefix };
            foreach (var step in entries.GroupBy(i => _members[i].Path.Steps[depth]).OrderBy(x => x.Key))
            {
                // Validated: a slot is either exactly one part or an area with deeper slots
                int first = step.First();
                if (_members[first].Path.Depth == depth + 1)
                {
                    var p = _members[first].Part;
                    g.Children.Add(new Leaf { Member = first, Path = _members[first].Path, SX = Units.ToInt(p.Length), SY = Units.ToInt(p.Width) });
                }
                else
                {
                    string childPrefix = prefix.Length == 0 ? step.Key.ToString() : prefix + "." + step.Key;
                    g.Children.Add(Collect(step.ToList(), depth + 1, childPrefix));
                }
            }
            return g;
        }

        /// <summary>Areas with only one child are dropped – otherwise there would be a stage without a cut (e.g. if all slots start with "1.").</summary>
        private static Item Simplify(Item item)
        {
            if (!(item is Group g)) return item;
            if (g.Children.Count == 1) return Simplify(g.Children[0]);
            for (int i = 0; i < g.Children.Count; i++) g.Children[i] = Simplify(g.Children[i]);
            return g;
        }

        /// <summary>Dimensions from the inside out: in stacking direction the sum including kerfs, across the largest child.</summary>
        private void Measure(Group g)
        {
            foreach (var c in g.Children.OfType<Group>()) Measure(c);
            int stack = g.Children.Sum(c => c.Extent(g.AlongX)) + _r.Kerf * (g.Children.Count - 1);
            int cross = g.Children.Max(c => c.Extent(!g.AlongX));
            if (g.AlongX) { g.SX = stack; g.SY = cross; } else { g.SX = cross; g.SY = stack; }
        }

        private Node Emit(Item item, IRect slot, int level)
        {
            if (item is Leaf leaf)
                return new PartNode { Slot = slot, Type = leaf.Member, SX = leaf.SX, SY = leaf.SY };

            var g = (Group)item;
            bool horiz = !g.AlongX;   // children along X ⇒ cuts parallel to Y
            var c = new ContainerNode { Slot = slot, Horiz = horiz, Level = level };
            int pos = slot.StackStart(horiz);
            foreach (var child in g.Children)
            {
                int thickness = child.Extent(g.AlongX);
                var childSlot = IRect.Slice(slot, horiz, pos, thickness);
                c.Slices.Add(new Slice(pos, thickness, Emit(child, childSlot, level + 1)));
                if (child is Leaf l) CheckRecut(l, childSlot, horiz);
                pos += thickness + _r.Kerf;
            }
            int tail = slot.StackEnd(horiz) - (pos - _r.Kerf);
            if (tail > 0 && !_r.WasteOk(tail))
                _warnings.Add(string.Format(CultureInfo.CurrentCulture, Messages.BlockWasteStripTooNarrow, Where(g), Units.ToMm(tail - _r.Kerf)));
            return c;
        }

        /// <summary>A part that is narrower across than its slice is recut – only allowed from the minimum width upwards.</summary>
        private void CheckRecut(Leaf leaf, IRect slot, bool horiz)
        {
            int gap = slot.Extent(horiz) - leaf.Extent(horiz);
            if (gap > 0 && !_r.RecutGapOk(gap))
                _warnings.Add(string.Format(CultureInfo.CurrentCulture, Messages.BlockRecutTooNarrow, leaf.Path, Units.ToMm(gap)));
        }

        private static string Where(Group g) => g.Prefix.Length == 0 ? Messages.BlockLocationMaster : string.Format(CultureInfo.CurrentCulture, Messages.BlockLocationArea, g.Prefix);
    }
}

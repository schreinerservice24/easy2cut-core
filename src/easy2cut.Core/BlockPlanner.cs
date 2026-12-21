using System;
using easy2cut.Engine;
using easy2cut.Resources;

namespace easy2cut
{
    /// <summary>
    /// Plans a block: size of the master and a fixed recut plan that splits it into its parts. Nothing is optimized – the
    /// arrangement is given by the slots. The caller optimizes the master like any other part (<see cref="BlockPlan.Length"/>,
    /// <see cref="BlockPlan.Width"/>, <see cref="BlockPlan.Quantity"/>, <see cref="BlockPlan.CanRotate"/>).
    /// <example>
    /// var plan = BlockPlanner.Plan(block, settings);
    /// var master = new Part(id, plan.Length, plan.Width, plan.Quantity, plan.CanRotate);
    /// </example>
    /// </summary>
    public static class BlockPlanner
    {
        /// <summary>
        /// Plans the block with kerf, cut sequence and saw rules from <paramref name="settings"/>. The recut plan trims off the
        /// allowance like an edge trim and then splits up, as on any sheet (trimming, recuts, remnants).
        /// </summary>
        /// <exception cref="ArgumentException">The block is invalid (<see cref="PartBlock.Validate"/>).</exception>
        public static BlockPlan Plan(PartBlock block, OptimizationSettings settings)
        {
            if (block == null) throw new ArgumentNullException(nameof(block));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            var errors = block.Validate();
            if (errors.Count > 0) throw new ArgumentException(string.Join(" ", errors), nameof(block));
            if (settings.KerfWidth < 0) throw new ArgumentException(Messages.KerfNegative, nameof(settings));

            var rules = CutRules.From(settings);
            var plan = new BlockPlan { Block = block };
            int allowance = Units.ToInt(block.Allowance);
            var root = BlockTree.Build(block.Members, rules, allowance, plan.Warnings);

            var net = root.Slot;
            var raw = new IRect(0, 0, net.W + 2 * allowance, net.H + 2 * allowance);
            var sheet = new Sheet(block.Id, Units.ToMm(raw.W), Units.ToMm(raw.H), block.Quantity, Units.ToMm(allowance)) { Tag = block.Tag };
            var info = new SheetInfo { Sheet = sheet, Raw = raw, Net = net, Defects = new IRect[0], Quantity = sheet.Quantity };
            var layout = new LayoutBuilder(rules, settings.CutSequence == CutSequence.AllStripsFirst)
                .Build(new SheetPlan { Info = info, Root = root, FirstHoriz = root.Horiz });

            plan.Length = sheet.Length;
            plan.Width = sheet.Width;
            plan.Layout = layout.ToSheetLayout(sheet, 0, i => block.Members[i].Part);
            return plan;
        }
    }
}

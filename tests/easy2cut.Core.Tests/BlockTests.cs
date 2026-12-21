using System;
using System.Collections.Generic;
using System.Linq;
using easy2cut;

namespace easy2cut.Tests
{
    /// <summary>Blocks (front layouts): slots, cut tree, master size and recut plan.</summary>
    public class BlockTests
    {
        private static OptimizationSettings Settings(Action<OptimizationSettings>? configure = null)
        {
            var s = new OptimizationSettings { KerfWidth = 4, MinRemnantSize = 200 };
            configure?.Invoke(s);
            return s;
        }

        private static PartBlock Block(double allowance, params (string Path, double Length, double Width)[] members)
        {
            var b = new PartBlock { Allowance = allowance };
            for (int i = 0; i < members.Length; i++)
                b.Members.Add(new BlockMember(new Part(i + 1, members[i].Length, members[i].Width, 1, canRotate: false), BlockPath.Parse(members[i].Path)));
            return b;
        }

        private static BlockPlan PlanAndValidate(PartBlock block, OptimizationSettings? s = null)
        {
            s ??= Settings();
            var plan = BlockPlanner.Plan(block, s);
            var errors = LayoutValidator.Validate(plan, s);
            Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
            return plan;
        }

        private static RectD At(BlockPlan plan, string path)
        {
            var member = plan.Block.Members.Single(m => m.Path.ToString() == path);
            return plan.Layout.Parts.Single(p => p.Part == member.Part).Rect;
        }

        private static void AssertAt(BlockPlan plan, string path, double x, double y)
        {
            var r = At(plan, path);
            Assert.True(Math.Abs(r.X - x) < 0.01 && Math.Abs(r.Y - y) < 0.01, $"Slot {path} is at {r}, expected ({x}/{y}).");
        }

        // ------------------------------------------------------------------
        // Slot
        // ------------------------------------------------------------------

        [Theory]
        [InlineData("1", "1")]
        [InlineData(" 1.2.3 ", "1.2.3")]
        [InlineData("10.01", "10.1")]
        public void Path_Parses(string text, string expected)
        {
            Assert.True(BlockPath.TryParse(text, out var p));
            Assert.Equal(expected, p.ToString());
        }

        [Theory]
        [InlineData("")]
        [InlineData("0")]
        [InlineData("1..2")]
        [InlineData("1.")]
        [InlineData("-1")]
        [InlineData("1,2")]
        [InlineData("A")]
        public void Path_RejectsInvalid(string text)
        {
            Assert.False(BlockPath.TryParse(text, out _));
        }

        [Fact]
        public void Path_OrdersByLevelsAndKnowsPrefix()
        {
            var paths = new[] { "2", "1.10", "1.2", "1" }.Select(BlockPath.Parse).OrderBy(p => p).Select(p => p.ToString());
            Assert.Equal(new[] { "1", "1.2", "1.10", "2" }, paths);
            Assert.True(BlockPath.Parse("1").IsPrefixOf(BlockPath.Parse("1.2")));
            Assert.False(BlockPath.Parse("1").IsPrefixOf(BlockPath.Parse("1")));
            Assert.False(BlockPath.Parse("1.2").IsPrefixOf(BlockPath.Parse("1.20")));
        }

        // ------------------------------------------------------------------
        // Validation
        // ------------------------------------------------------------------

        [Fact]
        public void Validate_FindsDuplicatePrefixAndQuantity()
        {
            Assert.Contains(Block(0, ("1", 300, 500), ("1", 400, 500)).Validate(), e => e.Contains("occupied twice"));
            Assert.Contains(Block(0, ("1", 300, 500), ("1.2", 400, 500)).Validate(), e => e.Contains("both a part and an area"));

            var b = Block(0, ("1", 300, 500), ("2", 400, 500));
            b.Members[1].Part.Quantity = 2;
            Assert.Contains(b.Validate(), e => e.Contains("same quantity"));
            Assert.Throws<ArgumentException>(() => BlockPlanner.Plan(b, Settings()));

            var missing = Block(0, ("1", 300, 500), ("2", 400, 500));
            missing.Members[1].Path = null!;
            Assert.Contains(missing.Validate(), e => e.Contains("has no slot"));
        }

        // ------------------------------------------------------------------
        // Arrangement and master size
        // ------------------------------------------------------------------

        [Fact]
        public void Stack_AlongGrain_InPathOrder()
        {
            // Drawer fronts of equal width: length = grain, one after another along X, kerf in between
            var plan = PlanAndValidate(Block(0, ("2", 400, 500), ("1", 300, 500), ("3", 200, 500)));
            Assert.Equal(300 + 4 + 400 + 4 + 200, plan.Length, 2);
            Assert.Equal(500, plan.Width, 2);
            AssertAt(plan, "1", 0, 0);
            AssertAt(plan, "2", 304, 0);
            AssertAt(plan, "3", 708, 0);
            Assert.Empty(plan.Layout.Offcuts);
            Assert.Equal(2, plan.Layout.Cuts.Count);
            Assert.Empty(plan.Warnings);
        }

        [Fact]
        public void Row_AcrossGrain()
        {
            var plan = PlanAndValidate(Block(0, ("1.1", 700, 400), ("1.2", 700, 450)));
            Assert.Equal(700, plan.Length, 2);
            Assert.Equal(854, plan.Width, 2);
            AssertAt(plan, "1.1", 0, 0);
            AssertAt(plan, "1.2", 0, 404);
        }

        [Fact]
        public void Gaps_InNumbering_OnlyOrderCounts()
        {
            var plan = PlanAndValidate(Block(0, ("7", 200, 500), ("1", 300, 500), ("3", 400, 500)));
            AssertAt(plan, "1", 0, 0);
            AssertAt(plan, "3", 304, 0);
            AssertAt(plan, "7", 708, 0);
        }

        [Fact]
        public void Nested_TallDoorBesideDoorsAndDrawers()
        {
            // Pair of doors above two drawers, next to it a door over the full height (grain vertical = X)
            double tall = 700 + 4 + 200 + 4 + 250;
            var plan = PlanAndValidate(Block(0,
                ("1.1.1.1", 700, 400), ("1.1.1.2", 700, 400),
                ("1.1.2", 200, 804), ("1.1.3", 250, 804),
                ("1.2", tall, 500)));

            Assert.Equal(tall, plan.Length, 2);
            Assert.Equal(804 + 4 + 500, plan.Width, 2);
            AssertAt(plan, "1.1.1.1", 0, 0);
            AssertAt(plan, "1.1.1.2", 0, 404);
            AssertAt(plan, "1.1.2", 704, 0);
            AssertAt(plan, "1.1.3", 908, 0);
            AssertAt(plan, "1.2", 0, 808);
            Assert.Empty(plan.Layout.Offcuts);

            // The leading "1." does not produce a stage without a cut: the first stage separates the tall door (across the grain)
            Assert.Equal(CutOrientation.AlongX, plan.Layout.Pattern.CutOrientation);
            Assert.Equal(2, plan.Layout.Pattern.Children.Count);
            Assert.Equal(3, plan.Layout.Cuts.Max(c => c.Level));
        }

        [Fact]
        public void UnequalWidths_StartAligned_RestIsRecut()
        {
            var plan = PlanAndValidate(Block(0, ("1", 300, 500), ("2", 400, 480)));
            Assert.Equal(500, plan.Width, 2);
            AssertAt(plan, "2", 304, 0);
            var recut = Assert.Single(plan.Layout.Cuts, c => c.Type == CutType.Recut);
            Assert.Equal(480, recut.Kerf.Y, 2);
            var waste = Assert.Single(plan.Layout.Offcuts);
            Assert.Equal(16, waste.Rect.SizeY, 2);
        }

        [Fact]
        public void SinglePart_IsItsOwnMaster()
        {
            var plan = PlanAndValidate(Block(5, ("1", 700, 400)));
            Assert.Equal(710, plan.Length, 2);
            Assert.Equal(410, plan.Width, 2);
            AssertAt(plan, "1", 5, 5);
        }

        [Fact]
        public void MemberOrder_DoesNotMatter()
        {
            var a = PlanAndValidate(Block(0, ("1.1", 700, 400), ("1.2", 700, 400), ("2", 200, 804)));
            var b = PlanAndValidate(Block(0, ("2", 200, 804), ("1.2", 700, 400), ("1.1", 700, 400)));
            foreach (var path in new[] { "1.1", "1.2", "2" })
                Assert.Equal(At(a, path).ToString(), At(b, path).ToString());
        }

        // ------------------------------------------------------------------
        // Allowance and trimming
        // ------------------------------------------------------------------

        [Fact]
        public void NoAllowance_OnlySeparates()
        {
            var plan = PlanAndValidate(Block(0, ("1", 300, 500), ("2", 400, 500)));
            Assert.DoesNotContain(plan.Layout.Cuts, c => c.Type == CutType.Trim);
            Assert.Equal(0, plan.Layout.Sheet.TrimStartX);
        }

        [Fact]
        public void Allowance_IsTrimmedAllAround()
        {
            var plan = PlanAndValidate(Block(10, ("1", 300, 500), ("2", 400, 500)));
            Assert.Equal(300 + 4 + 400 + 20, plan.Length, 2);
            Assert.Equal(520, plan.Width, 2);
            Assert.Equal(10, plan.Layout.Sheet.TrimStartY);
            AssertAt(plan, "1", 10, 10);
            AssertAt(plan, "2", 314, 10);
            Assert.Contains(plan.Layout.Cuts, c => c.Type == CutType.Trim);
        }

        [Fact]
        public void Master_RotatesOnlyIfAllPartsMay()
        {
            var b = Block(0, ("1", 300, 500), ("2", 400, 500));
            Assert.False(BlockPlanner.Plan(b, Settings()).CanRotate);
            foreach (var m in b.Members) m.Part.CanRotate = true;
            Assert.True(BlockPlanner.Plan(b, Settings()).CanRotate);
        }

        [Fact]
        public void Quantity_IsThatOfTheParts()
        {
            var b = Block(0, ("1", 300, 500), ("2", 400, 500));
            foreach (var m in b.Members) m.Part.Quantity = 3;
            var plan = PlanAndValidate(b);
            Assert.Equal(3, plan.Quantity);
            Assert.Equal(3, plan.Layout.Sheet.Quantity);
        }

        // ------------------------------------------------------------------
        // Saw rules: fixed plan, violations as warnings
        // ------------------------------------------------------------------

        [Fact]
        public void NarrowRecut_IsWarned()
        {
            // 10 mm excess including saw blade -> 6 mm waste, less than the minimum waste of 10
            var s = Settings(x => x.MinWasteWidth = 10);
            var plan = PlanAndValidate(Block(0, ("1.1", 700, 400), ("1.2", 690, 400)), s);
            Assert.Contains(plan.Warnings, w => w.Contains("Slot 1.2") && w.Contains("recut"));
        }

        [Fact]
        public void NarrowTail_IsWarned()
        {
            // Two parts one above the other (604 long) next to a 700 long door: 96 mm left over in area 1.1, of which 92 mm is waste
            var s = Settings(x => x.MinWasteWidth = 100);
            var plan = PlanAndValidate(Block(0, ("1.1.1", 300, 400), ("1.1.2", 300, 400), ("1.2", 700, 400)), s);
            Assert.Contains(plan.Warnings, w => w.Contains("area 1.1") && w.Contains("92"));
        }

        [Fact]
        public void WideEnoughRest_IsNoWarning()
        {
            var s = Settings(x => x.MinWasteWidth = 50);
            var plan = PlanAndValidate(Block(0, ("1.1.1", 300, 400), ("1.1.2", 300, 400), ("1.2", 700, 400)), s);
            Assert.Empty(plan.Warnings);
        }
    }
}

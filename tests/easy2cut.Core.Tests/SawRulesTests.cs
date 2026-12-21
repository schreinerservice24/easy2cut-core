using System;
using System.Collections.Generic;
using System.Linq;
using easy2cut;
using Xunit;

namespace easy2cut.Tests
{
    /// <summary>Saw rules: trim after head cut, minimum recut, minimum remnant area.</summary>
    public class SawRulesTests
    {
        private static OptimizationResult Run(OptimizationSettings s, List<Part> parts, List<Sheet> sheets)
        {
            var r = new Optimizer(s).Optimize(parts, sheets);
            var errors = LayoutValidator.Validate(r, parts, s);
            Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
            return r;
        }

        private static OptimizationSettings Settings(Action<OptimizationSettings> configure)
        {
            var s = new OptimizationSettings { KerfWidth = 4.8, MinRemnantSize = 300, Iterations = 10, Parallel = false };
            configure(s);
            return s;
        }

        // Four strips of one part 900 x 500 each; behind them a head cut and a large remnant.
        private static List<Part> FourStrips() => new List<Part> { new Part(1, 900, 500, 4, canRotate: false) };
        private static List<Sheet> Sheet2800() => new List<Sheet> { new Sheet(1, 2800, 2070, 1, trim: 15) };

        private static Offcut Remnant(OptimizationResult r) => Assert.Single(r.Layouts.Single().Offcuts, o => o.IsRemnant);

        [Fact]
        public void HeadCutTrim_ShortensRemnantBehindHeadCut()
        {
            var withoutRule = Remnant(Run(Settings(x => { }), FourStrips(), Sheet2800()));
            Assert.Equal(2800 - 15 - 900 - 4.8, withoutRule.Rect.SizeX, 1);    // 1880.2

            var r = Run(Settings(x => x.HeadCutTrim = 6), FourStrips(), Sheet2800());
            var rest = Remnant(r);
            Assert.Equal(2800 - 15 - 900 - 4.8 - 6, rest.Rect.SizeX, 1);   // 1874.2 – verified by hand
            Assert.Equal(2070, rest.Rect.SizeY, 1);                        // up to the raw edges

            // The remnant is trimmed after the head cut: trim cut directly in front of the remnant.
            var cuts = r.Layouts.Single().Cuts;
            Assert.Contains(cuts, c => c.Type == CutType.Trim && c.Orientation == CutOrientation.AlongY && Math.Abs(c.Kerf.Right - rest.Rect.X) < 0.01);
        }

        [Fact]
        public void HeadCutTrim_SectionsBehindHeadCutStartAfterAllowance()
        {
            // Overlong sheet: sections behind a head cut only start after kerf + trim.
            var parts = new List<Part> { new Part(1, 900, 400, 12), new Part(2, 600, 300, 10) };
            var s = Settings(x => { x.MaxCutLength = 3100; x.HeadCutTrim = 6; x.ConsolidateRemnants = false; });
            var r = Run(s, parts, new List<Sheet> { new Sheet(1, 5600, 2070, 3, trim: 15) });
            int checkedSections = 0;
            foreach (var l in r.Layouts)
                foreach (var head in l.Cuts.Where(c => c.Type == CutType.HeadCut))
                {
                    var behind = l.Parts.Where(p => p.Rect.X > head.Kerf.Right - 0.01).ToList();
                    if (behind.Count == 0) continue;
                    Assert.True(behind.Min(p => p.Rect.X) >= head.Kerf.Right + 6 - 0.01, $"Part too close to head cut {head}");
                    checkedSections++;
                }
            Assert.True(checkedSections > 0, "No head cut with parts behind it – test case checks nothing.");
        }

        /// <summary>Width separated from parts by recuts (areas "part + waste, if any" in the structure).</summary>
        private static IEnumerable<double> RecutGaps(SheetLayout l)
        {
            var result = new List<double>();
            void Visit(PatternNode n)
            {
                if (!(n is PatternArea a)) return;
                if (a.Children.Count >= 1 && a.Children[0] is PatternPart p && a.Children.Skip(1).All(c => c is PatternOffcut) && a.Children.Count <= 2)
                {
                    bool alongX = a.CutOrientation == CutOrientation.AlongX;
                    double gap = alongX ? a.Rect.SizeY - p.Rect.SizeY : a.Rect.SizeX - p.Rect.SizeX;
                    if (gap > 0.001) result.Add(gap);
                }
                foreach (var c in a.Children) Visit(c);
            }
            Visit(l.Pattern);
            return result;
        }

        [Fact]
        public void MinRecutTrim_NoNarrowRecuts()
        {
            // Only one strip (net 500) fits on the sheet: part 2 is 5 mm narrower and would need a 5 mm recut.
            var parts = new List<Part> { new Part(1, 900, 500, 2, canRotate: false), new Part(2, 900, 495, 1, canRotate: false) };
            var sheets = new List<Sheet> { new Sheet(1, 2800, 530, 1, trim: 15) };

            var withoutRule = Run(Settings(x => x.Stages = 2), parts, sheets);
            Assert.True(withoutRule.AllPartsPlaced);
            Assert.Contains(withoutRule.Layouts.SelectMany(RecutGaps), g => g < 10);   // cross-check: without the rule the narrow recut occurs

            var withRule = Run(Settings(x => { x.Stages = 2; x.MinRecutTrim = 10; }), parts, sheets);
            Assert.DoesNotContain(withRule.Layouts.SelectMany(RecutGaps), g => g < 10 - 0.001);
            Assert.Equal(1, Assert.Single(withRule.Unplaced).Count);                 // part 2 cannot be produced this way
        }

        [Fact]
        public void MinRemnantArea_SmallPiecesAreWaste()
        {
            // Behind the strips 1880 x 2070 (3.9 m²) remain – with a minimum area of 4 m² this is no remnant.
            var r = Run(Settings(x => x.MinRemnantArea = 4.0), FourStrips(), Sheet2800());
            Assert.DoesNotContain(r.Layouts.Single().Offcuts, o => o.IsRemnant);

            var r2 = Run(Settings(x => x.MinRemnantArea = 3.0), FourStrips(), Sheet2800());
            Assert.Single(r2.Layouts.Single().Offcuts, o => o.IsRemnant);
        }
    }
}

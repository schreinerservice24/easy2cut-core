using System;
using System.Collections.Generic;
using System.Linq;
using easy2cut;
using Xunit;

namespace easy2cut.Tests
{
    public class OptimizerTests
    {
        private static OptimizationSettings Settings(Action<OptimizationSettings>? configure = null)
        {
            var s = new OptimizationSettings
            {
                KerfWidth = 4,
                Iterations = 30,
                MinRemnantSize = 200,
                Parallel = false,
            };
            configure?.Invoke(s);
            return s;
        }

        private static OptimizationResult RunAndValidate(OptimizationSettings s, List<Part> parts, List<Sheet> sheets)
        {
            var result = new Optimizer(s).Optimize(parts, sheets);
            var errors = LayoutValidator.Validate(result, parts, s);
            Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
            return result;
        }

        [Fact]
        public void SinglePart_FitsOnSheet()
        {
            var parts = new List<Part> { new Part(1, 800, 400) };
            var sheets = new List<Sheet> { new Sheet(1, 2800, 2070, 5) };
            var r = RunAndValidate(Settings(), parts, sheets);
            Assert.True(r.AllPartsPlaced);
            Assert.Single(r.Layouts);
            Assert.Single(r.Layouts[0].Parts);
        }

        [Fact]
        public void Kerf_IsRespected_BetweenParts()
        {
            // 2 x 1000 + 4 kerf = 2004 -> fits exactly on a 2004 sheet
            var parts = new List<Part> { new Part(1, 1000, 500, 2, canRotate: false) };
            var fits = RunAndValidate(Settings(), parts, new List<Sheet> { new Sheet(1, 2004, 500, 5) });
            Assert.Single(fits.Layouts);

            // 2003 is no longer enough -> two sheets
            var tooSmall = RunAndValidate(Settings(), parts, new List<Sheet> { new Sheet(1, 2003, 500, 5) });
            Assert.Equal(2, tooSmall.Layouts.Count);
        }

        [Fact]
        public void Rotation_NotAllowed_IsRespected()
        {
            // part only fits rotated – but must not be rotated
            var parts = new List<Part> { new Part(1, 1500, 600, 1, canRotate: false) };
            var r = RunAndValidate(Settings(), parts, new List<Sheet> { new Sheet(1, 1000, 2000, 1) });
            Assert.False(r.AllPartsPlaced);
            Assert.Equal(1, r.Unplaced.Sum(u => u.Count));
        }

        [Fact]
        public void Rotation_Allowed_IsUsed()
        {
            var parts = new List<Part> { new Part(1, 1500, 600, 1, canRotate: true) };
            var r = RunAndValidate(Settings(), parts, new List<Sheet> { new Sheet(1, 1000, 2000, 1) });
            Assert.True(r.AllPartsPlaced);
            Assert.True(r.Layouts[0].Parts[0].Rotated);
        }

        [Fact]
        public void Unplaceable_PartIsReported()
        {
            var parts = new List<Part> { new Part(1, 500, 500, 3), new Part(2, 5000, 3000, 1) };
            var r = RunAndValidate(Settings(), parts, new List<Sheet> { new Sheet(1, 2800, 2070, 10) });
            Assert.Single(r.Unplaced);
            Assert.Equal(2, r.Unplaced[0].Part.Id);
        }

        [Fact]
        public void Strips_ExactStages_NoRecuts()
        {
            var s = Settings(x => { x.Mode = OptimizationMode.Strips; x.Stages = 2; x.AllowTrimCuts = false; });
            var parts = new List<Part> { new Part(1, 600, 400, 10), new Part(2, 450, 400, 6), new Part(3, 700, 300, 5) };
            var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 2800, 2070, 10, trim: 10) });
            Assert.True(r.AllPartsPlaced);
            Assert.DoesNotContain(r.Layouts.SelectMany(l => l.Cuts), c => c.Type == CutType.Recut);
            Assert.All(r.Layouts.SelectMany(l => l.Cuts).Where(c => c.Type == CutType.Stage), c => Assert.InRange(c.Level, 1, 2));
        }

        [Fact]
        public void Strips_FirstStageCuts_RunAlongLength()
        {
            var s = Settings(x => { x.Mode = OptimizationMode.Strips; x.Stages = 2; });
            var parts = new List<Part> { new Part(1, 600, 400, 12), new Part(2, 300, 250, 8) };
            var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 2800, 2070, 10) });
            foreach (var c in r.Layouts.SelectMany(l => l.Cuts).Where(c => c.Type == CutType.Stage && c.Level == 1))
                Assert.Equal(CutOrientation.AlongX, c.Orientation);
        }

        [Fact]
        public void Strips_MaxTrimWaste_LimitsHeightDifference()
        {
            var s = Settings(x => { x.Mode = OptimizationMode.Strips; x.Stages = 2; x.MaxTrimWaste = 20; });
            var parts = new List<Part> { new Part(1, 500, 400, 4, false), new Part(2, 500, 390, 4, false), new Part(3, 500, 200, 4, false) };
            var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 2800, 2070, 5) });
            Assert.True(r.AllPartsPlaced);
            // waste per recut (kerf + separated piece) at most 20 mm
            foreach (var l in r.Layouts)
                foreach (var c in l.Cuts.Where(c => c.Type == CutType.Recut))
                {
                    Assert.Equal(CutOrientation.AlongX, c.Orientation);
                    var waste = l.Offcuts.FirstOrDefault(o =>
                        Math.Abs(o.Rect.X - c.Kerf.X) < 0.01 && Math.Abs(o.Rect.Y - c.Kerf.Top) < 0.01);
                    double gap = c.Thickness + (waste?.Rect.SizeY ?? 0);
                    Assert.True(gap <= 20.01, $"Recut waste {gap}");
                }
            // 200 parts must not go into a 400 strip
            Assert.Contains(r.Layouts.SelectMany(l => l.Parts), p => p.Part.Id == 3);
        }

        [Fact]
        public void Guillotine_FreeMode_IsValid()
        {
            var s = Settings(x => { x.Mode = OptimizationMode.Guillotine; });
            var parts = new List<Part> { new Part(1, 720, 560, 7), new Part(2, 400, 300, 9), new Part(3, 1200, 200, 4), new Part(4, 350, 350, 6) };
            var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 2800, 2070, 10, trim: 8) });
            Assert.True(r.AllPartsPlaced);
        }

        [Fact]
        public void HeadCut_LongSheet_RespectsMaxCutLength()
        {
            var s = Settings(x => { x.MaxCutLength = 3000; x.Stages = 2; });
            var parts = new List<Part> { new Part(1, 800, 600, 10), new Part(2, 1200, 400, 6) };
            var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 5600, 2070, 5, trim: 10) });
            Assert.True(r.AllPartsPlaced);
            Assert.All(r.Layouts.SelectMany(l => l.Cuts), c => Assert.True(c.Length <= 3000 + 0.01, c.ToString()));
            Assert.Contains(r.Layouts.SelectMany(l => l.Cuts), c => c.Type == CutType.HeadCut);
        }

        [Fact]
        public void HeadCut_IsVariable_NotFixedAtMaxLength()
        {
            // Parts 1300 long: two fit one after another (2604) – a head cut at 3000 would be wasteful.
            var s = Settings(x => { x.MaxCutLength = 3000; x.Stages = 2; x.KerfWidth = 4; });
            var parts = new List<Part> { new Part(1, 1300, 500, 4, canRotate: false) };
            var sheet = new Sheet(1, 5000, 2070, 1);
            var r = RunAndValidate(s, parts, new List<Sheet> { sheet });
            Assert.True(r.AllPartsPlaced);
            var head = r.Layouts[0].Cuts.Where(c => c.Type == CutType.HeadCut).ToList();
            Assert.NotEmpty(head);
            Assert.True(head[0].Kerf.X < 2700, $"Head cut at {head[0].Kerf.X}");
            // The rest behind the head cut remains one large reusable remnant
            Assert.Contains(r.Layouts[0].Offcuts, o => o.IsRemnant && o.Rect.SizeX > 2000 && o.Rect.SizeY > 2000);
        }

        [Fact]
        public void HeadCut_TooWideSheet_IsNotUsed()
        {
            // The (cross) head cut would also be longer than 3000 -> sheet cannot be cut
            var s = Settings(x => { x.MaxCutLength = 3000; });
            var parts = new List<Part> { new Part(1, 500, 500, 1) };
            var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 5000, 3100, 1) });
            Assert.False(r.AllPartsPlaced);
        }

        [Fact]
        public void Defects_AreNeverInsideParts()
        {
            var sheet = new Sheet(1, 2800, 2070, 3, trim: 10);
            sheet.Defects.Add(new Defect(400, 300, 80, 60));
            sheet.Defects.Add(new Defect(1500, 1200, 150, 40));
            sheet.Defects.Add(new Defect(2500, 50, 30, 30));
            var parts = new List<Part> { new Part(1, 600, 400, 14), new Part(2, 300, 300, 10) };
            foreach (var mode in new[] { OptimizationMode.Strips, OptimizationMode.Guillotine })
            {
                var s = Settings(x => x.Mode = mode);
                var r = RunAndValidate(s, parts, new List<Sheet> { sheet });
                Assert.True(r.Layouts[0].Parts.Count > 0);
            }
        }

        [Fact]
        public void SheetPriority_RemnantsAreUsedFirst()
        {
            var remnant = new Sheet(10, 1200, 800, 1, priority: 0);
            var full = new Sheet(20, 2800, 2070, 10, priority: 9);
            var parts = new List<Part> { new Part(1, 500, 350, 4) };
            var r = RunAndValidate(Settings(), parts, new List<Sheet> { full, remnant });
            Assert.Equal(10, r.Layouts[0].Sheet.Id);
        }

        [Fact]
        public void MinWasteWidth_NoTinyStrips()
        {
            var s = Settings(x => { x.MinWasteWidth = 15; x.Stages = 3; });
            var parts = new List<Part> { new Part(1, 1395, 1030, 4), new Part(2, 690, 510, 6), new Part(3, 333, 333, 9) };
            RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 2800, 2070, 10) });
        }

        [Fact]
        public void Deterministic_SameSeedSameResult()
        {
            var parts = new List<Part> { new Part(1, 720, 560, 7), new Part(2, 400, 300, 9), new Part(3, 1200, 200, 4) };
            var sheets = new List<Sheet> { new Sheet(1, 2800, 2070, 10) };
            var s = Settings(x => { x.Parallel = true; x.Iterations = 50; });
            var a = new Optimizer(s).Optimize(parts, sheets);
            var b = new Optimizer(s).Optimize(parts, sheets);
            Assert.Equal(a.Score, b.Score);
            Assert.Equal(a.Layouts.Count, b.Layouts.Count);
        }

        [Fact]
        public void PlacedParts_ReferenceOriginalPartObjects()
        {
            var tag = new object();
            var parts = new List<Part> { new Part(7, 500, 300, 2) { Tag = tag } };
            var r = RunAndValidate(Settings(), parts, new List<Sheet> { new Sheet(1, 2800, 2070, 1) });
            Assert.All(r.Layouts[0].Parts, p => { Assert.Equal(7, p.PartId); Assert.Same(tag, p.Part.Tag); });
        }

        [Fact]
        public void Cuts_HaveContinuousSequence()
        {
            var parts = new List<Part> { new Part(1, 720, 560, 7), new Part(2, 400, 300, 9) };
            var r = RunAndValidate(Settings(), parts, new List<Sheet> { new Sheet(1, 2800, 2070, 10, trim: 10) });
            foreach (var l in r.Layouts)
                for (int i = 0; i < l.Cuts.Count; i++) Assert.Equal(i, l.Cuts[i].Sequence);
        }

        [Theory]
        [InlineData(OptimizationMode.Strips, 2, true, 0)]
        [InlineData(OptimizationMode.Strips, 2, false, 0)]
        [InlineData(OptimizationMode.Strips, 3, true, 0)]
        [InlineData(OptimizationMode.Strips, 4, true, 3000)]
        [InlineData(OptimizationMode.Guillotine, 0, true, 0)]
        [InlineData(OptimizationMode.Guillotine, 0, true, 3000)]
        public void RandomOrders_AreAlwaysValid(OptimizationMode mode, int stages, bool trim, double maxCut)
        {
            for (int seed = 1; seed <= 15; seed++)
            {
                var rnd = new Random(seed);
                var parts = new List<Part>();
                int n = rnd.Next(3, 12);
                for (int i = 0; i < n; i++)
                    parts.Add(new Part(i, rnd.Next(80, 1800), rnd.Next(60, 900), rnd.Next(1, 8), rnd.NextDouble() < 0.7));

                var sheets = new List<Sheet>
                {
                    new Sheet(1, maxCut > 0 ? 4100 : 2800, 2070, 20, trim: 10),
                    new Sheet(2, 1500, 900, 2, priority: -1),
                };
                if (rnd.NextDouble() < 0.5) sheets[0].Defects.Add(new Defect(rnd.Next(100, 2500), rnd.Next(100, 1800), 50, 50));

                var s = Settings(x =>
                {
                    x.Mode = mode; x.Stages = stages; x.AllowTrimCuts = trim; x.MaxCutLength = maxCut;
                    x.Iterations = 8; x.Seed = seed; x.CutSequence = seed % 2 == 0 ? CutSequence.StripByStrip : CutSequence.AllStripsFirst;
                    if (seed % 3 == 0) { x.HeadCutTrim = 6; x.MinRecutTrim = 10; x.MinRemnantArea = 0.5; }   // saw rules
                    if (seed % 5 == 0) x.MinWasteWidth = 15;
                });
                var r = new Optimizer(s).Optimize(parts, sheets);
                var errors = LayoutValidator.Validate(r, parts, s);
                Assert.True(errors.Count == 0, $"Seed {seed}: " + string.Join(Environment.NewLine, errors.Take(10)));
            }
        }

        [Fact]
        public void Utilization_IsReasonable_ForTypicalCabinetOrder()
        {
            // Typical cabinet carcass order
            var parts = new List<Part>
            {
                new Part(1, 720, 560, 8), new Part(2, 764, 560, 4), new Part(3, 560, 468, 6),
                new Part(4, 716, 396, 8), new Part(5, 1200, 560, 2), new Part(6, 597, 300, 6),
                new Part(7, 450, 100, 10),
            };
            var s = Settings(x => { x.Iterations = 60; x.Stages = 3; });
            var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 2800, 2070, 20, trim: 10) });
            Assert.True(r.AllPartsPlaced);
            // part area ~ 9.4 m² -> on 2800x2070 (5.8 m²) 2 sheets are the minimum
            Assert.InRange(r.Layouts.Count, 2, 3);
        }
    
        // Real-world case: 4 strips of 2 parts 900 x 300 each end at the same distance before the end of the sheet.
        // Without consolidation 4 narrow remnants result; with a cross cut behind them one remnant 681.2 x 1250 (up to the raw edges).
        private static List<Part> StripEndParts() => new List<Part> { new Part(1, 900, 300, 8, canRotate: false) };
        private static List<Sheet> StripEndSheet() => new List<Sheet> { new Sheet(1, 2500, 1250, 5, trim: 10) };

        [Theory]
        [InlineData(OptimizationMode.Strips)]
        [InlineData(OptimizationMode.Guillotine)]
        public void StripEnds_AreConsolidated_IntoOneRemnant(OptimizationMode mode)
        {
            var s = Settings(x => { x.Mode = mode; x.KerfWidth = 4.4; x.MinRemnantSize = 300; });
            var r = RunAndValidate(s, StripEndParts(), StripEndSheet());
            Assert.Single(r.Layouts);
            var rem = r.Layouts[0].Offcuts.Where(o => o.IsRemnant).ToList();
            Assert.Single(rem);
            // No trimming at the edges: the remnant extends to the raw edge at top, bottom and right.
            Assert.Equal(681.2, Math.Min(rem[0].Rect.SizeX, rem[0].Rect.SizeY), 1);
            Assert.Equal(1250, Math.Max(rem[0].Rect.SizeX, rem[0].Rect.SizeY), 1);
            Assert.True(r.Layouts[0].Cuts.Count < 16, $"{r.Layouts[0].Cuts.Count} cuts");
        }

        [Fact]
        public void StripEnds_NotConsolidated_WhenSwitchedOff()
        {
            var s = Settings(x => { x.KerfWidth = 4.4; x.MinRemnantSize = 300; x.ConsolidateRemnants = false; x.Iterations = 1; });
            var r = RunAndValidate(s, StripEndParts(), StripEndSheet());
            Assert.DoesNotContain(r.Layouts[0].Cuts, c => c.Type == CutType.HeadCut);
        }

        [Fact]
        public void NoHeadCut_WhenOnlyATrimWouldRemain()
        {
            // Only ~75 mm remain behind the strips: that is a trim cut on the strip, not a head cut.
            var s = Settings(x => { x.KerfWidth = 4.4; x.MinRemnantSize = 300; });
            var r = RunAndValidate(s, new List<Part> { new Part(1, 2400, 300, 4, canRotate: false) }, StripEndSheet());
            Assert.DoesNotContain(r.Layouts[0].Cuts, c => c.Type == CutType.HeadCut);
        }

        [Fact]
        public void FirstCutDirection_Auto_IsValid_InStripMode()
        {
            var parts = new List<Part> { new Part(1, 700, 400, 6), new Part(2, 1500, 350, 3, canRotate: false), new Part(3, 450, 450, 4) };
            var s = Settings(x => { x.FirstCutDirection = FirstCutDirection.Auto; x.Iterations = 20; });
            var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 2800, 2070, 5, trim: 10) });
            Assert.True(r.AllPartsPlaced);
        }

        [Theory]
        [InlineData(CutSequence.AllStripsFirst)]
        [InlineData(CutSequence.StripByStrip)]
        public void Strips_TrimSequence_LikeAtTheSaw(CutSequence seq)
        {
            // Strips run lengthwise (AlongX). Expected: first a lengthwise trim cut, then the strips;
            // cross trimming only per strip (short), never across the whole sheet.
            var parts = new List<Part> { new Part(1, 1200, 500, 3, canRotate: false), new Part(2, 800, 450, 3, canRotate: false) };
            var s = Settings(x => { x.KerfWidth = 4.4; x.CutSequence = seq; x.Iterations = 1; x.ConsolidateRemnants = false; });
            var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 2800, 2070, 5, trim: 10) });
            var cuts = r.Layouts[0].Cuts.OrderBy(c => c.Sequence).ToList();

            Assert.Equal(CutType.Trim, cuts[0].Type);
            Assert.Equal(CutOrientation.AlongX, cuts[0].Orientation);

            var crossTrims = cuts.Where(c => c.Type == CutType.Trim && c.Orientation == CutOrientation.AlongY).ToList();
            Assert.NotEmpty(crossTrims);
            Assert.All(crossTrims, c => Assert.True(c.Length < 1000, $"Cross trim {c} runs across several strips"));

            // The strips end before the top edge: no trimming there; the last strip cut separates the rest.
            Assert.Single(cuts, c => c.Type == CutType.Trim && c.Orientation == CutOrientation.AlongX);

            if (seq == CutSequence.AllStripsFirst)
            {
                int lastStrip = cuts.FindLastIndex(c => c.Type == CutType.Stage && c.Level == 1);
                int firstCross = cuts.FindIndex(c => c.Orientation == CutOrientation.AlongY);
                Assert.True(lastStrip < firstCross, "First all strips, then across");
            }
        }

        [Fact]
        public void HeadCut_SegmentIsTreatedLikeOwnSheet()
        {
            // Case from the screenshot: head cut behind the strips, then trim the long edge, strips,
            // and the end edge only per strip (short cuts), not beforehand across the whole sheet.
            var s = Settings(x => { x.KerfWidth = 4.4; x.MinRemnantSize = 300; });
            var r = RunAndValidate(s, StripEndParts(), StripEndSheet());
            var cuts = r.Layouts[0].Cuts.OrderBy(c => c.Sequence).ToList();

            Assert.Equal(CutType.HeadCut, cuts[0].Type);
            Assert.Equal(CutType.Trim, cuts[1].Type);
            Assert.Equal(CutOrientation.AlongX, cuts[1].Orientation);
            var faceTrims = cuts.Where(c => c.Type == CutType.Trim && c.Orientation == CutOrientation.AlongY).ToList();
            Assert.Equal(4, faceTrims.Count);
            Assert.All(faceTrims, c => Assert.True(c.Length <= 300 + 1e-6, c.ToString()));

            int lastStrip = cuts.FindLastIndex(c => c.Type == CutType.Stage && c.Level == 1);
            Assert.True(lastStrip < cuts.IndexOf(faceTrims[0]), "End edges only after splitting the strips");
        }

        [Fact]
        public void OverlongSheet_FirstCutIsHeadCut_AndCutsFitTheSaw()
        {
            var parts = new List<Part> { new Part(1, 900, 400, 12), new Part(2, 600, 300, 10) };
            var s = Settings(x => { x.KerfWidth = 4.4; x.MaxCutLength = 3100; x.Iterations = 20; });
            var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 5600, 2070, 3, trim: 10) });
            Assert.True(r.AllPartsPlaced);
            foreach (var l in r.Layouts)
                Assert.Equal(CutType.HeadCut, l.Cuts.OrderBy(c => c.Sequence).First().Type);
        }

        [Fact]
        public void SheetSlightlyTooLong_FaceTrimsComeFirst()
        {
            // Raw sheet 3110 > saw 3100, net length 3090 fits: rip cuts would go through the edge trims
            // and be too long -> trim the end edges first.
            var parts = new List<Part> { new Part(1, 1000, 500, 6, canRotate: false) };
            var s = Settings(x => { x.KerfWidth = 4.4; x.MaxCutLength = 3100; x.Iterations = 1; x.ConsolidateRemnants = false; });
            var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 3110, 2070, 2, trim: 10) });
            var first = r.Layouts[0].Cuts.OrderBy(c => c.Sequence).Take(2).ToList();
            Assert.All(first, c => { Assert.Equal(CutType.Trim, c.Type); Assert.Equal(CutOrientation.AlongY, c.Orientation); });
        }

        [Theory]
        [InlineData(2)]
        [InlineData(3)]
        public void StripThickness_FollowsContent(int stages)
        {
            // Real-world case: a strip was 597 mm thick (leading part 597) but contained only 560 mm high parts.
            // Then every part has to be recut. A strip cut must touch the content of the strip.
            var parts = new List<Part>
            {
                new Part(1, 720, 560, 8), new Part(2, 764, 560, 4), new Part(3, 560, 468, 6),
                new Part(4, 716, 396, 8), new Part(5, 1200, 560, 2), new Part(6, 597, 300, 6),
                new Part(7, 450, 100, 10),
            };
            for (int seed = 1; seed <= 10; seed++)
            {
                var s = Settings(x => { x.Stages = stages; x.KerfWidth = 4.4; x.Seed = seed; x.Iterations = 10; });
                var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 2800, 2070, 20, trim: 10) });
                foreach (var l in r.Layouts)
                    foreach (var c in l.Cuts.Where(c => c.Type == CutType.Stage && c.Level == 1))
                    {
                        bool touches = c.Orientation == CutOrientation.AlongX
                            ? l.Parts.Any(p => Math.Abs(p.Rect.Top - c.Kerf.Y) < 0.02 && p.Rect.X < c.Kerf.Right && c.Kerf.X < p.Rect.Right)
                            : l.Parts.Any(p => Math.Abs(p.Rect.Right - c.Kerf.X) < 0.02 && p.Rect.Y < c.Kerf.Top && c.Kerf.Y < p.Rect.Top);
                        Assert.True(touches, $"Seed {seed}, sheet {l.SheetInstance}: strip cut {c} does not touch any part.");
                    }
            }
        }

        [Fact]
        public void EqualParts_LieSideBySide_InAStrip()
        {
            // Real-world case: drawer front, shelf, drawer front again ... in the same strip.
            // Equal parts should lie next to each other (changes nothing about cuts and offcuts).
            var parts = new List<Part>
            {
                new Part(1, 720, 560, 8), new Part(2, 764, 560, 4), new Part(3, 560, 468, 6),
                new Part(4, 716, 396, 8), new Part(5, 1200, 560, 2), new Part(6, 597, 300, 6),
                new Part(7, 450, 100, 10),
            };
            for (int seed = 1; seed <= 10; seed++)
            {
                // default settings of the application (only kerf set), as in the reported case
                var s = new OptimizationSettings { KerfWidth = 4.4, Seed = seed, Iterations = 30, Parallel = false };
                var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 2800, 2070, 20, trim: 10) });
                foreach (var l in r.Layouts)
                    foreach (var strip in l.Parts.GroupBy(p => Math.Round(p.Rect.Y, 2)))   // strips lengthwise: same Y position
                    {
                        var ids = strip.OrderBy(p => p.Rect.X).Select(p => p.PartId).ToList();
                        var seen = new HashSet<int>();
                        for (int i = 0; i < ids.Count; i++)
                            if (i > 0 && ids[i] != ids[i - 1])
                                Assert.True(seen.Add(ids[i - 1]) && !seen.Contains(ids[i]),
                                    $"Seed {seed}, sheet {l.SheetInstance}: parts in strip not grouped: {string.Join(",", ids)}");
                    }
            }
        }

        /// <summary>Short notation of the structure: area = (…), head = H(…), part = P, reusable remnant = R, waste = w.</summary>
        private static string Describe(SheetLayout l, PatternNode n)
        {
            switch (n)
            {
                case PatternArea a: return (a.IsHead ? "H" : "") + "(" + string.Join(",", a.Children.Select(c => Describe(l, c))) + ")";
                case PatternPart _: return "P";
                case PatternOffcut o: return l.Offcuts[o.OffcutIndex].IsRemnant ? "R" : "w";
                default: return "?";
            }
        }

        [Fact]
        public void Pattern_DescribesConsolidatedPlan()
        {
            // Head cut behind the strips: head level with the strip area and the large remnant.
            var s = Settings(x => { x.KerfWidth = 4.4; x.MinRemnantSize = 300; });
            var r = RunAndValidate(s, StripEndParts(), StripEndSheet());
            var l = r.Layouts.Single();
            Assert.Equal("H(((P,P),(P,P),(P,P),(P,P),w),R)", Describe(l, l.Pattern));
        }

        [Fact]
        public void Pattern_RecutPartIsOwnArea()
        {
            // 400 high part in a 500 strip: part + waste as an area of its own.
            var parts = new List<Part> { new Part(1, 1000, 500, 2, canRotate: false), new Part(2, 700, 400, 1, canRotate: false) };
            var s = Settings(x => { x.KerfWidth = 4.8; x.MinRemnantSize = 300; x.ConsolidateRemnants = false; x.Iterations = 1; });
            var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 3620, 1520, 1, trim: 15) });
            var l = r.Layouts.Single();
            Assert.Contains("(P,w)", Describe(l, l.Pattern));
        }

        [Fact]
        public void Guillotine_NoPassThroughStages()
        {
            // Real-world case (free guillotine, 5 stages): a strip was passed on uncut as an area of the next stage;
            // the cuts below it ran parallel to the stage above. The plan counted 5 stages, at the saw there
            // were 3 – the transfer rejected it as too deep. Such pass-through stages are resolved.
            var parts = new List<Part>
            {
                new Part(1, 720, 560, 8), new Part(2, 764, 560, 4), new Part(3, 560, 468, 6),
                new Part(4, 716, 396, 8), new Part(5, 1200, 560, 2), new Part(6, 597, 300, 6),
                new Part(7, 450, 100, 10), new Part(8, 2000, 300, 2, canRotate: false),
            };
            for (int seed = 1; seed <= 10; seed++)
            {
                var s = Settings(x =>
                {
                    x.Mode = OptimizationMode.Guillotine; x.GuillotineMaxStages = 5; x.KerfWidth = 4.4; x.MinRemnantSize = 500;
                    x.HeadCutTrim = 10; x.MinRecutTrim = 3; x.MaxCutLength = 4300; x.Lookahead = 2; x.Seed = seed;                });
                var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 2800, 2070, 50, trim: 15) });
                foreach (var l in r.Layouts)
                    AssertNoPassThrough(l.Pattern, $"Seed {seed}, sheet {l.SheetInstance}: {Describe(l, l.Pattern)}");
            }
        }

        [Fact]
        public void LargeQuantities_EqualPlansAreGroupedAndConsecutive()
        {
            // Large quantities of few parts (100 sides, 100 bottoms): identical layouts arise by themselves and are grouped.
            var parts = new List<Part> { new Part(1, 720, 560, 100), new Part(2, 764, 560, 100) };
            var s = Settings(x => { x.KerfWidth = 4.4; x.MinRemnantSize = 300; });
            var r = RunAndValidate(s, parts, new List<Sheet> { new Sheet(1, 2800, 2070, 100, trim: 10) });

            var groups = r.Layouts.Select(l => l.PlanGroup).ToList();
            Assert.Equal(Enumerable.Range(1, groups.Max()), groups.Distinct());                 // 1, 2, … in order, contiguous per group
            Assert.True(groups.Distinct().Count() < r.Layouts.Count, "no identical layouts detected");
            Assert.Equal(Enumerable.Range(0, r.Layouts.Count), r.Layouts.Select(l => l.SheetInstance));
            foreach (var g in r.Layouts.GroupBy(l => l.PlanGroup))
            {
                var first = g.First();
                foreach (var l in g.Skip(1))
                {
                    Assert.Equal(first.Parts.Select(p => (p.PartId, p.Rotated, p.Rect)), l.Parts.Select(p => (p.PartId, p.Rotated, p.Rect)));
                    Assert.Equal(first.Offcuts.Select(o => (o.IsRemnant, o.Rect)), l.Offcuts.Select(o => (o.IsRemnant, o.Rect)));
                }
            }
            // different groups are really different
            var distinct = r.Layouts.GroupBy(l => l.PlanGroup).Select(g => string.Join(";", g.First().Parts.Select(p => $"{p.PartId}{p.Rect}"))).ToList();
            Assert.Equal(distinct.Count, distinct.Distinct().Count());
        }

        [Fact]
        public void SheetsWithDefects_AreNeverGrouped()
        {
            var parts = new List<Part> { new Part(1, 720, 560, 60) };
            var sheet = new Sheet(1, 2800, 2070, 20, trim: 10);
            sheet.Defects.Add(new Defect(2700, 1900, 20, 20));
            var r = RunAndValidate(Settings(x => x.KerfWidth = 4.4), parts, new List<Sheet> { sheet });
            Assert.True(r.Layouts.Count > 1);
            Assert.Equal(r.Layouts.Count, r.Layouts.Select(l => l.PlanGroup).Distinct().Count());
        }

        /// <summary>
        /// Below the first stage no area has a congruent area as its only child (= stage without a cut).
        /// If the child is smaller, a real cut separates the rest (e.g. a sliver narrower than the saw blade).
        /// </summary>
        private static void AssertNoPassThrough(PatternArea a, string where)
        {
            foreach (var child in a.Children.OfType<PatternArea>())
            {
                if (!a.IsHead && a.Level >= 2 && !child.IsHead)
                    Assert.False(child.Children.Count == 1 && child.Children[0] is PatternArea inner && inner.Rect.Equals(child.Rect),
                        "Pass-through stage – " + where);
                AssertNoPassThrough(child, where);
            }
        }
}
}

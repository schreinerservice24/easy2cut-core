using System.IO;
using System.Linq;
using System.Text;
using easy2cut.Contours;
using easy2cut.Nesting;
using easy2cut.Nesting.Dxf;
using easy2cut.Nesting.Engine;
using Xunit;

namespace easy2cut.Tests
{
    public class NestingTests
    {
        private static BulgeRing Rect(double w, double h, double x = 0, double y = 0) =>
            new BulgeRing(new[] { new BulgeVertex(x, y), new BulgeVertex(x + w, y), new BulgeVertex(x + w, y + h), new BulgeVertex(x, y + h) });

        private static BulgeRing Circle(double cx, double cy, double r) =>
            new BulgeRing(new[] { new BulgeVertex(cx - r, cy, 1), new BulgeVertex(cx + r, cy, 1) });

        private static NestSettings Settings(int evals = 30) => new NestSettings
        {
            SheetLength = 1000,
            SheetWidth = 1000,
            ToolDiameter = 10,
            MinWeb = 2,
            Margin = 10,
            RotationStep = 90,
            TimeLimitSeconds = 0,
            MaxEvaluations = evals,
            Parallelism = 1,
        };

        [Fact]
        public void Circle_is_polygonized_within_chord_error()
        {
            var poly = Geo.Polygonize(Circle(0, 0, 100), 0.25);
            Assert.Equal(0, poly.Count % 12);
            Assert.All(poly, p => Assert.Equal(100, Geo.Hypot(p.X, p.Y), 6));
            Assert.Equal(System.Math.PI * 100 * 100, Geo.RingArea(poly), new RelativeTolerance(0.005));
        }

        private sealed class RelativeTolerance : System.Collections.Generic.IEqualityComparer<double>
        {
            private readonly double _rel;
            public RelativeTolerance(double rel) => _rel = rel;
            public bool Equals(double a, double b) => System.Math.Abs(a - b) <= _rel * System.Math.Abs(a);
            public int GetHashCode(double obj) => 0;
        }

        [Fact]
        public void Decomposition_is_convex_and_preserves_area()
        {
            var outer = Geo.CleanRing(Geo.Polygonize(Rect(400, 300), 0.25));
            var hole = Geo.CleanRing(Geo.Polygonize(Circle(200, 150, 80), 0.25));
            hole.Reverse();
            var pieces = Decomposition.Decompose(outer, new List<List<Pt>> { hole });
            Assert.Equal(Geo.RingArea(outer) + Geo.RingArea(hole), pieces.Sum(p => Geo.RingArea(p)), 3);
            foreach (var p in pieces)
                for (int i = 0; i < p.Count; i++)
                    Assert.True(Geo.Cross(p[i], p[(i + 1) % p.Count], p[(i + 2) % p.Count]) >= -1e-6);
        }

        [Fact]
        public void Gaps_are_kept()
        {
            var part = new NestPart { Name = "Square", Contour = new PartContour { Outer = Rect(200, 200) }, Quantity = 9 };
            var r = new Nester(Settings()).Nest(new[] { part });
            Assert.Single(r.Sheets);
            Assert.Empty(r.Unplaced);
            Assert.Equal(9, r.Sheets[0].Count);
            Assert.True(r.Validation.Ok);
            Assert.True(r.Validation.MinGap >= 12 - 1e-3);
            Assert.True(r.Validation.MinEdge >= 10 - 1e-3);
        }

        [Fact]
        public void Part_in_part_uses_the_cutout()
        {
            var ring = new NestPart { Name = "Ring", Contour = new PartContour { Outer = Circle(450, 450, 450) }, Quantity = 1 };
            ring.Contour.Holes.Add(Circle(450, 450, 300));
            var disc = new NestPart { Name = "Disc", Contour = new PartContour { Outer = Circle(200, 200, 200) }, Quantity = 1 };
            var s = Settings();
            s.SheetLength = 980;
            s.SheetWidth = 980;

            var enabled = new Nester(s).Nest(new[] { ring, disc });
            Assert.Single(enabled.Sheets);
            Assert.True(enabled.Validation.Ok);

            s.PartInPart = false;
            var disabled = new Nester(s).Nest(new[] { ring, disc });
            Assert.Equal(2, disabled.Sheets.Count);
            Assert.True(disabled.Validation.Ok);
        }

        [Fact]
        public void Grain_allows_only_half_turn()
        {
            var part = new NestPart { Name = "Strip", Contour = new PartContour { Outer = Rect(300, 100) }, Quantity = 12, FollowsGrain = true };
            var r = new Nester(Settings()).Nest(new[] { part });
            Assert.All(r.Sheets.SelectMany(s => s), p => Assert.Contains(p.Angle, new[] { 0, 180 }));
            Assert.All(r.Sheets.SelectMany(s => s), p => Assert.True(p.SizeX > p.SizeY));
        }

        [Fact]
        public void Fine_rotation_steps_give_valid_placements()
        {
            var s = Settings(120);
            s.RotationStep = 5;
            var r = new Nester(s).Nest(new[]
            {
                new NestPart { Name = "Strip", Contour = new PartContour { Outer = Rect(420, 90) }, Quantity = 6 },
                new NestPart { Name = "Grain", Contour = new PartContour { Outer = Rect(300, 100) }, Quantity = 3, FollowsGrain = true },
            });
            Assert.Empty(r.Unplaced);
            Assert.True(r.Validation.Ok);
            Assert.All(r.Sheets.SelectMany(p => p), p => Assert.Equal(0, p.Angle % 5));
            Assert.All(r.Sheets.SelectMany(p => p).Where(p => p.PartIndex == 1), p => Assert.Contains(p.Angle, new[] { 0, 180 }));
        }

        [Fact]
        public void Compaction_never_gets_worse_and_stays_valid()
        {
            NestPart[] Parts() => new[]
            {
                new NestPart { Name = "L", Contour = new PartContour { Outer = new BulgeRing(new[] { new BulgeVertex(0, 0), new BulgeVertex(300, 0), new BulgeVertex(300, 80), new BulgeVertex(80, 80), new BulgeVertex(80, 300), new BulgeVertex(0, 300) }) }, Quantity = 5 },
                new NestPart { Name = "Disc", Contour = new PartContour { Outer = Circle(70, 70, 70) }, Quantity = 5 },
            };
            var uncompressed = Settings(40);
            uncompressed.Compress = false;
            var a = new Nester(uncompressed).Nest(Parts());
            var b = new Nester(Settings(40)).Nest(Parts());
            Assert.True(b.Validation.Ok);
            Assert.Empty(b.Unplaced);
            Assert.Equal(10, b.Sheets.Sum(s => s.Count));
            Assert.True(b.Sheets.Count < a.Sheets.Count || (b.Sheets.Count == a.Sheets.Count && b.LastSheetLength <= a.LastSheetLength + 1e-6));
        }

        [Fact]
        public void Oversized_part_is_left_unplaced()
        {
            var part = new NestPart { Name = "Giant", Contour = new PartContour { Outer = Rect(5000, 200) }, Quantity = 2 };
            var small = new NestPart { Name = "Small", Contour = new PartContour { Outer = Rect(100, 100) }, Quantity = 1 };
            var r = new Nester(Settings()).Nest(new[] { part, small });
            Assert.Equal(2, r.Unplaced.Count);
            Assert.Single(r.Sheets);
        }

        [Fact]
        public void Same_settings_give_same_result()
        {
            NestResult Run() => new Nester(Settings(60)).Nest(new[]
            {
                new NestPart { Name = "A", Contour = new PartContour { Outer = Rect(310, 180) }, Quantity = 5 },
                new NestPart { Name = "B", Contour = new PartContour { Outer = Circle(90, 90, 90) }, Quantity = 6 },
            });
            var a = Run();
            var b = Run();
            Assert.Equal(a.Fitness, b.Fitness);
            Assert.Equal(a.Sheets.SelectMany(s => s).Select(p => (p.PartIndex, p.X, p.Y)), b.Sheets.SelectMany(s => s).Select(p => (p.PartIndex, p.X, p.Y)));
        }

        private static byte[] Dxf(params string[] entities)
        {
            var sb = new StringBuilder("0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n");
            foreach (var e in entities)
                sb.Append(e);
            sb.Append("0\nENDSEC\n0\nEOF\n");
            return Encoding.ASCII.GetBytes(sb.ToString());
        }

        private static string Poly(string layer, bool closed, params double[] xy)
        {
            var sb = new StringBuilder($"0\nLWPOLYLINE\n8\n{layer}\n90\n{xy.Length / 2}\n70\n{(closed ? 1 : 0)}\n");
            for (int i = 0; i < xy.Length; i += 2)
                sb.Append(FormattableString.Invariant($"10\n{xy[i]}\n20\n{xy[i + 1]}\n"));
            return sb.ToString();
        }

        private static readonly double[] Square = { 0, 0, 100, 0, 100, 100, 0, 100 };

        private static NestSettings Tight(double l, double b, bool partsInCutouts = true) => new NestSettings
        {
            SheetLength = l, SheetWidth = b, ToolDiameter = 12, MinWeb = 4, Margin = 10, RotationStep = 90, TimeLimitSeconds = 0, MaxEvaluations = 200, Parallelism = 2, PartInPart = partsInCutouts,
        };

        [Fact]
        public void Exactly_fitting_disc_is_placed()
        {
            var r = new Nester(Tight(1000, 420)).Nest(new[] { new NestPart { Name = "R", Contour = new PartContour { Outer = Circle(200, 200, 200) }, Quantity = 1 } });
            Assert.Empty(r.Unplaced);
            Assert.True(r.Validation.Ok);
            Assert.Equal(10, r.Validation.MinEdge, 2);
        }

        [Fact]
        public void Exactly_fitting_rectangle_is_placed()
        {
            var r = new Nester(Tight(520, 320)).Nest(new[] { new NestPart { Name = "Q", Contour = new PartContour { Outer = Rect(500, 300) }, Quantity = 1 } });
            Assert.Empty(r.Unplaced);
            Assert.True(r.Validation.Ok);
        }

        [Fact]
        public void Arc_not_reaching_its_extent_keeps_allowance_to_edge()
        {
            // 100 mm chord with a small bulge: the polygon does not necessarily reach the apex, the true contour stays within the margin
            var shape = new BulgeRing(new[] { new BulgeVertex(0, 10, 0.17), new BulgeVertex(100, 10), new BulgeVertex(100, 200), new BulgeVertex(0, 200) });
            var r = new Nester(Tight(1000, 1000)).Nest(new[] { new NestPart { Name = "B", Contour = new PartContour { Outer = shape }, Quantity = 4 } });
            Assert.True(r.Validation.Ok);
            Assert.Empty(r.Unplaced);
        }

        private static NestPart DiscWithHole(int n)
        {
            var p = new NestPart { Name = "G", Contour = new PartContour { Outer = Circle(200, 200, 200) }, Quantity = n };
            p.Contour.Holes.Add(Circle(200, 200, 90));
            return p;
        }

        [Fact]
        public void Parts_in_cutouts_can_be_switched_off()
        {
            var parts = new[] { DiscWithHole(4), new NestPart { Name = "K", Contour = new PartContour { Outer = Circle(60, 60, 60) }, Quantity = 4 } };
            var enabled = new Nester(Tight(1680, 430)).Nest(parts);
            Assert.Empty(enabled.Unplaced);
            Assert.Single(enabled.Sheets);
            var disabled = new Nester(Tight(1680, 430, false)).Nest(parts);
            Assert.True(disabled.Validation.Ok);
            Assert.True(disabled.Sheets.Count > 1);
        }

        [Fact]
        public void Dxf_reads_contours_and_machining()
        {
            var r = new ContourDxfReader().Read(Dxf(
                Poly("AUSSEN", true, Square),
                Poly("AUSSCHNITT", true, 40, 40, 40, 60, 60, 60, 60, 40),
                "0\nCIRCLE\n8\nBOHRUNG_T8.5\n10\n20\n20\n30\n40\n2.5\n",
                Poly("RS_TASCHE_T8", true, 10, 10, 30, 10, 30, 30, 10, 30),
                "0\nLINE\n8\nNUT_T8_B4\n10\n5\n20\n5\n11\n5\n21\n95\n",
                Poly("BEMASSUNG", false, 0, 0, 1, 1)));
            Assert.Empty(r.Errors);
            Assert.Single(r.Contour.Holes);
            var d = Assert.Single(r.Contour.Drillings);
            Assert.Equal(5, d.Diameter, 6);
            Assert.Equal(8.5, d.Depth, 6);
            Assert.True(Assert.Single(r.Contour.Pockets).FromBack);
            var g = Assert.Single(r.Contour.Grooves);
            Assert.Equal(4, g.Width, 6);
            Assert.Equal(95, g.Y2, 6);
        }

        [Theory]
        [InlineData("open")]
        [InlineData("missing")]
        [InlineData("duplicate")]
        [InlineData("groove_polyline")]
        [InlineData("cutout_outside")]
        [InlineData("inches")]
        public void Dxf_reports_violations(string scenario)
        {
            byte[] data = scenario switch
            {
                "open" => Dxf(Poly("AUSSEN", false, Square)),
                "missing" => Dxf(Poly("AUSSCHNITT", true, 1, 1, 2, 1, 2, 2)),
                "duplicate" => Dxf(Poly("AUSSEN", true, Square), Poly("AUSSEN", true, Square)),
                "groove_polyline" => Dxf(Poly("AUSSEN", true, Square), Poly("NUT_T8_B4", false, 5, 5, 5, 95)),
                "cutout_outside" => Dxf(Poly("AUSSEN", true, Square), Poly("AUSSCHNITT", true, 90, 90, 90, 150, 150, 150, 150, 90)),
                _ => Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(Dxf(Poly("AUSSEN", true, Square))).Replace("$INSUNITS\n70\n4", "$INSUNITS\n70\n1")),
            };
            var r = new ContourDxfReader().Read(data);
            Assert.NotEmpty(r.Errors);
            Assert.Null(r.Contour);
        }

        [Fact]
        public void Sample_files_are_valid()
        {
            var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Samples", "Dxf"), "*.dxf");
            Assert.Equal(4, files.Length);
            foreach (var f in files)
            {
                var r = new ContourDxfReader().Read(File.ReadAllBytes(f));
                Assert.True(r.Errors.Count == 0, f + ": " + string.Join("; ", r.Errors));
            }
        }
    }
}

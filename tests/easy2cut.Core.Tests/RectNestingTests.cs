using System.Linq;
using easy2cut.Nesting;
using Xunit;

namespace easy2cut.Tests
{
    public class RectNestingTests
    {
        private static NestSettings Settings(double l = 1000, double b = 1000) => new NestSettings
        {
            SheetLength = l, SheetWidth = b, ToolDiameter = 12, MinWeb = 8, Margin = 5, RotationStep = 90,
            TimeLimitSeconds = 0, MaxEvaluations = 2000, Parallelism = 2,
        };

        [Fact]
        public void Grid_fits_the_sheet_exactly()
        {
            // 3 × 310 + 2 × 20 = 970 ≤ 990: nine parts on one sheet
            var r = new RectNester(Settings()).Nest(new[] { new RectPart { Name = "A", Length = 310, Width = 310, Quantity = 9 } });
            Assert.Single(r.Sheets);
            Assert.Equal(9, r.Sheets[0].Count);
            Assert.True(r.Validation.Ok);
            Assert.Equal(20, r.Validation.MinGap, 6);
            Assert.Equal(5, r.Validation.MinEdge, 6);
        }

        [Fact]
        public void Grain_prevents_rotation()
        {
            var r = new RectNester(Settings(2000, 500)).Nest(new[] { new RectPart { Name = "L", Length = 400, Width = 100, Quantity = 10, FollowsGrain = true } });
            Assert.All(r.Sheets.SelectMany(s => s), p => Assert.Equal(0, p.Angle));
            Assert.True(r.Validation.Ok);
        }

        [Fact]
        public void Rotation_is_used_when_needed()
        {
            var r = new RectNester(Settings(300, 900)).Nest(new[] { new RectPart { Name = "Q", Length = 800, Width = 200, Quantity = 1 } });
            var p = Assert.Single(Assert.Single(r.Sheets));
            Assert.Equal(90, p.Angle);
            Assert.Equal(200, p.SizeX, 6);
            Assert.Equal(800, p.SizeY, 6);
        }

        [Fact]
        public void Oversized_parts_are_left_unplaced()
        {
            var r = new RectNester(Settings()).Nest(new[]
            {
                new RectPart { Name = "Giant", Length = 3000, Width = 100, Quantity = 2 },
                new RectPart { Name = "Small", Length = 100, Width = 100, Quantity = 1 },
            });
            Assert.Equal(2, r.Unplaced.Count);
            Assert.Single(Assert.Single(r.Sheets));
        }

        [Fact]
        public void Mixed_parts_are_valid_and_complete()
        {
            var parts = new[]
            {
                new RectPart { Name = "A", Length = 720, Width = 560, Quantity = 8 },
                new RectPart { Name = "B", Length = 596, Width = 300, Quantity = 12, FollowsGrain = true },
                new RectPart { Name = "C", Length = 480, Width = 90, Quantity = 20 },
            };
            var r = new RectNester(Settings(2800, 2070)).Nest(parts);
            Assert.True(r.Validation.Ok);
            Assert.Empty(r.Unplaced);
            Assert.Equal(40, r.Sheets.Sum(s => s.Count));
        }

        [Fact]
        public void Same_seed_gives_same_result()
        {
            var parts = new[] { new RectPart { Name = "A", Length = 300, Width = 170, Quantity = 15 }, new RectPart { Name = "B", Length = 410, Width = 95, Quantity = 11 } };
            var a = new RectNester(Settings()).Nest(parts);
            var b = new RectNester(Settings()).Nest(parts);
            Assert.Equal(a.Fitness, b.Fitness, 12);
        }
    }
}

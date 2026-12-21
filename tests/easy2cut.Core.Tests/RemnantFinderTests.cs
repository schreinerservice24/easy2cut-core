using System.Linq;
using easy2cut.Nesting;
using Xunit;

namespace easy2cut.Tests
{
    public class RemnantFinderTests
    {
        private static readonly NestRect Net = new NestRect(10, 10, 2780, 2050);

        [Fact]
        public void Largest_remnant_lies_behind_the_parts_with_gap()
        {
            var parts = new[] { new NestRect(10, 10, 1000, 2050) };
            var r = Assert.Single(RemnantFinder.Find(Net, parts, 16, 300, 0, 1));
            Assert.Equal(1026, r.X, 6);
            Assert.Equal(1764, r.SizeX, 6);
            Assert.Equal(2050, r.SizeY, 6);
        }

        [Fact]
        public void Two_remnants_keep_gap_to_each_other()
        {
            var parts = new[] { new NestRect(10, 10, 1000, 1000) };
            var r = RemnantFinder.Find(Net, parts, 16, 300, 0, 2);
            Assert.Equal(2, r.Count);
            var a = r[0];
            var b = r[1];
            Assert.True(a.Area >= b.Area);
            Assert.True(a.X - b.Right >= 16 - 1e-6 || b.X - a.Right >= 16 - 1e-6 || a.Y - b.Top >= 16 - 1e-6 || b.Y - a.Top >= 16 - 1e-6);
        }

        [Fact]
        public void Too_small_remnants_are_dropped()
        {
            var parts = new[] { new NestRect(10, 10, 2600, 2050) };
            Assert.Empty(RemnantFinder.Find(Net, parts, 16, 300, 0, 2));
            Assert.Empty(RemnantFinder.Find(Net, new[] { new NestRect(10, 10, 1000, 2050) }, 16, 300, 100_000_000, 2));
        }

        [Fact]
        public void Zero_minimum_side_means_no_remnants() => Assert.Empty(RemnantFinder.Find(Net, new NestRect[0], 16, 0, 0, 2));
    }
}

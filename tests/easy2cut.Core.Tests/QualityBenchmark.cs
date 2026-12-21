using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using easy2cut;
using Xunit;

namespace easy2cut.Tests
{
    /// <summary>
    /// Comparative measurement for changes to the scoring: calculates many random orders and writes metrics as CSV.
    /// Only runs if the environment variable EASY2CUT_BENCH points to an output file (otherwise finishes immediately).
    /// Example:  set EASY2CUT_BENCH=C:\temp\before.csv  &amp;  dotnet test --filter QualityBenchmark
    /// </summary>
    public class QualityBenchmark
    {
        [Fact]
        public void Write_metrics()
        {
            var path = Environment.GetEnvironmentVariable("EASY2CUT_BENCH");
            if (string.IsNullOrEmpty(path)) return;

            var ci = CultureInfo.InvariantCulture;
            int iterations = int.TryParse(Environment.GetEnvironmentVariable("EASY2CUT_BENCH_ITER"), out int it) ? it : 30;
            var lines = new List<string> { "case;mode;sheets;partarea;remnantquality;remnants;cuts;cutlength" };
            var modes = new (string Name, OptimizationMode Mode, int Stages)[]
            {
                ("strips2", OptimizationMode.Strips, 2), ("strips3", OptimizationMode.Strips, 3), ("guillotine", OptimizationMode.Guillotine, 0),
            };
            foreach (var m in modes)
                for (int seed = 1; seed <= 40; seed++)
                {
                    var rnd = new Random(seed * 31);
                    var parts = new List<Part>();
                    int n = rnd.Next(3, 14);
                    for (int i = 0; i < n; i++)
                        parts.Add(new Part(i, rnd.Next(150, 1900), rnd.Next(80, 900), rnd.Next(1, 9), rnd.NextDouble() < 0.6));
                    var sheets = new List<Sheet> { new Sheet(1, 2800, 2070, 40, trim: 10), new Sheet(2, 2500, 1250, 40, trim: 10, priority: 1) };
                    var s = new OptimizationSettings { Mode = m.Mode, Stages = m.Stages, KerfWidth = 4.4, MinRemnantSize = 300, Iterations = iterations, Seed = seed, Parallel = false };
                    var r = new Optimizer(s).Optimize(parts, sheets);
                    var rem = r.Layouts.SelectMany(l => l.Offcuts).Where(o => o.IsRemnant).ToList();
                    double quality = rem.Sum(o => o.Rect.Area * Math.Min(1.0, Math.Min(o.Rect.SizeX, o.Rect.SizeY) / 600.0));
                    var cuts = r.Layouts.SelectMany(l => l.Cuts).ToList();
                    lines.Add(string.Join(";", seed.ToString(ci), m.Name, r.Layouts.Count.ToString(ci), r.TotalPartArea.ToString("0", ci),
                        quality.ToString("0", ci), rem.Count.ToString(ci), cuts.Count.ToString(ci), cuts.Sum(c => c.Length).ToString("0", ci)));
                    Assert.True(LayoutValidator.Validate(r, parts, s).Count == 0);
                }
            File.WriteAllLines(path, lines);
        }
    }
}

# easy2cut.Core and easy2cut.Nesting

Cutting optimization and nesting for panel materials (particle board, MDF, plywood, solid wood panels), written in C# for .NET.
These two libraries are the calculation engine of **easy2cut**, a cutting optimization application for cabinet makers by
[schreinerservice24](https://www.schreinerservice24.de). The application itself is not part of this repository.

| Package | What it does |
|---|---|
| `easy2cut.Core` | Rectangular parts on sheets with **guillotine cuts** (panel saw): strip cutting with a fixed number of stages or free guillotine layouts, kerf, trim, grain direction, defects, remnants, cut sequence, fixed sub-layouts (blocks), layout validation. |
| `easy2cut.Nesting` | **Nesting for CNC routing**: rectangles without through cuts and true-shape nesting of free contours (arcs, cutouts, small parts inside cutouts), tool gap, edge margin, rotation steps, grain direction, rectangular remnants, DXF contour reader. |

* Target framework `netstandard2.0`: usable from .NET Framework 4.6.1+ and any current .NET, from C# and VB.NET.
* No third-party dependencies (`easy2cut.Nesting` depends on `easy2cut.Core` only).
* Messages for users (validation errors, DXF errors) in English and German, chosen by `CultureInfo.CurrentUICulture`.

```
dotnet add package easy2cut.Core
dotnet add package easy2cut.Nesting
```

## Panel saw optimization (`easy2cut.Core`)

```csharp
using easy2cut;

var parts = new List<Part>
{
    new Part(1, 720, 560, 8),                    // id, length, width, quantity
    new Part(2, 764, 560, 4),
    new Part(3, 2000, 300, 2, canRotate: false), // follows the grain: must not be rotated
};
var sheets = new List<Sheet>
{
    new Sheet(1, 2800, 2070, 50, trim: 10),      // id, length, width, available quantity, trim on all sides
};
var settings = new OptimizationSettings { KerfWidth = 4.4 };

OptimizationResult result = new Optimizer(settings).Optimize(parts, sheets);

Console.WriteLine($"{result.Layouts.Count} sheets, utilization {result.Utilization:P1}");
foreach (var layout in result.Layouts)
    foreach (var p in layout.Parts)
        Console.WriteLine($"part {p.Part.Id}: X={p.Rect.X} Y={p.Rect.Y} {p.Rect.SizeX} x {p.Rect.SizeY} rotated={p.Rotated}");
```

**Coordinates and units**

* All dimensions in millimetres; internally rounded to 1/100 mm.
* X is the sheet length and the **grain direction**, Y the sheet width. `Part.Length` runs along X when the part is not rotated.
* The origin is a corner of the **raw sheet** (not of the trimmed area); all result coordinates refer to it.
* Only guillotine cuts are produced: every cut runs from edge to edge of the rectangle it divides.

**What the result contains:** per sheet (`SheetLayout`) the placed parts, the cuts in saw order (`Cut` with stage, type and
kerf rectangle) and the offcuts, marked as remnant (`IsRemnant`) or waste. Parts that do not fit are listed in `Unplaced`.
`LayoutValidator.Validate(result, parts, settings)` checks a result independently (overlaps, kerf, guillotine structure, quantities).

**The search** is a randomized multi-start method (`Iterations`, in parallel by default). With the same `Seed` and the same input
the result is reproducible, unless `TimeLimit` is set. `OptimizeAsync` reports progress and supports cancellation.

Important settings (`OptimizationSettings`, all with defaults):

| Setting | Meaning |
|---|---|
| `Mode`, `Stages`, `GuillotineMaxStages` | Strip cutting with a fixed number of stages, or free guillotine layouts. |
| `FirstCutDirection` | First stage along the length (strips follow the grain), across, or both tried. |
| `KerfWidth` | Saw blade thickness. |
| `AllowTrimCuts`, `MaxTrimWaste` | Recuts in the last stage to cut waste off a part. |
| `MinRemnantSize`, `MinRemnantArea`, `RemnantValue`, `ConsolidateRemnants` | When an offcut counts as a reusable remnant and how much remnants are worth. |
| `MinWasteWidth`, `HeadCutTrim`, `MinRecutTrim`, `MaxCutLength` | Machine limits of the saw. |
| `CutSequence` | Order of the cuts on the saw. |

Sheets have a `Priority` (lower numbers are used first, e.g. remnants before new sheets) and may contain `Defects`, which parts
never cover. Use `Tag` on parts and sheets to carry your own objects through to the result.

**Blocks** (`PartBlock`, `BlockPlanner`): several parts that have to stay together in a fixed arrangement (e.g. drawer fronts cut
from one panel so that the grain continues). The planner returns the size of the master panel and its fixed recut plan; the master
is optimized like any other part.

## Nesting (`easy2cut.Nesting`)

```csharp
using easy2cut.Nesting;
using easy2cut.Nesting.Dxf;

var settings = new NestSettings
{
    SheetLength = 2800, SheetWidth = 2070,
    ToolDiameter = 12, MinWeb = 4, Margin = 15,  // gap between parts = tool diameter + minimum web
    RotationStep = 90, TimeLimitSeconds = 30,
};

// Rectangles routed on a CNC (no through cuts)
NestResult rects = new RectNester(settings).Nest(new[]
{
    new RectPart { Name = "Side", Length = 720, Width = 560, Quantity = 4, FollowsGrain = true },
});

// Free contours, e.g. read from DXF
var read = new ContourDxfReader().Read(File.ReadAllBytes("arc-shelf-side.dxf"));
if (read.Errors.Count > 0) throw new InvalidDataException(string.Join(" ", read.Errors));
NestResult shapes = new Nester(settings).Nest(new[]
{
    new NestPart { Name = "Arc shelf side", Contour = read.Contour, Quantity = 2 },
});

foreach (var sheet in shapes.Sheets)
    foreach (var p in sheet)
        Console.WriteLine($"part {p.PartIndex}: angle {p.Angle}°, at {p.X:0.#}/{p.Y:0.#}");
```

The result lists the placements per sheet, the parts that did not fit, the used length of the last sheet and an independent
check of gaps and edge distances (`Validation`). `RemnantFinder` finds rectangular remnants on the nested sheets.

**Contours** (`PartContour` in `easy2cut.Core`) consist of an outer ring and cutouts made of lines and arcs (bulge vertices, as in
DXF polylines), plus drillings, pockets and grooves for display. Readers implement `IContourReader`.

**DXF convention** of `ContourDxfReader` (units mm: `$INSUNITS` = 4, 0 or missing):

| Layer | Entity | Meaning |
|---|---|---|
| `AUSSEN` | closed `LWPOLYLINE` | outer contour, exactly one |
| `AUSSCHNITT` | closed `LWPOLYLINE` | cutout (through hole) |
| `BOHRUNG_T<depth>` | `CIRCLE` | drilling |
| `TASCHE_T<depth>` | closed `LWPOLYLINE` | pocket |
| `NUT_T<depth>_B<width>` | `LINE` | groove |

Prefix `RS_` marks machining from the back. The layer names are German because the convention comes from the easy2cut application.

## Building and testing

```
dotnet build -c Release
dotnet test -c Release
```

## License

Copyright © schreinerservice24.

Licensed under the **GNU Affero General Public License v3.0 only** (`AGPL-3.0-only`), see [LICENSE.txt](LICENSE.txt). In short: you may
use, change and distribute the code, but software that contains it – including software offered over a network – must be published
under the same license, with its complete source code.

If you want to use the libraries in closed-source software, a commercial license is available on request from [schreinerservice24](https://www.schreinerservice24.de).

## Contributing

Bug reports and suggestions are welcome as issues. Pull requests are not accepted: the code is also offered under a commercial
license, so all changes are made by schreinerservice24.

# ScadaGraphics.Studio

[![Build & Test](https://github.com/ihsanyamak/ScadaGraphics.Studio/actions/workflows/ci.yml/badge.svg)](https://github.com/ihsanyamak/ScadaGraphics.Studio/actions/workflows/ci.yml)
[![Avalonia 12](https://img.shields.io/badge/Avalonia%20UI-12.1-8B44AC)](https://avaloniaui.net/)
[![.NET 8 / 10](https://img.shields.io/badge/.NET-8.0%20%7C%2010.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

Offline, cross-platform **SCADA Vector Symbol Generator, AutoCAD `.DWG`/`.DXF` SCADA Optimizer, 1-Click Dynamic Color/State Binder, Siemens WinCC `.svghmi` Simulator/Linter, and Git-Friendly Symbol Library Vault** built for automation engineers working with **Siemens WinCC Unified (V16–V20+)**, **WinCC RT Professional (V15–V20)**, **WinCC Classic (V7.5 SP2 / V8.0)**, **SIMATIC WinCC OA (Native XML Panels)**, **Classic Citect SCADA (7.10 / 7.50 / 2016)**, and **Ignition Perspective / Web SCADA**.

![ScadaGraphics.Studio Parametric Symbol Catalog Preview](docs/catalog-preview.png)

## Why This Tool Exists

Industrial HMI projects repeatedly hit two bottlenecks:
1. **Graphics production & `.svghmi` compliance:** Built-in legacy SCADA symbol archives mix decades-old `.wmf`/`.bmp` styles; hand-authoring dynamic Siemens `.svghmi` XML or cleaning Inkscape/Illustrator exports to pass TIA Portal `svghmi.xsd` validation (`<style>`, `class`, `<script>`, `<foreignObject>`, SMIL, forbidden `<fe*>` filters, `tspan/@dx`) wastes engineering hours.
2. **Oversized AutoCAD `.DWG`/`.DXF` drawings & non-recolorable static images:** Raw CAD drawings carry dimensions, title blocks, borders, grids, and tens of thousands of polyline vertices that bloat HMI screens — and exporting them as flat images prevents dynamic runtime recoloring. **ScadaGraphics.Studio** strips noisy CAD layers, simplifies curves with Ramer-Douglas-Peucker, merges paths, and binds any layer, group, or color in 1 click to dynamic WinCC `BodyColor` / `StrokeColor` / `State (0..5)` / `FillLevel` parameters or native editable **WinCC OA XML panel shapes** (`backCol`/`foreCol`).
3. **Multi-SCADA state matrices & Citect transparency halos:** WinCC RT Professional V20 supports dynamic `.svghmi` widgets on screens (*Tools → Dynamic widgets*), yet maps `Enum` parameters to plain strings and cannot expose dynamic SVG properties directly on Faceplate interfaces. Meanwhile, Classic Citect Graphics Builder (7.10–2016) lacks PNG alpha-channel compositing, so anti-aliased transparent PNGs leave visible fringe halos after *Swap Colors → Transparent*.

**ScadaGraphics.Studio** maintains one clean parametric Vector IR + Git-friendly JSON vault and compiles directly to every required SCADA format from a single source.

## Supported SCADA Targets

| SCADA Target | Emitted Artifacts | Dynamic / Multi-State Mechanism | Deployment Layout |
| :--- | :--- | :--- | :--- |
| **WinCC Unified (TIA V16–V20+)** | `.svghmi`, `.svg`, `.png` | Native `.svghmi` (`hmi-bind:*`, `<hmi:paramDef>`, HSV converters) | `UserFiles/SvgControls/<Category>/*.svghmi` |
| **WinCC RT Professional V20** | `.svghmi` + **native WinCC vector Openness Screen XML** (`Hmi.Screen.Polygon`/`Rectangle`/`Circle`/`Ellipse`/`Polyline` + pre-wired `Hmi.Dynamic.RangeAppearanceAnimation` & `FlashingType`) + deduplicated static `.svg`/`.emf`/`.png` + Graphic Lists + `state-map.json` + installer `.cmd` | Dynamic `.svghmi` widgets (`Send to TIA Portal` -> `RTProfSvgHmiControls\IndustryGraphicLibrary\Custom\`), **native editable WinCC vector shapes** (`Vectors to TIA` via TIA Openness for `Animations -> Display -> Appearance` + native `Flashing: Medium` in Faceplates), or Graphic Lists | `DynamicWidgets/` + `OpennessVectors/` + `install-to-tia-v20-rtprof.cmd` + `FaceplateGraphics/` + `graphic-lists.{csv,json,md}` |
| **WinCC RT Prof (V15.1–V18) & Comfort** | `.svg`, `.emf`, `.png` + Graphic List tables | Multi-state Graphic Lists (`0=Stopped` … `5=Bypass` × `0°/90°/180°/270°`) | `MyGraphics/<Category>/<Symbol>/` (*My graphics folder → Link*) |
| **WinCC Classic (V7.5 SP2 / V8.0)** | `.svghmi`, `.svg`, `.emf`, `.png` | `GraCS\SVGLibrary\` dynamic SVG or Status Display | `GraCS/SVGLibrary/` + `GraCS/Symbols/` |
| **SIMATIC WinCC OA (Open Architecture)** | Native XML panels (`.xml`) + CTRL `dpConnect` (`.ctl`) + companion V4 `.dpl` + `.svg` | Editable native GEDI shapes (`RECTANGLE`, `ELLIPSE`, `POLYGON`, `LINE`, `PRIMITIVE_TEXT`) with `backCol` / `foreCol`, `$dpState`/`$backCol` init, interactive `Clicked` (`dpSet` / `ChildPanelOnCentral`), and V4 DPT `.dpl` | `panels/objects/<Category>/*.xml` + `scripts/libs/` + `dplist/` + `pictures/svg/` |
| **Classic Citect SCADA (7.10 / 7.50 / 2016)** | **Native editable Citect vector script** (`IGraphicsBuilder2` `DrawRectangle`/`DrawEllipse`/`DrawPolygon*`/`DrawLine`/`PageGroupSelectedObjects` `.vbs` + 32-bit launcher `.cmd`) + non-AA chroma-key/matte `.bmp` + `.emf` | Native `Fill -> Color` (`On/off`, `Multi-state`, `Array`, `Threshold`, `Gradient`) enabled on filled vector polygons/groups + legacy Symbol Sets | `CitectNativeVectors/<Category>/*_draw_citect.{vbs,cmd}` + `CitectSymbols/` |
| **Ignition Perspective / Web SCADA** | Clean semantic-`id` `.svg` | Standard SVG element `id` bindings | `svg/<Category>/<Symbol>.svg` |

## Architecture & Projects

| Project | Target | Dependencies | Responsibility |
| :--- | :--- | :--- | :--- |
| `src/ScadaGraphics.Core` | `net8.0;net10.0` | **Zero NuGet dependencies** | Vector IR, 46 parametric industrial generators, Theme engine (`ISA-101`, `Classic WinCC`, `Dark Control Room`, custom `theme.json`), customizable **State-Color Maps** (`Standard Sequential 0..5`, `PLC Bitmask Status 0/1/4/5/16/17/20/21`, custom `state-map.json` with WinCC `COLORREF` BGR & flash rules), `.svghmi` compiler (`svg14`/`svg18`/`svg19`), Portal V20 `svghmi.xsd`-grounded linter & CSS-inlining auto-sanitizer, 1-Click Dynamic Color/State/FillLevel Binder (`SvgDynamicBinder`), **TIA Portal V20 Openness Native Vector Screen exporter** (`TiaOpennessScreenExporter`: `Polygon`/`Rectangle`/`Circle`/`Ellipse`/`Polyline` + `RangeAppearanceAnimation` + `FlashingType`), RTPU expression evaluator (including HSV `Darker`/`Lighter`/`Illuminate`), pure-C# MS-EMF binary writer, native **WinCC OA XML Panel + CTRL exporter**, native **Classic Citect `IGraphicsBuilder2` vector exporter** (`Fill -> Color` enabled), Git-friendly symbol vault, and multi-SCADA packager. |
| `src/ScadaGraphics.Cad` | `net8.0;net10.0` | `ACadSharp 3.8.67` (MIT) | AutoCAD `.DWG` (R13–2018+) & `.DXF` (ASCII/Binary) reader without AutoCAD installed; extracts `Line`, `LwPolyline` (with bulge arcs), `Polyline2D`/`3D`, `Circle`, `Arc`, `Ellipse`, `Spline`, `Solid`/`Face3D`, `Hatch` (including direct Cox-de Boor spline boundary evaluation), `Text`/`MText`, and recursive `Insert` blocks (with cycle guard) grouped by CAD layer; includes world-space `WindowInside` / `Crossing` box cropping, block instance hit-testing, and SCADA Size Optimizer (noisy-layer filter, Y-axis normalization, iterative Ramer-Douglas-Peucker simplification, tiny-feature culling, precision rounding, and layer path merging with live KB/vertex telemetry). |
| `src/ScadaGraphics.Rendering.Skia` | `net8.0;net10.0` | `Svg.Skia 5.1.1`, `SkiaSharp 3.119.4` (+ Linux `NoDependencies`) | 1x/2x/4x HiDPI `.png` renderer, Avalonia preview bitmaps, and pure-C# 24-bit Windows DIB `.bmp` encoder with binary alpha-threshold unpremultiplied non-AA chroma-keying (zero fringe/halo) and matte compositing. |
| `src/ScadaGraphics.Cli` | `net10.0` | Core + Cad + Rendering.Skia | Headless CLI (`list`, `generate`, `lint --fix`, `cad-import`, `bind`, `vault init|list|import`, `build --pack`) for batch generation, CAD optimization, dynamic binding, and CI validation. |
| `src/ScadaGraphics.Studio` | `net10.0` | `Avalonia 12.1.4`, `CommunityToolkit.Mvvm` | 3-pane desktop workbench: Vault Explorer & `.svg`/`.svghmi`/`.dxf`/`.dwg` drag-and-drop or CLI-arg open, interactive HiDPI Skia vector CAD viewport (mouse-wheel zoom to cursor, pan, AutoCAD Left→Right Window / Right→Left Crossing box crop, click-to-pick `Insert` block isolation, empty-layer hiding, custom symbol naming, isolated final SVG preview, live RDP slider + KB/vertex readout), 1-Click Dynamic Color/State Binder (`BodyColor`, `StrokeColor`, `State 0..5` or custom `StateColorMap`, `FillLevel`), customizable State-Color Map selector (`Load/Save state-map.json`) with live color-swatch status chips & adaptive State×Rotation Matrix, Live `.svghmi` RTPU Simulator with `BodyColor` test swatches, Citect non-AA BMP preview toggle, Parameter/XML editor, Siemens XSD linter with 1-click Auto-Fix, **`Send to TIA Portal`** direct deployment (`.svghmi` to RT Prof V20 `IndustryGraphicLibrary\Custom\` or Unified `UserFiles\SvgControls\`), **`Vectors to TIA` (Openness)** native vector screen import (editable WinCC `Polygon`/`Polyline`/`Circle`/`Rectangle` with pre-configured `Animations -> Display -> Appearance` + `Flashing`), and `Draw in Citect` native vector launcher. |
| `tests/ScadaGraphics.Tests` | `net10.0` | `xUnit 2.9.3` | 84 automated tests across all 46 generators, programmatic `.dxf`/`.dwg` CAD import, `WindowInside`/`Crossing` box cropping, block hit-testing, hatch spline extraction & RDP size optimization, 1-click dynamic binding -> Portal V20 XSD 0-error + RTPU evaluation, custom & bitmask `StateColorMap` JSON/binder/deduplicated Faceplate Graphic List exports, TIA Portal V20 Openness native vector screen + `RangeAppearanceAnimation` XML generation, TIA Portal deploy planner & RT Prof V20 installer scripts, native WinCC OA XML panel shapes + CTRL scripts, native Classic Citect `IGraphicsBuilder2` vector scripts, Portal V20 HSV & RTPU semantics, XSD linter/sanitizer rules, binary MS-EMF records, pixel-level Citect chroma-key zero-halo tests, vault round-trip, all 7 SCADA export targets, and CLI flows. |

## Built-In Parametric Equipment Catalog (46 Original Symbols)

- **Bulk Material & Process (12):** `silo-conical`, `silo-flat`, `bunker-hopper`, `weigh-hopper`, `bucket-elevator`, `screw-conveyor`, `belt-conveyor`, `chain-conveyor`, `industrial-mixer`, `cyclone-separator`, `jet-pulse-filter`, `vibrating-screen`.
- **Fluids, Rotating & Mechanical (14):** `centrifugal-pump`, `positive-displacement-pump`, `centrifugal-fan`, `axial-fan`, `electric-motor`, `geared-motor`, `motorized-slide-gate`, `butterfly-damper`, `diverter-2way`, `diverter-3way`, `control-valve-pneumatic`, `control-valve-motorized`, `check-valve`, `storage-tank`.
- **Thermal & Process Vessels (4):** `heat-exchanger-shell`, `heat-exchanger-plate`, `rotary-airlock`, `compressor-screw`.
- **Electrical, ISA-5.1 Instrumentation, ET 200SP I/O & Piping (16):** `isa-instrument-pressure` (`PT`), `isa-instrument-temperature` (`TT`), `isa-instrument-flow` (`FT`), `isa-instrument-level` (`LT`), `isa-instrument-weight` (`WT`), `circuit-breaker`, `contactor-relay`, `vfd-drive`, `et200sp-di-indicator`, `et200sp-dq-command`, `et200sp-ai-trend-box`, `et200sp-rio-module`, `pipe-straight`, `pipe-elbow-90`, `pipe-tee`, `flow-arrow-badge`.

Every parametric symbol implements standard `State` (`0..5`), `Rotation` (`0/90/180/270`), `Label`, and equipment-specific bindings (`FillLevel`, `Position`, `ActivePath`, `ProcessValue`), upright ISA-101 redundant shape badges (Fault diamond, Warning triangle, Manual `M` square, Bypass `B` hexagon), and HSV `Converter.Lighter` / `Converter.Darker` shading.

## Quick Start

### Launch Desktop Studio
```bash
git clone https://github.com/ihsanyamak/ScadaGraphics.Studio.git
cd ScadaGraphics.Studio
dotnet run --project src/ScadaGraphics.Studio
```

### Headless CLI Examples
```bash
# List all 46 built-in industrial generators
dotnet run --project src/ScadaGraphics.Cli -- list

# Generate a WinCC Unified / RT Prof V20 .svghmi widget (ISA-101 theme)
dotnet run --project src/ScadaGraphics.Cli -- generate silo-conical --theme isa101 --out out/silo.svghmi

# Generate a native Classic Citect IGraphicsBuilder2 vector script (Fill -> Color enabled, grouped native shapes)
dotnet run --project src/ScadaGraphics.Cli -- generate centrifugal-pump --format citect-vbs --out out/pump_draw_citect.vbs

# Generate a pure-C# vector .emf and a halo-free Classic Citect chroma-key .bmp
dotnet run --project src/ScadaGraphics.Cli -- generate centrifugal-pump --state 1 --rotation 90 --out out/pump.emf
dotnet run --project src/ScadaGraphics.Cli -- generate centrifugal-pump --state 2 --format bmp-chroma --size 128 --out out/pump_fault.bmp

# Validate an external Inkscape/Illustrator SVG against Siemens Portal V20 svghmi.xsd and auto-fix it
dotnet run --project src/ScadaGraphics.Cli -- lint raw_drawing.svg --widget --fix --out clean_widget.svghmi

# Inspect and optimize a large AutoCAD .dwg/.dxf drawing (drops noisy DIM/BORDER/DEFPOINTS layers + RDP simplification)
dotnet run --project src/ScadaGraphics.Cli -- cad-import plant_pump.dwg --inspect
dotnet run --project src/ScadaGraphics.Cli -- cad-import plant_pump.dwg --tolerance 0.5 --bind body-color --out out/pump_dynamic.svghmi
dotnet run --project src/ScadaGraphics.Cli -- cad-import plant_pump.dwg --block VALVE_BLOCK --out out/valve_panel.xml

# Export native editable WinCC vector shapes (Polygon/Rectangle/Circle/Polyline + pre-wired Appearance & Flashing) as TIA Portal V20 Openness XML
dotnet run --project src/ScadaGraphics.Cli -- cad-import plant_pump.dwg --format tia-openness --state-map bitmask --tag Status --out out/pump_screen.xml
dotnet run --project src/ScadaGraphics.Cli -- generate centrifugal-pump --format tia-openness --state-map bitmask --out out/pump_screen.xml

# Bind any imported SVG/CAD drawing layer or color in 1 click to WinCC BodyColor, State (0..5), PLC Bitmask Status, or FillLevel
dotnet run --project src/ScadaGraphics.Cli -- bind drawing.svg --mode body-color --target layer:layer-body --out out/recolorable.svghmi
dotnet run --project src/ScadaGraphics.Cli -- bind drawing.svg --mode state-fill --badges --theme classic-wincc --out out/stateful.svghmi
dotnet run --project src/ScadaGraphics.Cli -- bind drawing.svg --state-map bitmask --out out/bitmask_status.svghmi

# Generate a native editable SIMATIC WinCC OA XML panel (.xml) + CTRL dpConnect snippet (.ctl)
dotnet run --project src/ScadaGraphics.Cli -- generate centrifugal-pump --format wincc-oa --out out/pump_panel.xml

# Initialize a Git-friendly symbol vault and build multi-SCADA project packs (including deduplicated bitmask Faceplate packs & WinCC OA)
dotnet run --project src/ScadaGraphics.Cli -- vault init ./my-vault --name "Plant Library"
dotnet run --project src/ScadaGraphics.Cli -- build ./my-vault --pack plant-standard --target wincc-rtprof --state-map bitmask --out ./dist/rtprof
dotnet run --project src/ScadaGraphics.Cli -- build ./my-vault --pack plant-standard --target wincc-oa --out ./dist/wincc-oa
dotnet run --project src/ScadaGraphics.Cli -- build ./my-vault --pack plant-standard --target citect --citect-mode chroma --out ./dist/citect
```

## Compatibility & Verification Notes

- **Verified offline:** All 46 parametric symbols across 3 themes (`126+` widgets) are validated against the official TIA Portal V20 `svghmi.xsd` schema with `0` errors; MS-EMF and Classic Citect non-AA chroma-key `.bmp` outputs are verified at pixel level on Windows GDI.
- **AutoCAD `.dwg`/`.dxf` scope:** Powered by MIT `ACadSharp` for 2D equipment/P&ID drawings (`Line`, `LwPolyline`, `Circle`, `Arc`, `Ellipse`, `Spline`, `Hatch`, `Text`, `Insert` blocks). 3D solids, external XREFs, and dynamic blocks are not converted.
- **WinCC OA XML panels:** Emits native `<panel version="14">` shapes with `Geometry` transforms, a top transparent `HIT_AREA` click overlay (`dpElementType` type guard + optional `$trendPanel` override), and companion V4 DPT `.dpl` templates. Live visual checks in a licensed WinCC OA GEDI / TIA Portal V20 / Citect Graphics Builder project are recommended before plant deployment.
- **Classic Citect SCADA (7.10–2016):** `File -> Import` inside Citect Graphics Builder converts `.bmp`/`.png`/`.wmf`/`.dxf` into static bitmap objects (`Fill -> Color` disabled). To obtain native editable vector polygons with `Fill -> Color` (`On/off`, `Multi-state`, `Array`, `Threshold`) enabled, use **`Draw in Citect`** or the generated `CitectNativeVectors/*_draw_citect.{vbs,cmd}` scripts targeting Citect's 32-bit `IGraphicsBuilder2` COM API (`ctdraw32.tlb`, matching Citect's Administrator elevation level).

## Build & Test

```bash
dotnet build --configuration Release
dotnet test --configuration Release --no-build --verbosity normal
```

## Author

Built by **[İhsan Yamak](https://github.com/ihsanyamak)** — Automation & Industrial Software Engineer.

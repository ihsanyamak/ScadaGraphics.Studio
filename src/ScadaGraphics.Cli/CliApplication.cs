using System.Globalization;
using System.Text.Json;
using ScadaGraphics.Cad;
using ScadaGraphics.Core.Catalog;
using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.Export.Citect;
using ScadaGraphics.Core.Export.Emf;
using ScadaGraphics.Core.Export.TiaPortal;
using ScadaGraphics.Core.Export.WinCcOa;
using ScadaGraphics.Core.Ir;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using ScadaGraphics.Core.Vault;
using ScadaGraphics.Rendering.Skia;

namespace ScadaGraphics.Cli;

public static class CliApplication
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp(stdout);
            return 0;
        }

        string cmd = args[0].ToLowerInvariant();
        string[] rest = args.Skip(1).ToArray();

        try
        {
            return cmd switch
            {
                "list" => RunList(rest, stdout),
                "generate" => RunGenerate(rest, stdout, stderr),
                "lint" => RunLint(rest, stdout, stderr),
                "cad-import" => RunCadImport(rest, stdout, stderr),
                "bind" => RunBind(rest, stdout, stderr),
                "vault" => RunVault(rest, stdout, stderr),
                "build" => RunBuild(rest, stdout, stderr),
                _ => UnknownCommand(cmd, stderr)
            };
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int UnknownCommand(string cmd, TextWriter stderr)
    {
        stderr.WriteLine($"Unknown command '{cmd}'. Run 'scadagraphics --help' for usage.");
        return 2;
    }

    private static int RunList(string[] args, TextWriter stdout)
    {
        var opts = ParseOptions(args, out _);
        SymbolCategory? cat = null;
        if (opts.TryGetValue("category", out string? catStr) && !string.IsNullOrWhiteSpace(catStr))
        {
            if (Enum.TryParse<SymbolCategory>(catStr, ignoreCase: true, out SymbolCategory parsed))
                cat = parsed;
            else
                throw new ArgumentException($"Unknown category '{catStr}'. Valid: {string.Join(", ", Enum.GetNames<SymbolCategory>())}.");
        }

        IReadOnlyList<SymbolDescriptor> list = SymbolCatalog.Search(category: cat);
        if (opts.ContainsKey("json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(list, SymbolVault.JsonOptions));
            return 0;
        }

        stdout.WriteLine($"Built-in Parametric Industrial Symbols ({list.Count}):");
        stdout.WriteLine($"{"ID",-30} {"Category",-18} {"Standard",-10} {"Display Name"}");
        stdout.WriteLine(new string('-', 88));
        foreach (SymbolDescriptor d in list)
            stdout.WriteLine($"{d.Id,-30} {d.Category,-18} {d.Standard,-10} {d.DisplayName}");
        return 0;
    }

    private static int RunGenerate(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ParseOptions(args, out List<string> pos);
        if (pos.Count == 0)
        {
            stderr.WriteLine("Usage: scadagraphics generate <symbol-type> --out <file> [--theme isa101] [--format svghmi|svg|emf|png|bmp-chroma|bmp-matte|wincc-oa]");
            return 2;
        }

        string symbolType = pos[0];
        ScadaTheme theme = ScadaThemeRegistry.Resolve(opts.GetValueOrDefault("theme") ?? "isa101");
        string? label = opts.GetValueOrDefault("label");
        SvgHmiDtdVersion dtd = ParseDtd(opts.GetValueOrDefault("dtd"));
        string? outPath = opts.GetValueOrDefault("out");

        string format = opts.GetValueOrDefault("format")?.ToLowerInvariant()
            ?? InferFormatFromExtension(outPath)
            ?? "svghmi";

        ScadaSymbolDocument doc = SymbolCatalog.Generate(symbolType, theme, label);
        string svghmiXml = SvgHmiCompiler.CompileWidget(doc, dtd);

        var overrides = new Dictionary<string, RtpuValue>(StringComparer.Ordinal);
        if (TryGetDouble(opts, "state", out double stateVal))
            overrides["State"] = RtpuValue.FromNumber(stateVal);
        if (TryGetDouble(opts, "rotation", out double rotVal))
            overrides["Rotation"] = RtpuValue.FromNumber(rotVal);
        if (TryGetDouble(opts, "fill", out double fillVal))
            overrides["FillLevel"] = RtpuValue.FromNumber(fillVal);
        if (TryGetDouble(opts, "position", out double posVal))
            overrides["Position"] = RtpuValue.FromNumber(posVal);
        if (TryGetDouble(opts, "path", out double pathVal))
            overrides["ActivePath"] = RtpuValue.FromNumber(pathVal);
        if (opts.TryGetValue("pv", out string? pv) && pv is not null)
            overrides["ProcessValue"] = RtpuValue.FromString(pv);

        int size = TryGetInt(opts, "size", 128);
        int scale = TryGetInt(opts, "scale", 1);

        if (format == "svghmi")
        {
            if (string.IsNullOrWhiteSpace(outPath))
            {
                stdout.WriteLine(svghmiXml);
            }
            else
            {
                EnsureParentDir(outPath);
                File.WriteAllText(outPath, svghmiXml);
                stdout.WriteLine($"Generated .svghmi widget: {Path.GetFullPath(outPath)}");
            }
            return 0;
        }

        string staticSvg = RtpuSvgSimulator.EvaluateToStandardSvg(svghmiXml, overrides);

        if (format == "svg")
        {
            if (string.IsNullOrWhiteSpace(outPath))
            {
                stdout.WriteLine(staticSvg);
            }
            else
            {
                EnsureParentDir(outPath);
                File.WriteAllText(outPath, staticSvg);
                stdout.WriteLine($"Generated clean .svg: {Path.GetFullPath(outPath)}");
            }
            return 0;
        }

        if (format is "wincc-oa" or "winccoa" or "oa")
        {
            WinCcOaPanelExportResult oa = WinCcOaPanelExporter.ExportPanel(svghmiXml, doc.DisplayName, theme, scale: Math.Max(1, scale), paramOverrides: overrides);
            if (string.IsNullOrWhiteSpace(outPath))
            {
                stdout.WriteLine(oa.PanelXml);
            }
            else
            {
                EnsureParentDir(outPath);
                File.WriteAllText(outPath, oa.PanelXml);
                string ctlPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outPath))!, $"{Path.GetFileNameWithoutExtension(outPath)}_dpConnect.ctl");
                File.WriteAllText(ctlPath, oa.CtrlScript);
                if (!string.IsNullOrWhiteSpace(oa.CompanionDpl))
                {
                    string dplPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outPath))!, $"{Path.GetFileNameWithoutExtension(outPath)}.dpl");
                    File.WriteAllText(dplPath, oa.CompanionDpl);
                }
                stdout.WriteLine($"Generated WinCC OA native XML panel ({oa.Shapes.Count} editable shapes): {Path.GetFullPath(outPath)}");
                stdout.WriteLine($"Generated WinCC OA CTRL snippet: {ctlPath}");
            }
            return 0;
        }

        if (format is "tia-openness" or "openness" or "openness-xml" or "wincc-vectors")
        {
            StateColorMap opennessMap = opts.TryGetValue("state-map", out string? genMapStr) && !string.IsNullOrWhiteSpace(genMapStr)
                ? StateColorMapRegistry.Resolve(genMapStr, theme)
                : StateColorMapRegistry.PlcBitmaskStatusWord;
            TiaOpennessScreenResult op = TiaOpennessScreenExporter.Export(
                svghmiXml,
                doc.DisplayName,
                new TiaOpennessScreenOptions
                {
                    ScreenName = TiaOpennessScreenExporter.SanitizeScreenName(opts.GetValueOrDefault("name") ?? doc.DisplayName),
                    TargetSizePx = Math.Max(size, 240),
                    StateMap = opennessMap,
                    AppearanceTagName = opts.GetValueOrDefault("tag") ?? "Status",
                    GroupShapes = opts.ContainsKey("group")
                });
            if (string.IsNullOrWhiteSpace(outPath))
            {
                stdout.WriteLine(op.ScreenXml);
            }
            else
            {
                EnsureParentDir(outPath);
                File.WriteAllText(outPath, op.ScreenXml);
                string dir = Path.GetDirectoryName(Path.GetFullPath(outPath))!;
                string ps1Path = Path.Combine(dir, $"{op.ScreenName}_import_tia.ps1");
                string cmdPath = Path.Combine(dir, $"{op.ScreenName}_import_tia.cmd");
                File.WriteAllText(ps1Path, op.ImportScriptPs1);
                File.WriteAllText(cmdPath, op.LauncherCmd);
                stdout.WriteLine($"Generated TIA Portal V20 Openness native vector screen ({op.TotalShapeCount} shapes, {op.AnimatedBodyShapeCount} with Appearance Animation): {Path.GetFullPath(outPath)}");
                stdout.WriteLine($"Generated Openness import helper: {cmdPath}");
            }
            return 0;
        }

        if (format is "citect-vbs" or "citect-vector" or "vbs")
        {
            CitectNativeVectorResult cv = CitectNativeVectorExporter.Export(
                svghmiXml,
                doc.DisplayName,
                new CitectNativeVectorOptions { TargetSizePx = Math.Max(size, 240) },
                overrides);
            if (string.IsNullOrWhiteSpace(outPath))
            {
                stdout.WriteLine(cv.VbScript);
            }
            else
            {
                EnsureParentDir(outPath);
                File.WriteAllText(outPath, cv.VbScript);
                string cmdPath = Path.ChangeExtension(Path.GetFullPath(outPath), ".cmd");
                File.WriteAllText(cmdPath, cv.LauncherCmd);
                stdout.WriteLine($"Generated Classic Citect native vector script ({cv.Shapes.Count} shapes, {cv.FilledShapeCount} filled for Fill->Color): {Path.GetFullPath(outPath)}");
                stdout.WriteLine($"Generated 32-bit Citect launcher: {cmdPath}");
            }
            return 0;
        }

        if (string.IsNullOrWhiteSpace(outPath))
        {
            stderr.WriteLine($"Binary format '{format}' requires --out <file>.");
            return 2;
        }

        EnsureParentDir(outPath);
        switch (format)
        {
            case "emf":
            {
                byte[] emf = SvgToEmfConverter.Convert(staticSvg);
                File.WriteAllBytes(outPath, emf);
                stdout.WriteLine($"Generated pure-C# MS-EMF ({emf.Length} bytes): {Path.GetFullPath(outPath)}");
                return 0;
            }
            case "png":
            {
                var renderer = new SkiaSvgRenderer();
                HmiColor? bg = opts.TryGetValue("bg", out string? bgStr) && HmiColor.TryParse(bgStr, out HmiColor parsedBg) ? parsedBg : null;
                byte[] png = renderer.RenderPng(staticSvg, size, size, bg, scale);
                File.WriteAllBytes(outPath, png);
                stdout.WriteLine($"Generated PNG ({size * scale}x{size * scale}, {png.Length} bytes): {Path.GetFullPath(outPath)}");
                return 0;
            }
            case "bmp":
            case "bmp-chroma":
            {
                var renderer = new SkiaSvgRenderer();
                HmiColor chroma = HmiColor.Parse(opts.GetValueOrDefault("chroma") ?? "#FF00FF");
                byte[] bmp = renderer.RenderCitectBmp(staticSvg, size, size, CitectBmpMode.ChromaKeyNonAa, chroma);
                File.WriteAllBytes(outPath, bmp);
                stdout.WriteLine($"Generated halo-free Citect chroma-key BMP ({size}x{size}, key={chroma.ToHexRgb()}): {Path.GetFullPath(outPath)}");
                return 0;
            }
            case "bmp-matte":
            {
                var renderer = new SkiaSvgRenderer();
                HmiColor matte = HmiColor.Parse(opts.GetValueOrDefault("matte") ?? "#C0C0C0");
                byte[] bmp = renderer.RenderCitectBmp(staticSvg, size, size, CitectBmpMode.MatteBackground, matte);
                File.WriteAllBytes(outPath, bmp);
                stdout.WriteLine($"Generated Citect matte BMP ({size}x{size}, matte={matte.ToHexRgb()}): {Path.GetFullPath(outPath)}");
                return 0;
            }
            default:
                stderr.WriteLine($"Unsupported format '{format}'. Expected: svghmi, svg, emf, png, bmp-chroma, bmp-matte, wincc-oa, citect-vbs.");
                return 2;
        }
    }

    private static int RunLint(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ParseOptions(args, out List<string> pos);
        if (pos.Count == 0)
        {
            stderr.WriteLine("Usage: scadagraphics lint <file.svg|.svghmi> [--widget] [--fix] [--out <fixed-file>] [--json]");
            return 2;
        }

        string filePath = pos[0];
        if (!File.Exists(filePath))
        {
            stderr.WriteLine($"File not found: {filePath}");
            return 1;
        }

        bool requireWidget = opts.ContainsKey("widget") || filePath.EndsWith(".svghmi", StringComparison.OrdinalIgnoreCase);
        bool fix = opts.ContainsKey("fix");
        bool json = opts.ContainsKey("json");

        string xml = File.ReadAllText(filePath);
        LintReport report;

        if (fix)
        {
            string widgetName = Path.GetFileNameWithoutExtension(filePath);
            SanitizeResult res = SvgHmiSanitizer.Sanitize(xml, wrapAsWidget: requireWidget, widgetName: widgetName);
            string targetOut = opts.GetValueOrDefault("out") ?? filePath;
            EnsureParentDir(targetOut);
            File.WriteAllText(targetOut, res.SanitizedXml);
            report = res.RemainingDiagnostics;

            if (!json)
            {
                stdout.WriteLine($"Sanitized '{filePath}' -> '{Path.GetFullPath(targetOut)}' ({res.ChangesApplied.Count} fix(es) applied):");
                foreach (string c in res.ChangesApplied)
                    stdout.WriteLine($"  + {c}");
            }
        }
        else
        {
            report = SvgHmiLinter.Lint(xml, requireWidgetHeader: requireWidget);
        }

        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(report, SymbolVault.JsonOptions));
        }
        else
        {
            foreach (LintDiagnostic d in report.Diagnostics)
                stdout.WriteLine($"[{d.Severity.ToString().ToUpperInvariant(),-7}] {d.RuleId} ({d.Line}:{d.Column}): {d.Message}");

            stdout.WriteLine($"Lint summary: {report.ErrorCount} error(s), {report.WarningCount} warning(s), {report.InfoCount} info.");
        }

        return report.IsValid ? 0 : 1;
    }

    private static int RunVault(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0)
        {
            stderr.WriteLine("Usage: scadagraphics vault <init|list|import> ...");
            return 2;
        }

        string sub = args[0].ToLowerInvariant();
        var opts = ParseOptions(args.Skip(1).ToArray(), out List<string> pos);

        switch (sub)
        {
            case "init":
            {
                if (pos.Count == 0)
                {
                    stderr.WriteLine("Usage: scadagraphics vault init <directory> [--name <name>] [--theme isa101] [--no-seed]");
                    return 2;
                }
                string dir = pos[0];
                string name = opts.GetValueOrDefault("name") ?? "SCADA Symbol Library";
                bool seed = !opts.ContainsKey("no-seed");
                ScadaTheme theme = ScadaThemeRegistry.Resolve(opts.GetValueOrDefault("theme") ?? "isa101");
                SymbolVault vault = SymbolVaultService.InitializeVault(dir, name, seedBuiltinCatalog: seed, seedTheme: theme);
                stdout.WriteLine($"Initialized vault '{vault.Index.Name}' at '{vault.RootDirectory}' ({vault.Symbols.Count} symbols, {vault.Packs.Count} packs).");
                return 0;
            }
            case "list":
            {
                if (pos.Count == 0)
                {
                    stderr.WriteLine("Usage: scadagraphics vault list <directory> [--search <q>] [--category <cat>] [--json]");
                    return 2;
                }
                SymbolVault vault = SymbolVaultService.OpenVault(pos[0]);
                var results = SymbolVaultService.Search(vault, opts.GetValueOrDefault("search"), opts.GetValueOrDefault("category"));
                if (opts.ContainsKey("json"))
                {
                    stdout.WriteLine(JsonSerializer.Serialize(results, SymbolVault.JsonOptions));
                }
                else
                {
                    stdout.WriteLine($"Vault '{vault.Index.Name}' ({results.Count} matching symbol(s)):");
                    foreach (VaultSymbolEntry s in results)
                        stdout.WriteLine($"  {s.Id,-28} [{s.Category,-16}] ({s.SourceKind}) {s.DisplayName}");
                }
                return 0;
            }
            case "import":
            {
                if (pos.Count < 2)
                {
                    stderr.WriteLine("Usage: scadagraphics vault import <vault-dir> <file.svg|.svghmi|.dxf|.dwg> [--id <id>] [--category <cat>] [--widget]");
                    return 2;
                }
                SymbolVault vault = SymbolVaultService.OpenVault(pos[0]);
                string importExt = Path.GetExtension(pos[1]).ToLowerInvariant();
                if (importExt is ".dwg" or ".dxf")
                {
                    CadImportResult cadRes = CadImporter.Import(pos[1]);
                    string baseName = Path.GetFileNameWithoutExtension(pos[1]);
                    bool cadSanitize = !opts.ContainsKey("no-sanitize");
                    bool cadWrapWidget = opts.ContainsKey("widget") || cadSanitize;
                    var (cadEntry, cadSan) = SymbolVaultService.ImportXmlContent(
                        vault,
                        cadRes.SvgXml,
                        baseName,
                        customId: opts.GetValueOrDefault("id"),
                        category: opts.GetValueOrDefault("category") ?? "CAD",
                        description: $"Imported from {Path.GetFileName(pos[1])} ({cadRes.Stats.RawEntityCount} CAD entities -> {cadRes.Stats.OutputElementCount} SVG elements, {FormatDeltaPercent(cadRes.Stats.SizeReductionPercent)}).",
                        tags: ["cad", importExt.TrimStart('.')],
                        sourceKind: VaultSymbolSourceKind.ImportedCad,
                        autoSanitize: cadSanitize,
                        wrapAsWidget: cadWrapWidget);
                    stdout.WriteLine($"Imported CAD '{cadEntry.Id}' into vault '{vault.RootDirectory}'. Entities: {cadRes.Stats.RawEntityCount} -> {cadRes.Stats.OutputElementCount} | Size: {cadRes.Stats.OutputBytes} B ({FormatDeltaPercent(cadRes.Stats.SizeReductionPercent)}). Errors: {cadSan?.RemainingDiagnostics.ErrorCount ?? 0}.");
                    return 0;
                }

                bool sanitize = !opts.ContainsKey("no-sanitize");
                bool wrapWidget = opts.ContainsKey("widget") || pos[1].EndsWith(".svghmi", StringComparison.OrdinalIgnoreCase);
                var (entry, sres) = SymbolVaultService.ImportExternalFile(
                    vault, pos[1], opts.GetValueOrDefault("id"), opts.GetValueOrDefault("category") ?? "Imported",
                    autoSanitize: sanitize, wrapAsWidget: wrapWidget);
                stdout.WriteLine($"Imported '{entry.Id}' into vault '{vault.RootDirectory}'. Sanitizer fixes: {sres?.ChangesApplied.Count ?? 0}. Remaining errors: {sres?.RemainingDiagnostics.ErrorCount ?? 0}.");
                return 0;
            }
            default:
                stderr.WriteLine($"Unknown vault subcommand '{sub}'. Expected: init, list, import.");
                return 2;
        }
    }

    private static int RunBuild(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ParseOptions(args, out List<string> pos);
        if (pos.Count == 0 || !opts.TryGetValue("out", out string? outDir) || string.IsNullOrWhiteSpace(outDir))
        {
            stderr.WriteLine("Usage: scadagraphics build <vault-dir> [--pack <pack.json|pack-id>] [--target wincc-unified|wincc-rtprof|wincc-rtprof-legacy|wincc-classic|wincc-oa|citect|ignition] --out <dir>");
            return 2;
        }

        SymbolVault vault = SymbolVaultService.OpenVault(pos[0]);
        ProjectExportPack pack;

        if (opts.TryGetValue("pack", out string? packRef) && !string.IsNullOrWhiteSpace(packRef))
        {
            if (File.Exists(packRef))
            {
                pack = JsonSerializer.Deserialize<ProjectExportPack>(File.ReadAllText(packRef), SymbolVault.JsonOptions)
                    ?? throw new InvalidDataException($"Invalid pack JSON '{packRef}'.");
            }
            else
            {
                pack = vault.Packs.FirstOrDefault(p => p.PackId.Equals(packRef, StringComparison.OrdinalIgnoreCase))
                    ?? throw new FileNotFoundException($"Pack '{packRef}' not found as file or vault pack ID.");
            }
        }
        else
        {
            pack = new ProjectExportPack
            {
                PackId = "vault-all",
                Name = $"{vault.Index.Name} Full Export",
                ThemeId = vault.Index.DefaultThemeId,
                SymbolIds = vault.Symbols.Select(s => s.Id).ToList()
            };
        }

        if (opts.TryGetValue("target", out string? targetStr) && !string.IsNullOrWhiteSpace(targetStr))
            pack.Target = ParseTarget(targetStr);

        if (opts.TryGetValue("citect-mode", out string? cm) && !string.IsNullOrWhiteSpace(cm))
            pack.CitectBmpMode = cm.Equals("matte", StringComparison.OrdinalIgnoreCase)
                ? CitectBmpMode.MatteBackground
                : CitectBmpMode.ChromaKeyNonAa;

        if (opts.ContainsKey("size"))
            pack.RasterSize = TryGetInt(opts, "size", pack.RasterSize);

        if (opts.ContainsKey("scale"))
            pack.RasterScale = TryGetInt(opts, "scale", pack.RasterScale);

        if (opts.TryGetValue("chroma", out string? chromaHex) && !string.IsNullOrWhiteSpace(chromaHex))
            pack.ChromaKeyHex = chromaHex;

        if (opts.TryGetValue("matte", out string? matteHex) && !string.IsNullOrWhiteSpace(matteHex))
            pack.MatteBackgroundHex = matteHex;

        if (opts.TryGetValue("dtd", out string? dtdStr) && !string.IsNullOrWhiteSpace(dtdStr))
            pack.DtdVersion = ParseDtd(dtdStr);

        ScadaTheme? themeOverride = opts.TryGetValue("theme", out string? th) && !string.IsNullOrWhiteSpace(th)
            ? ScadaThemeRegistry.Resolve(th)
            : null;

        if (opts.TryGetValue("state-map", out string? stateMapStr) && !string.IsNullOrWhiteSpace(stateMapStr))
        {
            StateColorMap map = StateColorMapRegistry.Resolve(stateMapStr, themeOverride);
            pack.CustomStateMap = map.IsStandardSequential ? null : map;
        }

        var renderer = new SkiaSvgRenderer();
        ScadaExportReport report = ScadaExportService.ExportPack(vault, pack, outDir, renderer, themeOverride);

        stdout.WriteLine($"Built pack '{pack.PackId}' for target '{report.Target}' -> '{report.OutputDirectory}'");
        stdout.WriteLine($"Symbols: {report.SymbolCount} | Files written: {report.FilesWritten.Count} | Warnings: {report.Warnings.Count}");
        foreach (string w in report.Warnings)
            stdout.WriteLine($"  [WARN] {w}");

        return 0;
    }

    public static ScadaTarget ParseTarget(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "wincc-unified" or "unified" => ScadaTarget.WinCcUnified,
        "wincc-rtprof" or "wincc-rtprof-v20" or "rtprof" or "rtprof-v20" => ScadaTarget.WinCcRtProfV20,
        "wincc-rtprof-legacy" or "rtprof-legacy" or "comfort" => ScadaTarget.WinCcRtProfLegacy,
        "wincc-classic" or "wincc-v7" or "wincc-v8" => ScadaTarget.WinCcClassic,
        "wincc-oa" or "winccoa" or "oa" => ScadaTarget.WinCcOa,
        "citect" or "citect-classic" => ScadaTarget.CitectClassic,
        "ignition" or "web" or "ignition-web" => ScadaTarget.IgnitionWeb,
        _ => throw new ArgumentException($"Unknown SCADA target '{raw}'. Valid: wincc-unified, wincc-rtprof, wincc-rtprof-legacy, wincc-classic, wincc-oa, citect, ignition.")
    };

    private static int RunCadImport(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ParseOptions(args, out List<string> pos);
        if (pos.Count == 0)
        {
            stderr.WriteLine("Usage: scadagraphics cad-import <file.dwg|.dxf> [--inspect] [--out <file.svg|.svghmi|.xml>] [--block <name>] [--layers <l1,l2>] [--exclude-layers <l1,l2>] [--no-filter-noisy] [--tolerance 0.5] [--min-feature 0.35] [--decimals 1] [--no-merge] [--size 256] [--bind body-color|stroke-color|state-fill|state-stroke|fill-level] [--badges] [--theme isa101] [--vault <dir>] [--json]");
            return 2;
        }

        string filePath = pos[0];
        if (!File.Exists(filePath))
        {
            stderr.WriteLine($"CAD file not found: {filePath}");
            return 1;
        }

        CadLoadedDocument loaded = CadImporter.Load(filePath);
        if (opts.ContainsKey("inspect"))
        {
            if (opts.ContainsKey("json"))
            {
                stdout.WriteLine(JsonSerializer.Serialize(loaded.Summary, SymbolVault.JsonOptions));
            }
            else
            {
                stdout.WriteLine($"CAD Drawing: {loaded.Summary.FileName} ({loaded.Summary.Format} {loaded.Summary.CadVersion})");
                stdout.WriteLine($"ModelSpace entities: {loaded.Summary.TotalModelSpaceEntities}");
                stdout.WriteLine($"Layers ({loaded.Summary.Layers.Count}):");
                foreach (CadLayerInfo l in loaded.Summary.Layers)
                    stdout.WriteLine($"  {l.Name,-28} {l.EntityCount,6} entities  {l.ColorHex}  {(l.IsNoisyByDefault ? "[NOISY]" : "")}{(l.IsFrozen || !l.IsOn ? " [HIDDEN]" : "")}");
                stdout.WriteLine($"Blocks ({loaded.Summary.Blocks.Count}):");
                foreach (CadBlockInfo b in loaded.Summary.Blocks)
                    stdout.WriteLine($"  {b.Name,-28} {b.EntityCount,6} entities");
            }
            return 0;
        }

        bool isTiaOpennessExport = string.Equals(opts.GetValueOrDefault("format"), "tia-openness", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(opts.GetValueOrDefault("format"), "openness", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(opts.GetValueOrDefault("format"), "openness-xml", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(opts.GetValueOrDefault("format"), "wincc-vectors", StringComparison.OrdinalIgnoreCase);

        var cadOpts = new CadImportOptions
        {
            BlockName = opts.GetValueOrDefault("block"),
            FilterNoisyLayers = !opts.ContainsKey("no-filter-noisy"),
            SkipHiddenLayers = !opts.ContainsKey("include-hidden"),
            IncludeText = !opts.ContainsKey("no-text"),
            IncludeHatches = !opts.ContainsKey("no-hatches"),
            MergePathsByStyle = !opts.ContainsKey("no-merge"),
            GenerateSolidBodySilhouette = opts.ContainsKey("solid-body") || isTiaOpennessExport,
            HighContrastLinesOnSolidBody = opts.ContainsKey("solid-body") || isTiaOpennessExport,
            DecimalPlaces = TryGetInt(opts, "decimals", 1)
        };

        if (TryGetDouble(opts, "tolerance", out double tol))
            cadOpts.SimplifyTolerance = tol;
        if (TryGetDouble(opts, "min-feature", out double minFeat))
            cadOpts.MinFeatureSize = minFeat;
        if (TryGetDouble(opts, "size", out double sz))
            cadOpts.TargetSize = sz;

        if (opts.TryGetValue("layers", out string? incLayers) && !string.IsNullOrWhiteSpace(incLayers))
            cadOpts.IncludedLayers = new HashSet<string>(incLayers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);

        if (opts.TryGetValue("exclude-layers", out string? excLayers) && !string.IsNullOrWhiteSpace(excLayers))
            cadOpts.ExcludedLayers = new HashSet<string>(excLayers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);

        CadImportResult res = CadImporter.Import(loaded, cadOpts);
        string outputXml = res.SvgXml;
        DynamicBindResult? bindRes = null;

        string? outPath = opts.GetValueOrDefault("out");
        string? outExt = string.IsNullOrWhiteSpace(outPath) ? null : Path.GetExtension(outPath).ToLowerInvariant();
        ScadaTheme theme = ScadaThemeRegistry.Resolve(opts.GetValueOrDefault("theme") ?? "isa101");
        string widgetName = Path.GetFileNameWithoutExtension(filePath);

        StateColorMap? customStateMap = opts.TryGetValue("state-map", out string? cadMapStr) && !string.IsNullOrWhiteSpace(cadMapStr)
            ? StateColorMapRegistry.Resolve(cadMapStr, theme)
            : null;

        if ((opts.TryGetValue("bind", out string? bindStr) && !string.IsNullOrWhiteSpace(bindStr)) ||
            customStateMap is { IsStandardSequential: false })
        {
            DynamicBindMode mode = !string.IsNullOrWhiteSpace(bindStr)
                ? ParseBindMode(bindStr)
                : DynamicBindMode.StateColorFill;
            string? explicitTarget = opts.GetValueOrDefault("target");
            bool targetSilhouetteOnly = string.IsNullOrWhiteSpace(explicitTarget) &&
                outputXml.Contains("id=\"layer-body-silhouette\"", StringComparison.Ordinal) &&
                mode is DynamicBindMode.DirectBodyColor or DynamicBindMode.StateColorFill;
            var (targetKind, targetSel) = targetSilhouetteOnly
                ? (BindTargetKind.LayerOrGroup, "layer-body-silhouette")
                : ParseBindTarget(explicitTarget);
            bindRes = SvgDynamicBinder.ApplyBinding(outputXml, new DynamicBindOptions
            {
                Mode = mode,
                TargetKind = targetKind,
                TargetSelector = targetSel,
                ParameterName = opts.GetValueOrDefault("param"),
                DefaultColorHex = opts.GetValueOrDefault("color"),
                AddIsaStatusBadges = opts.ContainsKey("badges"),
                Theme = theme,
                CustomStateMap = customStateMap is { IsStandardSequential: false } ? customStateMap : null,
                WidgetName = widgetName,
                DtdVersion = ParseDtd(opts.GetValueOrDefault("dtd"))
            });
            outputXml = bindRes.BoundXml;
        }
        else if (outExt == ".svghmi")
        {
            SanitizeResult san = SvgHmiSanitizer.Sanitize(outputXml, wrapAsWidget: true, widgetName: widgetName, dtdVersion: ParseDtd(opts.GetValueOrDefault("dtd")));
            outputXml = san.SanitizedXml;
        }

        if (opts.TryGetValue("vault", out string? vaultDir) && !string.IsNullOrWhiteSpace(vaultDir))
        {
            SymbolVault vault = SymbolVaultService.OpenVault(vaultDir);
            var (entry, _) = SymbolVaultService.ImportXmlContent(
                vault,
                outputXml,
                widgetName,
                customId: opts.GetValueOrDefault("id"),
                category: opts.GetValueOrDefault("category") ?? "CAD",
                description: $"Imported from {Path.GetFileName(filePath)} ({res.Stats.RawEntityCount} -> {res.Stats.OutputElementCount}, -{res.Stats.SizeReductionPercent:0.0}%).",
                tags: ["cad", loaded.Summary.Format.ToLowerInvariant()],
                sourceKind: VaultSymbolSourceKind.ImportedCad,
                autoSanitize: bindRes is null,
                wrapAsWidget: true);
            if (!opts.ContainsKey("json"))
                stdout.WriteLine($"Added CAD symbol '{entry.Id}' to vault '{vault.RootDirectory}'.");
        }

        if (!string.IsNullOrWhiteSpace(outPath))
        {
            EnsureParentDir(outPath);
            if (isTiaOpennessExport)
            {
                TiaOpennessScreenResult op = TiaOpennessScreenExporter.Export(
                    outputXml,
                    widgetName,
                    new TiaOpennessScreenOptions
                    {
                        ScreenName = TiaOpennessScreenExporter.SanitizeScreenName(opts.GetValueOrDefault("name") ?? widgetName),
                        TargetSizePx = TryGetInt(opts, "size", 280),
                        StateMap = customStateMap ?? StateColorMapRegistry.PlcBitmaskStatusWord,
                        AppearanceTagName = opts.GetValueOrDefault("tag") ?? "Status",
                        GroupShapes = opts.ContainsKey("group")
                    });
                File.WriteAllText(outPath, op.ScreenXml);
                string dir = Path.GetDirectoryName(Path.GetFullPath(outPath))!;
                File.WriteAllText(Path.Combine(dir, $"{op.ScreenName}_import_tia.ps1"), op.ImportScriptPs1);
                File.WriteAllText(Path.Combine(dir, $"{op.ScreenName}_import_tia.cmd"), op.LauncherCmd);
                if (!opts.ContainsKey("json"))
                    stdout.WriteLine($"Exported TIA Portal V20 Openness native vector screen ({op.TotalShapeCount} shapes, {op.AnimatedBodyShapeCount} with Appearance Animation): {Path.GetFullPath(outPath)}");
            }
            else if (outExt == ".xml")
            {
                WinCcOaPanelExportResult oa = WinCcOaPanelExporter.ExportPanel(outputXml, widgetName, theme);
                File.WriteAllText(outPath, oa.PanelXml);
                string ctlPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outPath))!, $"{Path.GetFileNameWithoutExtension(outPath)}_dpConnect.ctl");
                File.WriteAllText(ctlPath, oa.CtrlScript);
                if (!string.IsNullOrWhiteSpace(oa.CompanionDpl))
                {
                    string dplPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outPath))!, $"{Path.GetFileNameWithoutExtension(outPath)}.dpl");
                    File.WriteAllText(dplPath, oa.CompanionDpl);
                }
                if (!opts.ContainsKey("json"))
                    stdout.WriteLine($"Exported WinCC OA panel ({oa.Shapes.Count} native shapes): {Path.GetFullPath(outPath)}");
            }
            else if (outExt == ".vbs")
            {
                CitectNativeVectorResult cv = CitectNativeVectorExporter.Export(
                    outputXml,
                    widgetName,
                    new CitectNativeVectorOptions { TargetSizePx = TryGetInt(opts, "size", 260) });
                File.WriteAllText(outPath, cv.VbScript);
                string cmdPath = Path.ChangeExtension(Path.GetFullPath(outPath), ".cmd");
                File.WriteAllText(cmdPath, cv.LauncherCmd);
                if (!opts.ContainsKey("json"))
                    stdout.WriteLine($"Exported Classic Citect native vector script ({cv.Shapes.Count} shapes, {cv.FilledShapeCount} filled for Fill->Color): {Path.GetFullPath(outPath)}");
            }
            else
            {
                File.WriteAllText(outPath, outputXml);
            }
        }
        else if (!opts.ContainsKey("json") && !opts.ContainsKey("vault"))
        {
            stdout.WriteLine(outputXml);
            return bindRes is { LintReport.IsValid: false } ? 1 : 0;
        }

        if (opts.ContainsKey("json"))
        {
            var payload = new
            {
                stats = res.Stats,
                boundElements = bindRes?.BoundElementCount ?? 0,
                lintErrors = bindRes?.LintReport.ErrorCount ?? 0,
                outputPath = outPath is not null ? Path.GetFullPath(outPath) : null
            };
            stdout.WriteLine(JsonSerializer.Serialize(payload, SymbolVault.JsonOptions));
        }
        else
        {
            CadImportStats s = res.Stats;
            stdout.WriteLine($"CAD Import: {loaded.Summary.FileName} [{s.SourceBlockName}] -> {(outPath is not null ? Path.GetFullPath(outPath) : "(memory)")}");
            stdout.WriteLine($"  Entities : {s.RawEntityCount} raw -> {s.FilteredEntityCount} kept -> {s.OutputElementCount} SVG elements");
            stdout.WriteLine($"  Vertices : {s.RawVertexCount} -> {s.OptimizedVertexCount} ({FormatDeltaPercent(s.VertexReductionPercent)})");
            stdout.WriteLine($"  Size     : {s.RawEstimatedSvgBytes / 1024.0:0.1} KB est -> {s.OutputBytes / 1024.0:0.1} KB ({FormatDeltaPercent(s.SizeReductionPercent)})");
            if (s.DroppedNoisyLayers.Count > 0)
                stdout.WriteLine($"  Filtered noisy layers: {string.Join(", ", s.DroppedNoisyLayers)}");
            if (bindRes is not null)
                stdout.WriteLine($"  Dynamic binding: {bindRes.BoundElementCount} element(s) bound | XSD errors: {bindRes.LintReport.ErrorCount}");
        }

        return bindRes is { LintReport.IsValid: false } ? 1 : 0;
    }

    private static int RunBind(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ParseOptions(args, out List<string> pos);
        if (pos.Count == 0)
        {
            stderr.WriteLine("Usage: scadagraphics bind <file.svg|.svghmi|.dxf|.dwg> [--inspect] [--mode body-color|stroke-color|state-fill|state-stroke|fill-level] [--target all|layer:<id>|fill:<#hex>|stroke:<#hex>|id:<id>] [--param <name>] [--color <#hex>] [--badges] [--theme isa101] --out <file.svghmi>");
            return 2;
        }

        string filePath = pos[0];
        if (!File.Exists(filePath))
        {
            stderr.WriteLine($"File not found: {filePath}");
            return 1;
        }

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        string xml = ext is ".dwg" or ".dxf"
            ? CadImporter.Import(filePath).SvgXml
            : File.ReadAllText(filePath);
        if (opts.ContainsKey("inspect"))
        {
            IReadOnlyList<BindableTargetInfo> targets = SvgDynamicBinder.InspectTargets(xml);
            if (opts.ContainsKey("json"))
            {
                stdout.WriteLine(JsonSerializer.Serialize(targets, SymbolVault.JsonOptions));
            }
            else
            {
                stdout.WriteLine($"Bindable targets in '{Path.GetFileName(filePath)}' ({targets.Count}):");
                foreach (BindableTargetInfo t in targets)
                    stdout.WriteLine($"  [{t.Kind,-12}] {t.Selector,-26} {t.ElementCount,4} shapes  {(t.SampleColorHex ?? "none"),-8}  {(t.HasClosedShapes ? "closed" : "open")} {(t.IsAlreadyBound ? "[BOUND]" : "")}");
            }
            return 0;
        }

        ScadaTheme theme = ScadaThemeRegistry.Resolve(opts.GetValueOrDefault("theme") ?? "isa101");
        StateColorMap? customStateMap = opts.TryGetValue("state-map", out string? bindMapStr) && !string.IsNullOrWhiteSpace(bindMapStr)
            ? StateColorMapRegistry.Resolve(bindMapStr, theme)
            : null;
        string modeStr = opts.GetValueOrDefault("mode")
            ?? (customStateMap is { IsStandardSequential: false } ? "state-fill" : "body-color");
        DynamicBindMode mode = ParseBindMode(modeStr);
        var (targetKind, targetSel) = ParseBindTarget(opts.GetValueOrDefault("target"));

        DynamicBindResult result = SvgDynamicBinder.ApplyBinding(xml, new DynamicBindOptions
        {
            Mode = mode,
            TargetKind = targetKind,
            TargetSelector = targetSel,
            ParameterName = opts.GetValueOrDefault("param"),
            DefaultColorHex = opts.GetValueOrDefault("color"),
            AddIsaStatusBadges = opts.ContainsKey("badges"),
            Theme = theme,
            CustomStateMap = customStateMap is { IsStandardSequential: false } ? customStateMap : null,
            WidgetName = Path.GetFileNameWithoutExtension(filePath),
            DtdVersion = ParseDtd(opts.GetValueOrDefault("dtd"))
        });

        string? outPath = opts.GetValueOrDefault("out");
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            EnsureParentDir(outPath);
            File.WriteAllText(outPath, result.BoundXml);
        }
        else if (!opts.ContainsKey("json"))
        {
            stdout.WriteLine(result.BoundXml);
            return result.LintReport.IsValid ? 0 : 1;
        }

        if (opts.ContainsKey("json"))
        {
            var payload = new
            {
                boundElements = result.BoundElementCount,
                parametersAdded = result.ParametersAdded,
                notes = result.Notes,
                lintErrors = result.LintReport.ErrorCount,
                lintWarnings = result.LintReport.WarningCount,
                outputPath = outPath is not null ? Path.GetFullPath(outPath) : null
            };
            stdout.WriteLine(JsonSerializer.Serialize(payload, SymbolVault.JsonOptions));
        }
        else
        {
            stdout.WriteLine($"Bound '{Path.GetFileName(filePath)}' ({mode}) -> '{Path.GetFullPath(outPath!)}'");
            foreach (string n in result.Notes)
                stdout.WriteLine($"  + {n}");
            stdout.WriteLine($"  Portal V20 XSD Lint: {result.LintReport.ErrorCount} error(s), {result.LintReport.WarningCount} warning(s).");
        }

        return result.LintReport.IsValid ? 0 : 1;
    }

    public static DynamicBindMode ParseBindMode(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "body-color" or "bodycolor" or "direct-body-color" or "fill" => DynamicBindMode.DirectBodyColor,
        "stroke-color" or "strokecolor" or "direct-stroke-color" or "stroke" => DynamicBindMode.DirectStrokeColor,
        "state-fill" or "statecolorfill" or "state" => DynamicBindMode.StateColorFill,
        "state-stroke" or "statecolorstroke" => DynamicBindMode.StateColorStroke,
        "fill-level" or "filllevel" or "fill-level-clip" => DynamicBindMode.FillLevelClip,
        _ => throw new ArgumentException($"Unknown bind mode '{raw}'. Valid: body-color, stroke-color, state-fill, state-stroke, fill-level.")
    };

    private static (BindTargetKind Kind, string? Selector) ParseBindTarget(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Equals("all", StringComparison.OrdinalIgnoreCase) || raw == "*")
            return (BindTargetKind.AllShapes, "*");

        int colon = raw.IndexOf(':');
        if (colon > 0)
        {
            string prefix = raw[..colon].Trim().ToLowerInvariant();
            string sel = raw[(colon + 1)..].Trim();
            return prefix switch
            {
                "layer" or "group" or "g" => (BindTargetKind.LayerOrGroup, sel),
                "fill" => (BindTargetKind.FillColor, sel),
                "stroke" => (BindTargetKind.StrokeColor, sel),
                "id" or "shape" => (BindTargetKind.ElementId, sel),
                _ => (BindTargetKind.LayerOrGroup, raw.Trim())
            };
        }

        if (raw.Trim().StartsWith('#'))
            return (BindTargetKind.FillColor, raw.Trim());

        return (BindTargetKind.LayerOrGroup, raw.Trim());
    }

    private static SvgHmiDtdVersion ParseDtd(string? raw) => (raw ?? "svg14").Trim().ToLowerInvariant() switch
    {
        "svg14" or "1.4" => SvgHmiDtdVersion.Svg14,
        "svg18" or "1.8" => SvgHmiDtdVersion.Svg18,
        "svg19" or "1.9" => SvgHmiDtdVersion.Svg19,
        _ => throw new ArgumentException($"Unknown DTD version '{raw}'. Valid: svg14, svg18, svg19.")
    };

    private static string? InferFormatFromExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".svghmi" => "svghmi",
            ".svg" => "svg",
            ".emf" => "emf",
            ".png" => "png",
            ".bmp" => "bmp-chroma",
            ".xml" => "wincc-oa",
            ".vbs" => "citect-vbs",
            _ => null
        };
    }

    private static readonly HashSet<string> BooleanFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "fix", "widget", "json", "no-seed", "no-sanitize", "help",
        "inspect", "badges", "no-filter-noisy", "include-hidden", "no-text", "no-hatches", "no-merge", "solid-body", "group"
    };

    private static Dictionary<string, string?> ParseOptions(string[] args, out List<string> positionals)
    {
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        positionals = [];

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                string key = arg[2..];
                int eq = key.IndexOf('=');
                if (eq > 0)
                {
                    map[key[..eq]] = key[(eq + 1)..];
                }
                else if (BooleanFlags.Contains(key))
                {
                    map[key] = "true";
                }
                else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    map[key] = args[++i];
                }
                else
                {
                    map[key] = "true";
                }
            }
            else
            {
                positionals.Add(arg);
            }
        }
        return map;
    }

    private static bool TryGetDouble(Dictionary<string, string?> opts, string key, out double val)
    {
        val = 0;
        return opts.TryGetValue(key, out string? s) &&
               double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out val);
    }

    private static int TryGetInt(Dictionary<string, string?> opts, string key, int fallback) =>
        opts.TryGetValue(key, out string? s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
            ? v
            : fallback;

    private static string FormatDeltaPercent(double reductionPercent) =>
        reductionPercent >= 0
            ? $"-{reductionPercent:0.0}%"
            : $"+{Math.Abs(reductionPercent):0.0}%";

    private static void EnsureParentDir(string path)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }

    private static void PrintHelp(TextWriter stdout)
    {
        stdout.WriteLine("ScadaGraphics.Studio CLI — Multi-SCADA Vector Generator, .svghmi Linter & Vault Builder");
        stdout.WriteLine();
        stdout.WriteLine("Commands:");
        stdout.WriteLine("  list [--category <BulkProcess|FluidMechanical|ThermalProcess|ElectricalPiping>] [--json]");
        stdout.WriteLine("  generate <symbol-type> [--theme isa101|classic-wincc|dark-control-room|<theme.json>]");
        stdout.WriteLine("           [--state 0..5] [--fill 0..100] [--position 0..100] [--rotation 0|90|180|270]");
        stdout.WriteLine("           [--label <tag>] [--dtd svg14|svg18|svg19] [--size 128] [--scale 1..4]");
        stdout.WriteLine("           [--format svghmi|svg|emf|png|bmp-chroma|bmp-matte|wincc-oa|citect-vbs|tia-openness] [--state-map standard|bitmask|<map.json>] [--tag <name>] [--group] --out <file>");
        stdout.WriteLine("  lint <file.svg|.svghmi> [--widget] [--fix] [--out <fixed-file>] [--json]");
        stdout.WriteLine("  cad-import <file.dwg|.dxf> [--inspect] [--block <name>] [--layers <l1,l2>] [--exclude-layers <l1,l2>]");
        stdout.WriteLine("             [--no-filter-noisy] [--tolerance 0.5] [--min-feature 0.35] [--decimals 1] [--no-merge] [--solid-body]");
        stdout.WriteLine("             [--bind body-color|stroke-color|state-fill|state-stroke|fill-level] [--state-map standard|bitmask|<map.json>] [--badges]");
        stdout.WriteLine("             [--format tia-openness] [--tag <name>] [--group] [--vault <dir>] --out <file.svg|.svghmi|.xml|.vbs>");
        stdout.WriteLine("  bind <file.svg|.svghmi|.dxf|.dwg> [--inspect] --mode body-color|stroke-color|state-fill|state-stroke|fill-level");
        stdout.WriteLine("       [--target all|layer:<id>|fill:<#hex>|stroke:<#hex>|id:<id>] [--param <name>] [--color <#hex>]");
        stdout.WriteLine("       [--state-map standard|bitmask|<map.json>] [--badges] [--theme <id>] --out <file.svghmi>");
        stdout.WriteLine("  vault init <dir> [--name <name>] [--theme isa101] [--no-seed]");
        stdout.WriteLine("  vault list <dir> [--search <q>] [--category <cat>] [--json]");
        stdout.WriteLine("  vault import <dir> <file.svg|.svghmi|.dxf|.dwg> [--id <id>] [--category <cat>] [--widget]");
        stdout.WriteLine("  build <vault-dir> [--pack <pack-id|pack.json>]");
        stdout.WriteLine("        [--target wincc-unified|wincc-rtprof|wincc-rtprof-legacy|wincc-classic|wincc-oa|citect|ignition]");
        stdout.WriteLine("        [--theme <id|path>] [--state-map standard|bitmask|<map.json>] [--citect-mode chroma|matte] [--size 128] --out <dir>");
    }
}

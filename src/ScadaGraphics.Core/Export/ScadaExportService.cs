using System.Text;
using System.Text.Json;
using ScadaGraphics.Core.Export.Citect;
using ScadaGraphics.Core.Export.Emf;
using ScadaGraphics.Core.Export.WinCcOa;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using ScadaGraphics.Core.Vault;

namespace ScadaGraphics.Core.Export;

public enum ScadaTarget
{
    WinCcUnified,
    WinCcRtProfV20,
    WinCcRtProfLegacy,
    WinCcClassic,
    WinCcOa,
    CitectClassic,
    IgnitionWeb
}

public enum CitectBmpMode
{
    /// <summary>
    /// Non-anti-aliased binary alpha cutoff with exact chroma-key background (e.g. #FF00FF),
    /// eliminating transparent PNG fringe/halo artifacts in Classic Citect 7.10/7.50/2016 Graphics Builder.
    /// </summary>
    ChromaKeyNonAa,

    /// <summary>
    /// Anti-aliased artwork pre-composited onto the target SCADA screen matte background color (e.g. #C0C0C0).
    /// </summary>
    MatteBackground
}

public interface IRasterExportBackend
{
    byte[] RenderPng(string standardSvgXml, int width, int height, HmiColor? background = null, int scale = 1);
    byte[] RenderCitectBmp(string standardSvgXml, int width, int height, CitectBmpMode mode, HmiColor chromaOrMatteColor, byte alphaThreshold = 128);
}

public sealed record GraphicListEntry(
    string SymbolId,
    string DisplayName,
    int StateValue,
    string StateName,
    int RotationDeg,
    string RelativeFilePath);

public sealed record ScadaExportReport(
    ScadaTarget Target,
    string OutputDirectory,
    int SymbolCount,
    IReadOnlyList<string> FilesWritten,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Exports vault symbols or project packs to target-specific SCADA folder layouts,
/// complete with WinCC <c>.svghmi</c> widgets, Graphic List mapping tables (<c>CSV</c>/<c>JSON</c>/<c>MD</c>),
/// pure-C# vector <c>.emf</c>, HiDPI <c>.png</c>, and Classic Citect halo-free <c>.bmp</c> + import script.
/// </summary>
public static class ScadaExportService
{
    public static ScadaExportReport ExportPack(
        SymbolVault vault,
        ProjectExportPack pack,
        string outputDirectory,
        IRasterExportBackend? rasterBackend = null,
        ScadaTheme? themeOverride = null)
    {
        ScadaTheme theme = themeOverride ?? ResolveTheme(vault, pack.ThemeId);
        List<VaultSymbolEntry> symbols = pack.SymbolIds.Count > 0
            ? pack.SymbolIds
                .Select(id => vault.Symbols.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                .Where(s => s is not null)
                .Cast<VaultSymbolEntry>()
                .ToList()
            : vault.Symbols.ToList();

        return ExportSymbols(vault, symbols, pack, theme, outputDirectory, rasterBackend);
    }

    public static ScadaExportReport ExportSymbols(
        SymbolVault vault,
        IReadOnlyList<VaultSymbolEntry> symbols,
        ProjectExportPack pack,
        ScadaTheme theme,
        string outputDirectory,
        IRasterExportBackend? rasterBackend = null)
    {
        string outDir = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(outDir);

        var filesWritten = new List<string>();
        var warnings = new List<string>();
        var graphicListEntries = new List<GraphicListEntry>();

        HmiColor chromaColor = HmiColor.TryParse(pack.ChromaKeyHex, out HmiColor ck) ? ck : HmiColor.FromRgb(255, 0, 255);
        HmiColor matteColor = HmiColor.TryParse(pack.MatteBackgroundHex, out HmiColor mc) ? mc : HmiColor.FromRgb(192, 192, 192);

        List<EquipmentState> states = pack.States.Count > 0 ? pack.States : [.. EquipmentStateInfo.AllStates];
        List<int> rotations = pack.Rotations.Count > 0 ? pack.Rotations : [0];
        int size = Math.Clamp(pack.RasterSize, 16, 1024);
        int scale = Math.Clamp(pack.RasterScale, 1, 4);

        foreach (VaultSymbolEntry sym in symbols)
        {
            string svghmiXml = SymbolVaultService.ResolveSymbolXml(vault, sym, theme, pack.DtdVersion);
            string categoryFolder = SanitizePathSegment(sym.Category);

            // Lint check for WinCC dynamic targets
            if (pack.Target is ScadaTarget.WinCcUnified or ScadaTarget.WinCcRtProfV20 or ScadaTarget.WinCcClassic)
            {
                LintReport lint = SvgHmiLinter.Lint(svghmiXml, requireWidgetHeader: false);
                foreach (LintDiagnostic d in lint.Diagnostics.Where(x => x.Severity == LintSeverity.Error ||
                    (pack.Target == ScadaTarget.WinCcRtProfV20 && x.RuleId == "SVGHMI-RTPROF-001")))
                {
                    warnings.Add($"[{sym.Id}] {d.RuleId} ({d.Severity}): {d.Message}");
                }
            }

            switch (pack.Target)
            {
                case ScadaTarget.WinCcUnified:
                {
                    string widgetPath = Path.Combine(outDir, "UserFiles", "SvgControls", categoryFolder, $"{sym.Id}.svghmi");
                    WriteText(widgetPath, svghmiXml, outDir, filesWritten);

                    string defaultSvg = RtpuSvgSimulator.EvaluateToStandardSvg(svghmiXml);
                    string previewSvgPath = Path.Combine(outDir, "Previews", categoryFolder, $"{sym.Id}.svg");
                    WriteText(previewSvgPath, defaultSvg, outDir, filesWritten);

                    if (rasterBackend is not null)
                    {
                        byte[] png = rasterBackend.RenderPng(defaultSvg, size, size, background: null, scale: scale);
                        string pngPath = Path.Combine(outDir, "Previews", categoryFolder, $"{sym.Id}.png");
                        WriteBytes(pngPath, png, outDir, filesWritten);
                    }
                    break;
                }

                case ScadaTarget.WinCcRtProfV20:
                {
                    string widgetPath = Path.Combine(outDir, "DynamicWidgets", categoryFolder, $"{sym.Id}.svghmi");
                    WriteText(widgetPath, svghmiXml, outDir, filesWritten);

                    ExportStateRotationMatrix(
                        sym, svghmiXml, states, rotations,
                        Path.Combine(outDir, "FaceplateGraphics", categoryFolder, sym.Id),
                        outDir, emitSvg: true, emitEmf: true, emitPng: rasterBackend is not null, emitCitectBmp: false,
                        size, scale, pack.CitectBmpMode, chromaColor, matteColor,
                        rasterBackend, filesWritten, graphicListEntries);
                    break;
                }

                case ScadaTarget.WinCcRtProfLegacy:
                {
                    ExportStateRotationMatrix(
                        sym, svghmiXml, states, rotations,
                        Path.Combine(outDir, "MyGraphics", categoryFolder, sym.Id),
                        outDir, emitSvg: true, emitEmf: true, emitPng: rasterBackend is not null, emitCitectBmp: false,
                        size, scale, pack.CitectBmpMode, chromaColor, matteColor,
                        rasterBackend, filesWritten, graphicListEntries);
                    break;
                }

                case ScadaTarget.WinCcClassic:
                {
                    string widgetPath = Path.Combine(outDir, "GraCS", "SVGLibrary", categoryFolder, $"{sym.Id}.svghmi");
                    WriteText(widgetPath, svghmiXml, outDir, filesWritten);

                    ExportStateRotationMatrix(
                        sym, svghmiXml, states, rotations,
                        Path.Combine(outDir, "GraCS", "Symbols", categoryFolder, sym.Id),
                        outDir, emitSvg: true, emitEmf: true, emitPng: rasterBackend is not null, emitCitectBmp: false,
                        size, scale, pack.CitectBmpMode, chromaColor, matteColor,
                        rasterBackend, filesWritten, graphicListEntries);
                    break;
                }

                case ScadaTarget.WinCcOa:
                {
                    WinCcOaPanelExportResult oa = WinCcOaPanelExporter.ExportPanel(svghmiXml, sym.DisplayName, theme);
                    string panelPath = Path.Combine(outDir, "panels", "objects", categoryFolder, $"{sym.Id}.xml");
                    WriteText(panelPath, oa.PanelXml, outDir, filesWritten);

                    string ctrlPath = Path.Combine(outDir, "scripts", "libs", categoryFolder, $"{sym.Id}_dpConnect.ctl");
                    WriteText(ctrlPath, oa.CtrlScript, outDir, filesWritten);

                    string svgPath = Path.Combine(outDir, "pictures", "svg", categoryFolder, $"{sym.Id}.svg");
                    WriteText(svgPath, oa.CleanSvg, outDir, filesWritten);

                    if (!string.IsNullOrWhiteSpace(oa.CompanionDpl))
                    {
                        string dplPath = Path.Combine(outDir, "dplist", categoryFolder, $"{sym.Id}.dpl");
                        WriteText(dplPath, oa.CompanionDpl, outDir, filesWritten);
                    }

                    if (oa.Shapes.Count == 0)
                        warnings.Add($"[{sym.Id}] WinCC OA export emitted 0 vector shapes.");
                    break;
                }

                case ScadaTarget.CitectClassic:
                {
                    CitectNativeVectorResult nativeVec = CitectNativeVectorExporter.Export(
                        svghmiXml,
                        sym.Id,
                        new CitectNativeVectorOptions { TargetSizePx = Math.Max(size, 240) });
                    string vecDir = Path.Combine(outDir, "CitectNativeVectors", categoryFolder);
                    WriteText(Path.Combine(vecDir, $"{sym.Id}_draw_citect.vbs"), nativeVec.VbScript, outDir, filesWritten);
                    WriteText(Path.Combine(vecDir, $"{sym.Id}_draw_citect.cmd"), nativeVec.LauncherCmd, outDir, filesWritten);
                    if (nativeVec.Shapes.Count == 0)
                        warnings.Add($"[{sym.Id}] Citect native vector export emitted 0 vector shapes.");

                    ExportStateRotationMatrix(
                        sym, svghmiXml, states, rotations,
                        Path.Combine(outDir, "CitectSymbols", categoryFolder, sym.Id),
                        outDir, emitSvg: false, emitEmf: true, emitPng: false, emitCitectBmp: rasterBackend is not null,
                        size, scale: 1, pack.CitectBmpMode, chromaColor, matteColor,
                        rasterBackend, filesWritten, graphicListEntries);
                    break;
                }

                case ScadaTarget.IgnitionWeb:
                {
                    string baseSvg = RtpuSvgSimulator.EvaluateToStandardSvg(svghmiXml);
                    string baseSvgPath = Path.Combine(outDir, "svg", categoryFolder, $"{sym.Id}.svg");
                    WriteText(baseSvgPath, baseSvg, outDir, filesWritten);

                    ExportStateRotationMatrix(
                        sym, svghmiXml, states, rotations,
                        Path.Combine(outDir, "svg", categoryFolder, sym.Id),
                        outDir, emitSvg: true, emitEmf: false, emitPng: false, emitCitectBmp: false,
                        size, scale: 1, pack.CitectBmpMode, chromaColor, matteColor,
                        rasterBackend: null, filesWritten, graphicListEntries);
                    break;
                }
            }
        }

        // Write Graphic List mapping tables (CSV, JSON, MD) when multi-state artifacts were produced
        if (graphicListEntries.Count > 0)
        {
            WriteGraphicListTables(outDir, pack, graphicListEntries, filesWritten);
        }

        // Write Citect IGraphicsBuilder2 automation helper script for Classic Citect target
        if (pack.Target == ScadaTarget.CitectClassic)
        {
            WriteCitectImportHelperScript(outDir, pack, graphicListEntries, filesWritten);
        }

        // Write WinCC OA deployment guide
        if (pack.Target == ScadaTarget.WinCcOa)
        {
            WriteWinCcOaDeployGuide(outDir, pack, symbols, filesWritten);
        }

        // Write top-level manifest.json
        var manifest = new
        {
            packId = pack.PackId,
            packName = pack.Name,
            target = pack.Target.ToString(),
            themeId = theme.Id,
            exportedUtc = DateTime.UtcNow,
            symbolCount = symbols.Count,
            fileCount = filesWritten.Count,
            warnings
        };
        WriteText(Path.Combine(outDir, "manifest.json"),
            JsonSerializer.Serialize(manifest, SymbolVault.JsonOptions), outDir, filesWritten);

        return new ScadaExportReport(pack.Target, outDir, symbols.Count, filesWritten, warnings);
    }

    private static void ExportStateRotationMatrix(
        VaultSymbolEntry sym,
        string svghmiXml,
        List<EquipmentState> states,
        List<int> rotations,
        string symbolOutDir,
        string rootOutDir,
        bool emitSvg,
        bool emitEmf,
        bool emitPng,
        bool emitCitectBmp,
        int size,
        int scale,
        CitectBmpMode citectMode,
        HmiColor chromaColor,
        HmiColor matteColor,
        IRasterExportBackend? rasterBackend,
        List<string> filesWritten,
        List<GraphicListEntry> graphicList)
    {
        foreach (int rot in rotations)
        {
            foreach (EquipmentState st in states)
            {
                var overrides = new Dictionary<string, RtpuValue>(StringComparer.Ordinal)
                {
                    ["State"] = RtpuValue.FromNumber((int)st),
                    ["Rotation"] = RtpuValue.FromNumber(rot)
                };

                string evalSvg = RtpuSvgSimulator.EvaluateToStandardSvg(svghmiXml, overrides);
                string stem = $"{sym.Id}_s{(int)st}_{EquipmentStateInfo.GetShortCode(st).ToLowerInvariant()}_r{rot}";
                string primaryRel = string.Empty;

                if (emitSvg)
                {
                    string p = Path.Combine(symbolOutDir, $"{stem}.svg");
                    WriteText(p, evalSvg, rootOutDir, filesWritten);
                    if (string.IsNullOrEmpty(primaryRel)) primaryRel = Path.GetRelativePath(rootOutDir, p).Replace('\\', '/');
                }

                if (emitEmf)
                {
                    byte[] emf = SvgToEmfConverter.Convert(evalSvg);
                    string p = Path.Combine(symbolOutDir, $"{stem}.emf");
                    WriteBytes(p, emf, rootOutDir, filesWritten);
                    if (string.IsNullOrEmpty(primaryRel)) primaryRel = Path.GetRelativePath(rootOutDir, p).Replace('\\', '/');
                }

                if (emitPng && rasterBackend is not null)
                {
                    byte[] png = rasterBackend.RenderPng(evalSvg, size, size, background: null, scale: scale);
                    string p = Path.Combine(symbolOutDir, $"{stem}.png");
                    WriteBytes(p, png, rootOutDir, filesWritten);
                    if (string.IsNullOrEmpty(primaryRel)) primaryRel = Path.GetRelativePath(rootOutDir, p).Replace('\\', '/');
                }

                if (emitCitectBmp && rasterBackend is not null)
                {
                    HmiColor keyOrMatte = citectMode == CitectBmpMode.ChromaKeyNonAa ? chromaColor : matteColor;
                    byte[] bmp = rasterBackend.RenderCitectBmp(evalSvg, size, size, citectMode, keyOrMatte);
                    string p = Path.Combine(symbolOutDir, $"{stem}.bmp");
                    WriteBytes(p, bmp, rootOutDir, filesWritten);
                    primaryRel = Path.GetRelativePath(rootOutDir, p).Replace('\\', '/');
                }

                graphicList.Add(new GraphicListEntry(
                    sym.Id, sym.DisplayName, (int)st, EquipmentStateInfo.GetDisplayName(st), rot, primaryRel));
            }
        }
    }

    private static void WriteGraphicListTables(
        string outDir, ProjectExportPack pack, List<GraphicListEntry> entries, List<string> filesWritten)
    {
        // CSV
        var csv = new StringBuilder();
        csv.AppendLine("SymbolId,DisplayName,StateValue,StateName,RotationDeg,FilePath");
        foreach (GraphicListEntry e in entries)
        {
            csv.AppendLine($"{EscapeCsv(e.SymbolId)},{EscapeCsv(e.DisplayName)},{e.StateValue},{EscapeCsv(e.StateName)},{e.RotationDeg},{EscapeCsv(e.RelativeFilePath)}");
        }
        WriteText(Path.Combine(outDir, "graphic-lists.csv"), csv.ToString(), outDir, filesWritten);

        // JSON
        WriteText(Path.Combine(outDir, "graphic-lists.json"),
            JsonSerializer.Serialize(entries, SymbolVault.JsonOptions), outDir, filesWritten);

        // Markdown
        var md = new StringBuilder();
        md.AppendLine($"# SCADA Graphic List Mapping — {pack.Name}");
        md.AppendLine();
        md.AppendLine($"- **Target:** `{pack.Target}`");
        md.AppendLine($"- **Theme:** `{pack.ThemeId}`");
        md.AppendLine();
        md.AppendLine("| Symbol ID | State Value | State | Rotation | Asset File |");
        md.AppendLine("| :--- | ---: | :--- | ---: | :--- |");
        foreach (GraphicListEntry e in entries)
        {
            md.AppendLine($"| `{e.SymbolId}` | {e.StateValue} | {e.StateName} | {e.RotationDeg}° | `{e.RelativeFilePath}` |");
        }
        WriteText(Path.Combine(outDir, "graphic-lists.md"), md.ToString(), outDir, filesWritten);
    }

    private static void WriteCitectImportHelperScript(
        string outDir, ProjectExportPack pack, List<GraphicListEntry> entries, List<string> filesWritten)
    {
        var sb = new StringBuilder();
        sb.AppendLine("' ScadaGraphics.Studio — Classic Citect SCADA (7.10 / 7.50 / 2016) Graphics Builder Bitmap Symbol Import Helper");
        sb.AppendLine("' NOTE: For NATIVE EDITABLE Citect vector objects with Fill -> Color (On/off, Multi-state, Threshold) enabled,");
        sb.AppendLine("'       run CitectNativeVectors\\<Category>\\<symbol>_draw_citect.cmd instead!");
        sb.AppendLine("' Run via 32-bit C:\\Windows\\SysWOW64\\cscript.exe (Run as Administrator if Citect is elevated).");
        sb.AppendLine($"' Mode: {pack.CitectBmpMode} | ChromaKey: {pack.ChromaKeyHex} | Matte: {pack.MatteBackgroundHex}");
        sb.AppendLine("Option Explicit");
        sb.AppendLine("Dim gb, fso, baseDir, targetProject, targetLib");
        sb.AppendLine("Set fso = CreateObject(\"Scripting.FileSystemObject\")");
        sb.AppendLine("baseDir = fso.GetParentFolderName(WScript.ScriptFullName)");
        sb.AppendLine("targetProject = \"MyProject\" ' Update to your Citect project name");
        sb.AppendLine("targetLib = \"scada_studio\"   ' Target Citect symbol library name");
        sb.AppendLine("On Error Resume Next");
        sb.AppendLine("Set gb = GetObject(, \"GraphicsBuilder.Application\")");
        sb.AppendLine("If Err.Number <> 0 Or gb Is Nothing Then");
        sb.AppendLine("    Err.Clear");
        sb.AppendLine("    Set gb = CreateObject(\"GraphicsBuilder.Application\")");
        sb.AppendLine("End If");
        sb.AppendLine("On Error GoTo 0");
        sb.AppendLine("gb.Visible = True");
        sb.AppendLine();
        foreach (GraphicListEntry e in entries)
        {
            string symName = $"{e.SymbolId}_s{e.StateValue}_r{e.RotationDeg}".Replace('-', '_');
            string winRel = e.RelativeFilePath.Replace('/', '\\');
            sb.AppendLine($"' Import {symName} ({e.StateName}, {e.RotationDeg} deg) as Citect Symbol (PageType=2)");
            sb.AppendLine("gb.PageNewEx 2");
            sb.AppendLine($"gb.PageImport baseDir & \"\\{winRel}\"");
            sb.AppendLine($"gb.PageSaveAsEx targetProject, targetLib, \"{symName}\"");
            sb.AppendLine("gb.PageClose");
        }
        sb.AppendLine("WScript.Echo \"Imported \" & " + entries.Count + " & \" bitmap symbols into Citect library.\"");
        WriteText(Path.Combine(outDir, "import-citect.vbs"), sb.ToString(), outDir, filesWritten);
    }

    private static void WriteWinCcOaDeployGuide(
        string outDir, ProjectExportPack pack, IReadOnlyList<VaultSymbolEntry> symbols, List<string> filesWritten)
    {
        var md = new StringBuilder();
        md.AppendLine($"# SIMATIC WinCC OA Native Panel Deployment — {pack.Name}");
        md.AppendLine();
        md.AppendLine("Copy these folders directly into your WinCC OA project directory (`<ProjectDir>/`):");
        md.AppendLine("- `panels/objects/<Category>/<id>.xml` — Native editable WinCC OA XML panels (`RECTANGLE`, `ELLIPSE`, `POLYGON`, `LINE`, `PRIMITIVE_TEXT`) with a top transparent `HIT_AREA` overlay for clicks inside panel references.");
        md.AppendLine("- `scripts/libs/<Category>/<id>_dpConnect.ctl` — Ready-to-use CTRL `dpConnectUserData` + `setValue(..., \"backCol\", ...)` helper snippets.");
        md.AppendLine("- `dplist/<Category>/<id>.dpl` — Companion TAB-delimited V4 `TypeName` (DPT) templates.");
        md.AppendLine("- `pictures/svg/<Category>/<id>.svg` — Clean semantic-ID standard SVG assets.");
        md.AppendLine();
        md.AppendLine("## Dollar Parameters Supported by Exported Panels");
        md.AppendLine("- `$dpState` — Integer Datapoint Element (`0=Stopped`, `1=Running`, `2=Fault`, `3=Warning`, `4=Manual`, `5=Bypass`).");
        md.AppendLine("- `$backCol` / `$foreCol` — Direct WinCC OA color override for dynamic fill/stroke shapes (e.g. `{34,197,94}`).");
        md.AppendLine("- `$faceplate` / `$dp` — Optional faceplate panel path and base DP opened via `ChildPanelOnCentral` on click.");
        md.AppendLine("- `$dpCmd` — Optional boolean command DPE toggled on click (guarded with `dpElementType == DPEL_BOOL`).");
        md.AppendLine("- `$dpTrend` / `$trendPanel` — Optional trend DPE and custom trend panel override (defaults to `vision/graphicalFrame/trend.pnl`).");
        md.AppendLine();
        md.AppendLine($"Exported **{symbols.Count}** symbol panel(s).");
        WriteText(Path.Combine(outDir, "README-wincc-oa.md"), md.ToString(), outDir, filesWritten);
    }

    private static ScadaTheme ResolveTheme(SymbolVault vault, string themeId)
    {
        ScadaTheme? custom = vault.CustomThemes.FirstOrDefault(t => t.Id.Equals(themeId, StringComparison.OrdinalIgnoreCase));
        return custom ?? ScadaThemeRegistry.Resolve(themeId);
    }

    private static void WriteText(string fullPath, string content, string rootDir, List<string> written)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        written.Add(Path.GetRelativePath(rootDir, fullPath).Replace('\\', '/'));
    }

    private static void WriteBytes(string fullPath, byte[] bytes, string rootDir, List<string> written)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllBytes(fullPath, bytes);
        written.Add(Path.GetRelativePath(rootDir, fullPath).Replace('\\', '/'));
    }

    private static string SanitizePathSegment(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        return sb.Length == 0 ? "General" : sb.ToString();
    }

    private static string EscapeCsv(string s) =>
        s.Contains(',') || s.Contains('"') || s.Contains('\n') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
}

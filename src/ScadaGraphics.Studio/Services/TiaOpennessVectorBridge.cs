using System.Diagnostics;
using System.Text;
using ScadaGraphics.Core.Export.TiaPortal;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Studio.Services;

public sealed record TiaOpennessBridgeResult(
    bool Succeeded,
    string Summary,
    string OutputFolder,
    TiaOpennessScreenResult ScreenResult);

/// <summary>
/// Exports native WinCC vector Screen XML (<c>Polygon</c>/<c>Rectangle</c>/<c>Circle</c>/<c>Ellipse</c>/<c>Polyline</c>
/// + pre-configured <c>Animations -&gt; Display -&gt; Appearance</c>) and optionally runs the TIA Portal V20 Openness
/// PowerShell (.NET Framework 4.8) importer to push the screen directly into the running TIA Portal project.
/// </summary>
public static class TiaOpennessVectorBridge
{
    public static TiaOpennessScreenResult ExportToFolder(
        string sourceSvgOrSvgHmiXml,
        string symbolName,
        StateColorMap stateMap,
        string appearanceTagName,
        bool groupShapes,
        string outputDirectory)
    {
        string safeScreenName = TiaOpennessScreenExporter.SanitizeScreenName(symbolName);
        TiaOpennessScreenResult result = TiaOpennessScreenExporter.Export(
            sourceSvgOrSvgHmiXml,
            safeScreenName,
            new TiaOpennessScreenOptions
            {
                ScreenName = safeScreenName,
                TargetSizePx = 280,
                StateMap = stateMap,
                AppearanceTagName = appearanceTagName,
                AttachAppearanceAnimation = true,
                GroupShapes = groupShapes
            });

        Directory.CreateDirectory(outputDirectory);
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(Path.Combine(outputDirectory, $"{result.ScreenName}_screen.xml"), result.ScreenXml, utf8NoBom);
        File.WriteAllText(Path.Combine(outputDirectory, $"{result.ScreenName}_import_tia.ps1"), result.ImportScriptPs1, utf8NoBom);
        File.WriteAllText(Path.Combine(outputDirectory, $"{result.ScreenName}_import_tia.cmd"), result.LauncherCmd, utf8NoBom);
        File.WriteAllText(Path.Combine(outputDirectory, $"README-{result.ScreenName}-wincc-vectors.md"), result.UsageGuideMarkdown, utf8NoBom);
        return result;
    }

    public static async Task<TiaOpennessBridgeResult> SendLiveToRunningTiaAsync(
        string sourceSvgOrSvgHmiXml,
        string symbolName,
        StateColorMap stateMap,
        string appearanceTagName,
        bool groupShapes)
    {
        string safeName = TiaOpennessScreenExporter.SanitizeScreenName(symbolName);
        string stagingFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ScadaGraphics.Studio",
            "TiaOpennessVectors",
            safeName);

        TiaOpennessScreenResult result = ExportToFolder(
            sourceSvgOrSvgHmiXml,
            safeName,
            stateMap,
            appearanceTagName,
            groupShapes,
            stagingFolder);

        if (!OperatingSystem.IsWindows())
        {
            return new TiaOpennessBridgeResult(
                false,
                $"Saved TIA Openness XML ({result.TotalShapeCount} shapes) to {stagingFolder}. Live TIA Portal Openness import requires Windows.",
                stagingFolder,
                result);
        }

        string ps1Path = Path.Combine(stagingFolder, $"{result.ScreenName}_import_tia.ps1");
        string winPsExe = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        if (!File.Exists(winPsExe))
            winPsExe = "powershell.exe";

        var psi = new ProcessStartInfo
        {
            FileName = winPsExe,
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{ps1Path}\"",
            WorkingDirectory = stagingFolder,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using var proc = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try
        {
            await proc.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return new TiaOpennessBridgeResult(
                false,
                $"TIA Portal Openness import timed out (check if TIA Portal is waiting for Openness approval). XML saved at {stagingFolder}.",
                stagingFolder,
                result);
        }

        string outText = stdout.ToString().Trim();
        string errText = stderr.ToString().Trim();

        if (proc.ExitCode == 0 && outText.Contains("IMPORTED_OK|", StringComparison.Ordinal))
        {
            string line = outText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Last(l => l.StartsWith("IMPORTED_OK|", StringComparison.Ordinal));
            string[] parts = line.Split('|');
            string hmiName = parts.Length > 1 ? parts[1] : "ScadaGraphics_Staging_HMI";
            string folder = parts.Length > 2 ? parts[2] : "ScadaGraphics_Vectors";
            string scr = parts.Length > 3 ? parts[3] : result.ScreenName;

            return new TiaOpennessBridgeResult(
                true,
                $"Imported '{scr}' ({result.TotalShapeCount} native WinCC shapes, {result.AnimatedBodyShapeCount} with Appearance + Flashing) -> TIA Portal '{hmiName} -> Screens -> {folder}'. Open it, press Ctrl+A -> Ctrl+C, then Ctrl+V into your RT Prof Faceplate.",
                stagingFolder,
                result);
        }

        string reason = !string.IsNullOrWhiteSpace(errText) ? errText : outText;
        if (reason.Length > 260)
            reason = reason[..257] + "...";
        return new TiaOpennessBridgeResult(
            false,
            $"TIA Openness import failed ({reason}). XML + script saved at {stagingFolder}.",
            stagingFolder,
            result);
    }
}

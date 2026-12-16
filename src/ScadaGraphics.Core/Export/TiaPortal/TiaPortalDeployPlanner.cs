using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;

namespace ScadaGraphics.Core.Export.TiaPortal;

public sealed record TiaPortalInstallationInfo(
    int MajorVersion,
    string InstallRoot,
    string? RtProfLibraryRoot);

public sealed record RunningTiaPortalInfo(
    int ProcessId,
    string WindowTitle,
    string? ExecutablePath,
    string? PortalInstallRoot,
    int? MajorVersion,
    string? OpenProjectDirectory,
    nint MainWindowHandle = 0);

public sealed record TiaPortalDeployPlan(
    ScadaTarget EffectiveTarget,
    string SymbolFileName,
    string TargetFilePath,
    string ToolboxDisplayPath,
    bool RequiresElevation,
    string Summary,
    IReadOnlyList<string> Notes);

/// <summary>
/// Cross-platform deployment planner for Siemens TIA Portal dynamic SVG widgets (<c>.svghmi</c>).
/// Encodes the verified folder layouts for:
/// <list type="bullet">
///   <item><b>WinCC RT Professional V20+:</b> <c>&lt;PortalRoot&gt;\Data\Hmi\RTProfSvgHmiControls\IndustryGraphicLibrary\&lt;CustomCategory&gt;\*.svghmi</c>
///   (required by Portal V20.0 <c>SvgHmiView</c> &amp; <c>SVGHMIViewGenerator.CheckAndCopySVGLibraryToGracs</c>).</item>
///   <item><b>WinCC Unified (V16–V20+):</b> <c>&lt;ProjectRoot&gt;\UserFiles\SvgControls\&lt;Category&gt;\*.svghmi</c>.</item>
///   <item><b>WinCC Classic (V7.5 SP2 / V8.0):</b> <c>&lt;ProjectRoot&gt;\GraCS\SVGLibrary\&lt;Category&gt;\*.svghmi</c>.</item>
/// </list>
/// </summary>
public static partial class TiaPortalDeployPlanner
{
    public const string DefaultRtProfCustomCategory = "Custom";
    public const string RtProfRelativeLibraryRoot = @"Data\Hmi\RTProfSvgHmiControls\IndustryGraphicLibrary";

    /// <summary>
    /// Extracts the TIA Portal project root directory from a running TIA Portal main window title,
    /// e.g. <c>"Siemens  -  C:\projects\Plant\MyProj\MyProj"</c> -> <c>"C:\projects\Plant\MyProj"</c>.
    /// </summary>
    public static string? ExtractProjectDirectoryFromWindowTitle(
        string? windowTitle,
        Func<string, bool>? directoryExists = null)
    {
        if (string.IsNullOrWhiteSpace(windowTitle))
            return null;

        Match m = WindowsPathInTitleRegex().Match(windowTitle);
        if (!m.Success)
            return null;

        string raw = m.Value.Trim();

        // Strip trailing " - [ActiveEditor]" or unsaved "*" indicator if present
        int bracketIdx = raw.IndexOf(" - [", StringComparison.Ordinal);
        if (bracketIdx > 0)
            raw = raw[..bracketIdx].Trim();
        raw = raw.TrimEnd('*', ' ', '\t', '\\', '/');

        if (raw.Length < 3)
            return null;

        Func<string, bool> dirExists = directoryExists ?? Directory.Exists;
        if (dirExists(raw))
            return raw;

        // TIA Portal titles typically show "<ProjectDir>\<ProjectName>" (without the .ap20 extension)
        string? parent = GetParentPath(raw);
        if (!string.IsNullOrWhiteSpace(parent) && dirExists(parent))
            return parent;

        return null;
    }

    /// <summary>
    /// Resolves the Portal installation root (e.g. <c>C:\Program Files\Siemens\Automation\Portal V20</c>)
    /// and major version (e.g. <c>20</c>) from a running <c>Siemens.Automation.Portal.exe</c> path.
    /// </summary>
    public static (string? InstallRoot, int? MajorVersion) ExtractPortalInstallRootFromExecutable(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return (null, null);

        string normalized = executablePath.Trim().TrimEnd('\\', '/');
        string? binDir = GetParentPath(normalized);
        if (string.IsNullOrWhiteSpace(binDir))
            return (null, null);

        string binName = GetLastSegment(binDir);
        string? portalRoot = binName.Equals("Bin", StringComparison.OrdinalIgnoreCase)
            ? GetParentPath(binDir)
            : binDir;

        if (string.IsNullOrWhiteSpace(portalRoot))
            return (null, null);

        int? major = ParsePortalMajorVersion(GetLastSegment(portalRoot));
        return (portalRoot, major);
    }

    public static int? ParsePortalMajorVersion(string? folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName))
            return null;

        Match m = PortalVersionRegex().Match(folderName);
        return m.Success && int.TryParse(m.Groups[1].Value, out int v) ? v : null;
    }

    /// <summary>
    /// Discovers installed TIA Portal versions under <c>%ProgramFiles%\Siemens\Automation\Portal V*</c>
    /// ordered from newest major version to oldest.
    /// </summary>
    public static IReadOnlyList<TiaPortalInstallationInfo> DiscoverInstalledPortals(string? siemensAutomationRoot = null)
    {
        var results = new List<TiaPortalInstallationInfo>();
        string programFiles64 = Environment.GetEnvironmentVariable("ProgramW6432")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string root = !string.IsNullOrWhiteSpace(siemensAutomationRoot)
            ? siemensAutomationRoot
            : Path.Combine(programFiles64, "Siemens", "Automation");

        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return results;

        try
        {
            foreach (string dir in Directory.GetDirectories(root, "Portal V*"))
            {
                int? major = ParsePortalMajorVersion(Path.GetFileName(dir));
                if (major is null) continue;

                string rtProfLib = Path.Combine(dir, "Data", "Hmi", "RTProfSvgHmiControls", "IndustryGraphicLibrary");
                results.Add(new TiaPortalInstallationInfo(
                    major.Value,
                    dir,
                    Directory.Exists(rtProfLib) ? rtProfLib : null));
            }
        }
        catch
        {
            // Ignore inaccessible directories
        }

        return results
            .OrderByDescending(x => x.MajorVersion)
            .ToList();
    }

    /// <summary>
    /// Builds a deterministic deployment plan for sending a <c>.svghmi</c> widget to TIA Portal.
    /// Returns <c>null</c> with an actionable <paramref name="errorMessage"/> if no suitable TIA installation or open project can be resolved.
    /// </summary>
    public static TiaPortalDeployPlan? PlanDeploy(
        ScadaTarget selectedTarget,
        string symbolId,
        string? category,
        RunningTiaPortalInfo? runningTia,
        IReadOnlyList<TiaPortalInstallationInfo> installedPortals,
        out string? errorMessage,
        string? fallbackProjectDirectory = null,
        string rtProfCustomCategory = DefaultRtProfCustomCategory)
    {
        errorMessage = null;
        string safeStem = SanitizeTiaFileStem(symbolId);
        string fileName = $"{safeStem}.svghmi";
        string safeCategory = SanitizeTiaFileStem(string.IsNullOrWhiteSpace(category) ? "Custom" : category);
        string safeCustomCat = SanitizeTiaFileStem(string.IsNullOrWhiteSpace(rtProfCustomCategory) ? DefaultRtProfCustomCategory : rtProfCustomCategory);

        ScadaTarget effectiveTarget = ResolveEffectiveTiaTarget(selectedTarget, runningTia, installedPortals);
        var notes = new List<string>();
        if (effectiveTarget != selectedTarget)
        {
            notes.Add($"Selected target '{selectedTarget}' is not a TIA .svghmi target; deploying using '{effectiveTarget}'.");
        }

        switch (effectiveTarget)
        {
            case ScadaTarget.WinCcRtProfV20:
            {
                string? rtProfLibRoot = null;
                int? portalVer = null;

                if (!string.IsNullOrWhiteSpace(runningTia?.PortalInstallRoot))
                {
                    string candidate = CombinePathPreserveStyle(runningTia.PortalInstallRoot, RtProfRelativeLibraryRoot);
                    if (Directory.Exists(candidate) || installedPortals.Any(p =>
                        string.Equals(p.InstallRoot, runningTia.PortalInstallRoot, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(p.RtProfLibraryRoot)))
                    {
                        rtProfLibRoot = candidate;
                        portalVer = runningTia.MajorVersion;
                    }
                }

                if (rtProfLibRoot is null)
                {
                    TiaPortalInstallationInfo? best = installedPortals.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.RtProfLibraryRoot));
                    if (best is not null)
                    {
                        rtProfLibRoot = best.RtProfLibraryRoot;
                        portalVer = best.MajorVersion;
                    }
                }

                if (string.IsNullOrWhiteSpace(rtProfLibRoot))
                {
                    errorMessage = "TIA Portal V20+ with WinCC RT Professional (Data\\Hmi\\RTProfSvgHmiControls\\IndustryGraphicLibrary) was not found. Switch SCADA Target to WinCC Unified or install WinCC RT Professional V20.";
                    return null;
                }

                string targetPath = CombinePathPreserveStyle(rtProfLibRoot, $"{safeCustomCat}\\{fileName}");
                bool needsElevation = LooksLikeProtectedSystemPath(targetPath);
                string verLabel = portalVer.HasValue ? $"V{portalVer.Value}" : "V20+";

                notes.Add($"WinCC RT Professional {verLabel} requires custom .svghmi widgets under Data\\Hmi\\RTProfSvgHmiControls\\IndustryGraphicLibrary\\<Category>\\ so Screen Editor preview and Runtime GraCS compilation both resolve them.");
                notes.Add("When compiling, WinCC RT Professional copies this widget into Runtime GraCS automatically.");

                return new TiaPortalDeployPlan(
                    EffectiveTarget: ScadaTarget.WinCcRtProfV20,
                    SymbolFileName: fileName,
                    TargetFilePath: targetPath,
                    ToolboxDisplayPath: $"Dynamic Widgets -> IndustryGraphicLibrary -> {safeCustomCat} -> {safeStem}",
                    RequiresElevation: needsElevation,
                    Summary: $"TIA Portal {verLabel} WinCC RT Professional ({safeCustomCat}\\{fileName})",
                    Notes: notes);
            }

            case ScadaTarget.WinCcUnified:
            {
                string? projectDir = !string.IsNullOrWhiteSpace(runningTia?.OpenProjectDirectory)
                    ? runningTia.OpenProjectDirectory
                    : fallbackProjectDirectory;

                if (string.IsNullOrWhiteSpace(projectDir))
                {
                    errorMessage = "No open TIA Portal project was detected for WinCC Unified. Open your project in TIA Portal first, or use 'Export Symbol' to select your project folder.";
                    return null;
                }

                string targetPath = CombinePathPreserveStyle(projectDir, $"UserFiles\\SvgControls\\{safeCategory}\\{fileName}");
                notes.Add("WinCC Unified loads project-scoped dynamic widgets directly from <Project>\\UserFiles\\SvgControls\\ without Administrator rights.");

                return new TiaPortalDeployPlan(
                    EffectiveTarget: ScadaTarget.WinCcUnified,
                    SymbolFileName: fileName,
                    TargetFilePath: targetPath,
                    ToolboxDisplayPath: $"Dynamic Widgets -> Project graphics -> {safeCategory} -> {safeStem}",
                    RequiresElevation: LooksLikeProtectedSystemPath(targetPath),
                    Summary: $"TIA Portal WinCC Unified Project (UserFiles\\SvgControls\\{safeCategory}\\{fileName})",
                    Notes: notes);
            }

            case ScadaTarget.WinCcClassic:
            {
                string? projectDir = !string.IsNullOrWhiteSpace(runningTia?.OpenProjectDirectory)
                    ? runningTia.OpenProjectDirectory
                    : fallbackProjectDirectory;

                if (string.IsNullOrWhiteSpace(projectDir))
                {
                    errorMessage = "No WinCC Classic project folder was detected. Use 'Export Symbol' to select your WinCC Classic project folder.";
                    return null;
                }

                string targetPath = CombinePathPreserveStyle(projectDir, $"GraCS\\SVGLibrary\\{safeCategory}\\{fileName}");
                notes.Add("WinCC Classic V7.5 SP2 / V8.0 loads dynamic SVG widgets from <Project>\\GraCS\\SVGLibrary\\.");

                return new TiaPortalDeployPlan(
                    EffectiveTarget: ScadaTarget.WinCcClassic,
                    SymbolFileName: fileName,
                    TargetFilePath: targetPath,
                    ToolboxDisplayPath: $"Dynamic SVG Library -> {safeCategory} -> {safeStem}",
                    RequiresElevation: LooksLikeProtectedSystemPath(targetPath),
                    Summary: $"WinCC Classic (GraCS\\SVGLibrary\\{safeCategory}\\{fileName})",
                    Notes: notes);
            }

            default:
                errorMessage = $"Unsupported TIA Portal target: {effectiveTarget}";
                return null;
        }
    }

    /// <summary>
    /// Ensures the provided SVG/SVGHMI XML has a valid Siemens <c>&lt;hmi:self type="widget"&gt;</c> header
    /// and passes TIA Portal V20 <c>svghmi.xsd</c> checks cleanly before installing into TIA Portal.
    /// </summary>
    public static (string ReadyXml, LintReport Lint, bool WasAutoSanitized) PrepareSvgHmiForTiaPortal(
        string svgOrSvgHmiXml,
        string symbolId,
        SvgHmiDtdVersion dtdVersion = SvgHmiDtdVersion.Svg14)
    {
        string safeStem = SanitizeTiaFileStem(symbolId);
        LintReport initial = SvgHmiLinter.Lint(svgOrSvgHmiXml, requireWidgetHeader: true);

        string xml = svgOrSvgHmiXml;
        bool sanitized = false;
        if (!initial.IsValid)
        {
            SanitizeResult res = SvgHmiSanitizer.Sanitize(
                svgOrSvgHmiXml,
                wrapAsWidget: true,
                widgetName: safeStem,
                dtdVersion: dtdVersion);
            xml = res.SanitizedXml;
            sanitized = true;
        }

        // Ensure displayName and name are non-empty so TIA Portal's SvgFileContentParser registers the widget cleanly
        try
        {
            XDocument doc = RtpuSvgSimulator.ParseXmlSafely(xml);
            XElement? selfEl = doc.Root?.Element(SvgHmiNamespaces.Hmi + "self");
            if (selfEl is not null)
            {
                bool changed = false;
                string? displayName = selfEl.Attribute("displayName")?.Value;
                if (string.IsNullOrWhiteSpace(displayName) || displayName.Equals("widget", StringComparison.OrdinalIgnoreCase))
                {
                    selfEl.SetAttributeValue("displayName", safeStem);
                    changed = true;
                }

                string? name = selfEl.Attribute("name")?.Value;
                if (string.IsNullOrWhiteSpace(name) || name.Equals("widget", StringComparison.OrdinalIgnoreCase))
                {
                    selfEl.SetAttributeValue("name", $"custom.{safeStem}");
                    changed = true;
                }

                if (changed)
                {
                    xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + doc.ToString(SaveOptions.None);
                    sanitized = true;
                }
            }
        }
        catch
        {
            // Keep existing xml; lint report below will surface parse issues
        }

        LintReport finalLint = SvgHmiLinter.Lint(xml, requireWidgetHeader: true);
        return (xml, finalLint, sanitized);
    }

    /// <summary>
    /// Generates a UTF-8 safe Windows batch script used by the UAC-elevated deploy helper to install
    /// a staged <c>.svghmi</c> file into a protected directory such as <c>C:\Program Files\Siemens\...</c>.
    /// </summary>
    public static string BuildElevatedCopyScript(string sourceTempPath, string destinationFilePath, string logPath)
    {
        string dstDir = GetParentPath(destinationFilePath) ?? ".";
        string srcEsc = EscapeBatchPath(sourceTempPath);
        string dstDirEsc = EscapeBatchPath(dstDir);
        string dstEsc = EscapeBatchPath(destinationFilePath);
        string logEsc = EscapeBatchPath(logPath);

        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        sb.AppendLine($"if not exist \"{dstDirEsc}\" mkdir \"{dstDirEsc}\"");
        sb.AppendLine($"copy /y \"{srcEsc}\" \"{dstEsc}\" > \"{logEsc}\" 2>&1");
        sb.AppendLine("if errorlevel 1 exit /b 1");
        sb.AppendLine($"if not exist \"{dstEsc}\" (");
        sb.AppendLine($"  echo ERROR: Destination file missing after copy. >> \"{logEsc}\"");
        sb.AppendLine("  exit /b 2");
        sb.AppendLine(")");
        sb.AppendLine($"echo OK: Installed to \"{dstEsc}\" >> \"{logEsc}\"");
        sb.AppendLine("exit /b 0");
        return sb.ToString();
    }

    /// <summary>
    /// Generates a standalone installer batch script included in offline <see cref="ScadaTarget.WinCcRtProfV20"/> exports
    /// so engineers can copy exported <c>DynamicWidgets\**\*.svghmi</c> files into TIA Portal V20+ with one click.
    /// </summary>
    public static string BuildRtProfV20BatchInstallScript(string customCategory = DefaultRtProfCustomCategory)
    {
        string safeCat = SanitizeTiaFileStem(customCategory);
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("setlocal EnableDelayedExpansion");
        sb.AppendLine("chcp 65001 >nul");
        sb.AppendLine("echo ScadaGraphics.Studio - WinCC RT Professional V20+ Dynamic SVG Installer");
        sb.AppendLine("set \"PORTAL_LIB=\"");
        sb.AppendLine("for %%V in (V22 V21 V20) do (");
        sb.AppendLine("  if not defined PORTAL_LIB if exist \"%ProgramFiles%\\Siemens\\Automation\\Portal %%V\\Data\\Hmi\\RTProfSvgHmiControls\\IndustryGraphicLibrary\" (");
        sb.AppendLine("    set \"PORTAL_LIB=%ProgramFiles%\\Siemens\\Automation\\Portal %%V\\Data\\Hmi\\RTProfSvgHmiControls\\IndustryGraphicLibrary\"");
        sb.AppendLine("  )");
        sb.AppendLine(")");
        sb.AppendLine("if not defined PORTAL_LIB (");
        sb.AppendLine("  echo ERROR: Could not find TIA Portal V20+ RTProfSvgHmiControls\\IndustryGraphicLibrary under %ProgramFiles%\\Siemens\\Automation.");
        sb.AppendLine("  pause");
        sb.AppendLine("  exit /b 1");
        sb.AppendLine(")");
        sb.AppendLine($"set \"DEST=!PORTAL_LIB!\\{safeCat}\"");
        sb.AppendLine("if not exist \"!DEST!\" mkdir \"!DEST!\"");
        sb.AppendLine("if errorlevel 1 (");
        sb.AppendLine("  echo ERROR: Administrator privileges are required. Right-click this script and choose 'Run as administrator'.");
        sb.AppendLine("  pause");
        sb.AppendLine("  exit /b 2");
        sb.AppendLine(")");
        sb.AppendLine("set \"COUNT=0\"");
        sb.AppendLine("for /r \"%~dp0DynamicWidgets\" %%F in (*.svghmi) do (");
        sb.AppendLine("  copy /y \"%%~fF\" \"!DEST!\\%%~nxF\" >nul");
        sb.AppendLine("  if not errorlevel 1 set /a COUNT+=1");
        sb.AppendLine(")");
        sb.AppendLine("echo Installed !COUNT! .svghmi widget(s) to: !DEST!");
        sb.AppendLine($"echo In TIA Portal: open a WinCC RT Professional screen, click Refresh in Toolbox -^> Dynamic Widgets, then drag from IndustryGraphicLibrary -^> {safeCat}.");
        sb.AppendLine("pause");
        return sb.ToString();
    }

    public static string SanitizeTiaFileStem(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "scada_widget";

        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw.Trim())
        {
            char mapped = ch switch
            {
                'ç' => 'c', 'Ç' => 'C',
                'ğ' => 'g', 'Ğ' => 'G',
                'ı' => 'i', 'İ' => 'I',
                'ö' => 'o', 'Ö' => 'O',
                'ş' => 's', 'Ş' => 'S',
                'ü' => 'u', 'Ü' => 'U',
                _ => ch
            };

            if ((mapped >= 'a' && mapped <= 'z') ||
                (mapped >= 'A' && mapped <= 'Z') ||
                (mapped >= '0' && mapped <= '9') ||
                mapped is '-' or '_')
            {
                sb.Append(mapped);
            }
            else if (sb.Length > 0 && sb[^1] != '_')
            {
                sb.Append('_');
            }
        }

        string stem = sb.ToString().Trim('_');
        return string.IsNullOrEmpty(stem) ? "scada_widget" : stem;
    }

    private static ScadaTarget ResolveEffectiveTiaTarget(
        ScadaTarget selectedTarget,
        RunningTiaPortalInfo? runningTia,
        IReadOnlyList<TiaPortalInstallationInfo> installedPortals)
    {
        if (selectedTarget is ScadaTarget.WinCcRtProfV20 or ScadaTarget.WinCcUnified or ScadaTarget.WinCcClassic)
            return selectedTarget;

        bool hasRtProf = installedPortals.Any(p => !string.IsNullOrWhiteSpace(p.RtProfLibraryRoot)) ||
                         (runningTia?.MajorVersion >= 20);
        if (hasRtProf)
            return ScadaTarget.WinCcRtProfV20;

        return ScadaTarget.WinCcUnified;
    }

    private static bool LooksLikeProtectedSystemPath(string path) =>
        path.Contains("Program Files", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("\\Windows\\", StringComparison.OrdinalIgnoreCase);

    private static string EscapeBatchPath(string path) => path.Replace("%", "%%", StringComparison.Ordinal);

    private static string CombinePathPreserveStyle(string basePath, string windowsRelativeSuffix)
    {
        bool useBackslash = basePath.Contains('\\') || (basePath.Length >= 2 && basePath[1] == ':');
        string sep = useBackslash ? "\\" : "/";
        string left = basePath.TrimEnd('\\', '/');
        string right = windowsRelativeSuffix.TrimStart('\\', '/');
        if (!useBackslash)
            right = right.Replace('\\', '/');
        else
            right = right.Replace('/', '\\');
        return $"{left}{sep}{right}";
    }

    private static string? GetParentPath(string path)
    {
        string trimmed = path.TrimEnd('\\', '/');
        int idx = trimmed.LastIndexOfAny(['\\', '/']);
        if (idx <= 0) return null;
        if (idx == 2 && trimmed[1] == ':') return trimmed[..3]; // e.g. C:\
        return trimmed[..idx];
    }

    private static string GetLastSegment(string path)
    {
        string trimmed = path.TrimEnd('\\', '/');
        int idx = trimmed.LastIndexOfAny(['\\', '/']);
        return idx >= 0 ? trimmed[(idx + 1)..] : trimmed;
    }

    [GeneratedRegex(@"(?:[A-Za-z]:\\|\\\\)[^<>""|\r\n]+", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsPathInTitleRegex();

    [GeneratedRegex(@"Portal\s+V(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PortalVersionRegex();
}

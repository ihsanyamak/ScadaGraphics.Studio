using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.Export.TiaPortal;

namespace ScadaGraphics.Studio.Services;

public sealed record TiaPortalDeployOutcome(
    bool Success,
    string Message,
    string? InstalledPath = null,
    string? ToolboxDisplayPath = null,
    bool UsedElevation = false,
    bool RefreshedDynamicWidgets = false,
    bool FocusedTiaWindow = false);

/// <summary>
/// Live Windows bridge between ScadaGraphics.Studio and an open Siemens TIA Portal window:
/// detects the running <c>Siemens.Automation.Portal.exe</c> process &amp; open project path,
/// installs <c>.svghmi</c> widgets into the exact target library (with automatic UAC elevation when
/// writing to <c>Program Files\Siemens\Automation\Portal V20\Data\Hmi\RTProfSvgHmiControls\IndustryGraphicLibrary\</c>),
/// focuses TIA Portal, and triggers the language-independent <c>UpdateDynamicSVGs</c> Refresh button via MSAA.
/// </summary>
public static class TiaPortalBridgeService
{
    private const uint ObjIdClient = 0xFFFFFFFCu;
    private const int SwRestore = 9;
    private const int RoleSystemPushButton = 43;

    public static RunningTiaPortalInfo? DetectRunningTiaPortal()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        return DetectRunningTiaPortalWindows();
    }

    public static TiaPortalDeployOutcome DeployWidget(
        string svgHmiXml,
        ScadaTarget selectedTarget,
        string symbolId,
        string? category,
        string rtProfCustomCategory = TiaPortalDeployPlanner.DefaultRtProfCustomCategory)
    {
        var (readyXml, lint, _) = TiaPortalDeployPlanner.PrepareSvgHmiForTiaPortal(svgHmiXml, symbolId);
        if (!lint.IsValid)
        {
            string firstErr = lint.Diagnostics.FirstOrDefault(d => d.Severity == Core.SvgHmi.LintSeverity.Error)?.Message
                ?? "Unknown SVGHMI validation error.";
            return new TiaPortalDeployOutcome(false, $"Cannot send to TIA Portal — SVGHMI validation failed: {firstErr}");
        }

        RunningTiaPortalInfo? running = DetectRunningTiaPortal();
        IReadOnlyList<TiaPortalInstallationInfo> installed = OperatingSystem.IsWindows()
            ? TiaPortalDeployPlanner.DiscoverInstalledPortals()
            : [];

        TiaPortalDeployPlan? plan = TiaPortalDeployPlanner.PlanDeploy(
            selectedTarget,
            symbolId,
            category,
            running,
            installed,
            out string? planError,
            fallbackProjectDirectory: null,
            rtProfCustomCategory: rtProfCustomCategory);

        if (plan is null)
            return new TiaPortalDeployOutcome(false, planError ?? "Unable to determine TIA Portal destination path.");

        if (!OperatingSystem.IsWindows())
            return new TiaPortalDeployOutcome(false, "Direct 'Send to TIA Portal' deployment is supported on Windows. Use 'Export Symbol' to generate the .svghmi file on this OS.");

        return ExecuteWindowsDeploy(readyXml, plan, running);
    }

    [SupportedOSPlatform("windows")]
    private static RunningTiaPortalInfo? DetectRunningTiaPortalWindows()
    {
        Process[] procs = Process.GetProcessesByName("Siemens.Automation.Portal");
        RunningTiaPortalInfo? fallbackWithoutWindow = null;

        try
        {
            foreach (Process p in procs)
            {
                try
                {
                    nint hwnd = p.MainWindowHandle;
                    string title = p.MainWindowTitle ?? string.Empty;
                    string? exePath = null;
                    try
                    {
                        exePath = p.MainModule?.FileName;
                    }
                    catch
                    {
                        // Access denied if TIA Portal is elevated while Studio is standard user
                    }

                    var (portalRoot, majorVer) = TiaPortalDeployPlanner.ExtractPortalInstallRootFromExecutable(exePath);
                    string? openProjectDir = TiaPortalDeployPlanner.ExtractProjectDirectoryFromWindowTitle(title);

                    var info = new RunningTiaPortalInfo(
                        p.Id,
                        title,
                        exePath,
                        portalRoot,
                        majorVer,
                        openProjectDir,
                        hwnd);

                    if (hwnd != 0 && !string.IsNullOrWhiteSpace(title))
                        return info;

                    fallbackWithoutWindow ??= info;
                }
                catch
                {
                    // Ignore transient process inspection failures
                }
            }
        }
        finally
        {
            foreach (Process p in procs)
                p.Dispose();
        }

        return fallbackWithoutWindow;
    }

    [SupportedOSPlatform("windows")]
    private static TiaPortalDeployOutcome ExecuteWindowsDeploy(
        string readyXml,
        TiaPortalDeployPlan plan,
        RunningTiaPortalInfo? running)
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        byte[] expectedBytes = utf8NoBom.GetBytes(readyXml);
        bool usedElevation = false;

        // 1. Try direct write first (works immediately for UserFiles\SvgControls or when Studio runs elevated)
        bool writtenDirect = false;
        try
        {
            string? targetDir = Path.GetDirectoryName(plan.TargetFilePath);
            if (!string.IsNullOrWhiteSpace(targetDir))
                Directory.CreateDirectory(targetDir);

            File.WriteAllBytes(plan.TargetFilePath, expectedBytes);
            writtenDirect = true;
        }
        catch (UnauthorizedAccessException)
        {
            writtenDirect = false;
        }
        catch (IOException) when (plan.RequiresElevation)
        {
            writtenDirect = false;
        }
        catch (Exception ex)
        {
            return new TiaPortalDeployOutcome(false, $"Failed to write '{plan.TargetFilePath}': {ex.Message}");
        }

        // 2. Fallback to clean UTF-8 UAC-elevated copy helper for Program Files\Siemens\...
        if (!writtenDirect)
        {
            usedElevation = true;
            var (copyOk, copyErr) = CopyWithElevation(expectedBytes, plan);
            if (!copyOk)
                return new TiaPortalDeployOutcome(false, copyErr);
        }

        // 3. Verify the installed file exists and matches expected byte length
        if (!File.Exists(plan.TargetFilePath) || new FileInfo(plan.TargetFilePath).Length != expectedBytes.Length)
        {
            return new TiaPortalDeployOutcome(
                false,
                $"File verification failed after install: '{plan.TargetFilePath}' was not updated.",
                plan.TargetFilePath,
                plan.ToolboxDisplayPath,
                usedElevation);
        }

        // 4. Focus the open TIA Portal window and trigger the exact Dynamic Widgets Refresh command
        bool focused = false;
        bool refreshed = false;
        if (running is not null && running.MainWindowHandle != 0)
        {
            focused = TryFocusWindow(running.MainWindowHandle);
            refreshed = TryRefreshDynamicWidgetsOnStaThread(running.MainWindowHandle);
        }

        string actionHint = refreshed
            ? $"Dynamic Widgets refreshed! Drag from {plan.ToolboxDisplayPath}."
            : running is not null
                ? $"Open an HMI screen in TIA Portal and click Refresh in Toolbox -> Dynamic Widgets ({plan.ToolboxDisplayPath})."
                : $"Open TIA Portal and drag from {plan.ToolboxDisplayPath}.";

        return new TiaPortalDeployOutcome(
            Success: true,
            Message: $"Sent '{plan.SymbolFileName}' to {plan.Summary}. {actionHint}",
            InstalledPath: plan.TargetFilePath,
            ToolboxDisplayPath: plan.ToolboxDisplayPath,
            UsedElevation: usedElevation,
            RefreshedDynamicWidgets: refreshed,
            FocusedTiaWindow: focused);
    }

    [SupportedOSPlatform("windows")]
    private static (bool Ok, string Error) CopyWithElevation(byte[] payload, TiaPortalDeployPlan plan)
    {
        try
        {
            string bridgeDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScadaGraphics.Studio",
                "TiaBridge");
            Directory.CreateDirectory(bridgeDir);

            string stagedSvg = Path.Combine(bridgeDir, plan.SymbolFileName);
            string helperCmd = Path.Combine(bridgeDir, "_tia_install_elevated.cmd");
            string logPath = Path.Combine(bridgeDir, "_tia_install_elevated.log");

            File.WriteAllBytes(stagedSvg, payload);
            if (File.Exists(logPath)) File.Delete(logPath);

            string script = TiaPortalDeployPlanner.BuildElevatedCopyScript(stagedSvg, plan.TargetFilePath, logPath);
            File.WriteAllText(helperCmd, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var psi = new ProcessStartInfo
            {
                FileName = helperCmd,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using Process? proc = Process.Start(psi);
            if (proc is null)
                return (false, "Could not launch elevated TIA Portal installer helper.");

            if (!proc.WaitForExit(25000))
                return (false, "Timed out waiting for elevated TIA Portal copy to finish.");

            if (proc.ExitCode != 0)
            {
                string log = File.Exists(logPath) ? File.ReadAllText(logPath).Trim() : $"exit code {proc.ExitCode}";
                return (false, $"Elevated copy to TIA Portal failed ({log}).");
            }

            return (true, string.Empty);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Administrator permission (UAC) was cancelled — .svghmi was not copied to Program Files.");
        }
        catch (Exception ex)
        {
            return (false, $"Elevated TIA Portal install error: {ex.Message}");
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool TryFocusWindow(nint hwnd)
    {
        try
        {
            if (IsIconic(hwnd))
                ShowWindow(hwnd, SwRestore);
            return SetForegroundWindow(hwnd);
        }
        catch
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool TryRefreshDynamicWidgetsOnStaThread(nint tiaMainHwnd)
    {
        bool result = false;
        var sta = new Thread(() =>
        {
            try
            {
                result = TryInvokeDynamicWidgetsRefresh(tiaMainHwnd);
            }
            catch
            {
                result = false;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.IsBackground = true;
        sta.Start();
        sta.Join(4000);
        return result;
    }

    /// <summary>
    /// Language-independently locates TIA Portal's Dynamic Widgets toolbar button whose MSAA name contains
    /// <c>UpdateDynamicSVGs</c> or <c>DynamicScreenItem_Refresh</c> and invokes its default Press action.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static bool TryInvokeDynamicWidgetsRefresh(nint tiaMainHwnd)
    {
        Guid iidAccessible = new("618736E0-3C3D-11CF-810C-00AA00389B71");
        bool invoked = false;

        EnumChildWindows(tiaMainHwnd, (hwnd, _) =>
        {
            if (invoked) return false;
            if (!IsWindowVisible(hwnd)) return true;
            if (!GetWindowRect(hwnd, out Win32Rect rect)) return true;

            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (height < 16 || height > 44 || width < 40)
                return true;

            if (AccessibleObjectFromWindow(hwnd, ObjIdClient, ref iidAccessible, out IAccessibleNative? acc) != 0 || acc is null)
                return true;

            if (TryFindAndPressRefreshButton(acc, depth: 0))
            {
                invoked = true;
                return false;
            }

            return true;
        }, 0);

        return invoked;
    }

    [SupportedOSPlatform("windows")]
    private static bool TryFindAndPressRefreshButton(IAccessibleNative acc, int depth)
    {
        if (depth > 3) return false;

        string? name = null;
        object? role = null;
        int childCount = 0;
        try { name = acc.get_accName(0); } catch { }
        try { role = acc.get_accRole(0); } catch { }
        try { childCount = acc.accChildCount; } catch { }

        if (IsDynamicWidgetsRefreshButton(name, role))
        {
            acc.accDoDefaultAction(0);
            return true;
        }

        if (childCount <= 0 || childCount > 32)
            return false;

        object[] children = new object[childCount];
        if (AccessibleChildren(acc, 0, childCount, children, out int obtained) != 0)
            return false;

        for (int i = 0; i < obtained; i++)
        {
            if (children[i] is IAccessibleNative sub)
            {
                if (TryFindAndPressRefreshButton(sub, depth + 1))
                    return true;
            }
            else if (children[i] is int childId)
            {
                string? cName = null;
                object? cRole = null;
                try { cName = acc.get_accName(childId); } catch { }
                try { cRole = acc.get_accRole(childId); } catch { }

                if (IsDynamicWidgetsRefreshButton(cName, cRole))
                {
                    acc.accDoDefaultAction(childId);
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsDynamicWidgetsRefreshButton(string? accName, object? role)
    {
        if (string.IsNullOrWhiteSpace(accName))
            return false;

        bool isRefreshCommand =
            accName.Contains("UpdateDynamicSVGs", StringComparison.OrdinalIgnoreCase) ||
            accName.Contains("DynamicScreenItem_Refresh", StringComparison.OrdinalIgnoreCase);

        if (!isRefreshCommand)
            return false;

        return role is null || (role is int r && r == RoleSystemPushButton);
    }

    private delegate bool EnumChildProc(nint hwnd, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [SupportedOSPlatform("windows")]
    private static extern bool EnumChildWindows(nint hWndParent, EnumChildProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    [SupportedOSPlatform("windows")]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    [SupportedOSPlatform("windows")]
    private static extern bool GetWindowRect(nint hWnd, out Win32Rect lpRect);

    [DllImport("user32.dll")]
    [SupportedOSPlatform("windows")]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    [SupportedOSPlatform("windows")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [SupportedOSPlatform("windows")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("oleacc.dll")]
    [SupportedOSPlatform("windows")]
    private static extern int AccessibleObjectFromWindow(
        nint hwnd,
        uint dwId,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IAccessibleNative? ppvObject);

    [DllImport("oleacc.dll")]
    [SupportedOSPlatform("windows")]
    private static extern int AccessibleChildren(
        [MarshalAs(UnmanagedType.Interface)] IAccessibleNative paccContainer,
        int iChildStart,
        int cChildren,
        [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.Struct)] object[] rgvarChildren,
        out int pcObtained);

    [ComImport]
    [Guid("618736E0-3C3D-11CF-810C-00AA00389B71")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IAccessibleNative
    {
        object accParent { get; }
        int accChildCount { get; }
        object get_accChild(object varChild);
        string get_accName(object varChild);
        string get_accValue(object varChild);
        string get_accDescription(object varChild);
        object get_accRole(object varChild);
        object get_accState(object varChild);
        string get_accHelp(object varChild);
        int get_accHelpTopic(out string pszHelpFile, object varChild);
        string get_accKeyboardShortcut(object varChild);
        object accFocus { get; }
        object accSelection { get; }
        string get_accDefaultAction(object varChild);
        void accSelect(int flagsSelect, object varChild);
        void accLocation(out int pxLeft, out int pyTop, out int pcxWidth, out int pcyHeight, object varChild);
        object accNavigate(int navDir, object varStart);
        object accHitTest(int xLeft, int yTop);
        void accDoDefaultAction(object varChild);
        void set_accName(object varChild, string szName);
        void set_accValue(object varChild, string szValue);
    }
}

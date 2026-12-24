using System.Runtime.InteropServices;

namespace Scout.Core;

/// <summary>Startup configuration reported for the Windows Search (<c>WSearch</c>) service.</summary>
public enum WindowsSearchStartMode
{
    Automatic,
    AutomaticDelayed,
    Manual,
    Disabled,
    NotInstalled,
    Unknown
}

/// <summary>Plan direction for opt-in Windows Search coexistence changes.</summary>
public enum WindowsSearchPlanKind
{
    Disable,
    Restore
}

/// <summary>Raw read-only snapshot produced by an <see cref="IWindowsSearchProbe"/>.</summary>
public sealed record WindowsSearchProbeSnapshot(
    bool ServiceInstalled,
    bool IsRunning,
    WindowsSearchStartMode StartMode,
    string? ProbeError = null);

/// <summary>Evaluated coexistence status of Windows Search (<c>WSearch</c>) alongside Scout.</summary>
public sealed record WindowsSearchStatus(
    bool ServiceInstalled,
    bool IsRunning,
    WindowsSearchStartMode StartMode,
    bool DuplicateIndexingRisk,
    bool CanOfferOptInDisable,
    string Detail);

/// <summary>Single explicit, auditable command step in a Windows Search coexistence plan.</summary>
public sealed record WindowsSearchCommand(
    string Executable,
    string Arguments,
    string Description)
{
    public string CommandLine => $"{Executable} {Arguments}";
}

/// <summary>
/// Declarative, auditable, and reversible opt-in plan for changing Windows Search (<c>WSearch</c>)
/// service configuration. Plans are never executed automatically by <see cref="WindowsSearchAdvisor"/>.
/// </summary>
public sealed record WindowsSearchActionPlan(
    WindowsSearchPlanKind Kind,
    string ServiceName,
    bool RequiresElevation,
    bool IsReversible,
    IReadOnlyList<WindowsSearchCommand> Commands,
    string Summary);

/// <summary>Read-only probe for inspecting the Windows Search (<c>WSearch</c>) service without elevation.</summary>
public interface IWindowsSearchProbe
{
    WindowsSearchProbeSnapshot Probe();
}

/// <summary>
/// Unprivileged read-only Windows probe for <c>WSearch</c>. Reads startup configuration from
/// <c>HKLM\SYSTEM\CurrentControlSet\Services\WSearch</c> and runtime state from the Service Control
/// Manager using read-only rights (<c>KEY_READ</c>, <c>SC_MANAGER_CONNECT</c>, <c>SERVICE_QUERY_STATUS</c>),
/// catching platform and access errors without throwing.
/// </summary>
public sealed class WindowsSearchServiceProbe : IWindowsSearchProbe
{
    public static WindowsSearchServiceProbe Instance { get; } = new();

    static readonly IntPtr HkeyLocalMachine = new(unchecked((int)0x80000002));
    const uint KeyRead = 0x20019;
    const uint RegDword = 4;
    const int ErrorSuccess = 0;
    const int ErrorFileNotFound = 2;
    const int ErrorServiceDoesNotExist = 1060;
    const uint ScManagerConnect = 0x0001;
    const uint ServiceQueryStatus = 0x0004;
    const uint ServiceRunning = 0x00000004;

    public WindowsSearchProbeSnapshot Probe()
    {
        if (!OperatingSystem.IsWindows())
            return new(false, false, WindowsSearchStartMode.NotInstalled);

        try
        {
            var (regFound, startMode, regError) = ReadRegistryStartMode();
            var (scmFound, isRunning, scmError) = ReadServiceRunningState();

            if (!regFound && !scmFound && regError is null && scmError is null)
                return new(false, false, WindowsSearchStartMode.NotInstalled);

            bool installed = regFound || scmFound;
            WindowsSearchStartMode effectiveMode = installed
                ? startMode
                : WindowsSearchStartMode.Unknown;

            string? combinedError = CombineErrors(regError, scmError);
            return new(installed, isRunning, effectiveMode, combinedError);
        }
        catch (Exception ex)
        {
            return new(false, false, WindowsSearchStartMode.Unknown, ex.Message);
        }
    }

    static (bool Found, WindowsSearchStartMode Mode, string? Error) ReadRegistryStartMode()
    {
        IntPtr key = IntPtr.Zero;
        try
        {
            int openResult = RegOpenKeyExW(
                HkeyLocalMachine,
                WindowsSearchAdvisor.ServiceRegistrySubKey,
                0,
                KeyRead,
                out key);

            if (openResult == ErrorFileNotFound)
                return (false, WindowsSearchStartMode.NotInstalled, null);

            if (openResult != ErrorSuccess || key == IntPtr.Zero)
                return (false, WindowsSearchStartMode.Unknown, $"Registry read failed (Win32 error {openResult}).");

            int? startValue = TryReadDword(key, "Start");
            int? delayedAutostart = TryReadDword(key, "DelayedAutostart");
            return (true, WindowsSearchAdvisor.MapRegistryStartMode(startValue, delayedAutostart), null);
        }
        catch (Exception ex)
        {
            return (false, WindowsSearchStartMode.Unknown, ex.Message);
        }
        finally
        {
            if (key != IntPtr.Zero)
                _ = RegCloseKey(key);
        }
    }

    static int? TryReadDword(IntPtr key, string valueName)
    {
        uint size = sizeof(uint);
        int result = RegQueryValueExW(key, valueName, IntPtr.Zero, out uint type, out uint data, ref size);
        return result == ErrorSuccess && type == RegDword ? unchecked((int)data) : null;
    }

    static (bool Found, bool IsRunning, string? Error) ReadServiceRunningState()
    {
        IntPtr scm = IntPtr.Zero;
        IntPtr service = IntPtr.Zero;
        try
        {
            scm = OpenSCManagerW(null, null, ScManagerConnect);
            if (scm == IntPtr.Zero)
                return (false, false, $"Service Control Manager connect failed (Win32 error {Marshal.GetLastWin32Error()}).");

            service = OpenServiceW(scm, WindowsSearchAdvisor.ServiceName, ServiceQueryStatus);
            if (service == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                return error == ErrorServiceDoesNotExist
                    ? (false, false, null)
                    : (false, false, $"Service query open failed (Win32 error {error}).");
            }

            if (!QueryServiceStatus(service, out ServiceStatus status))
                return (true, false, $"QueryServiceStatus failed (Win32 error {Marshal.GetLastWin32Error()}).");

            return (true, status.CurrentState == ServiceRunning, null);
        }
        catch (Exception ex)
        {
            return (false, false, ex.Message);
        }
        finally
        {
            if (service != IntPtr.Zero)
                _ = CloseServiceHandle(service);
            if (scm != IntPtr.Zero)
                _ = CloseServiceHandle(scm);
        }
    }

    static string? CombineErrors(string? first, string? second) =>
        (first, second) switch
        {
            (null, null) => null,
            (not null, null) => first,
            (null, not null) => second,
            _ => $"{first} {second}"
        };

    [StructLayout(LayoutKind.Sequential)]
    struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int RegOpenKeyExW(IntPtr hKey, string lpSubKey, uint ulOptions, uint samDesired, out IntPtr phkResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int RegQueryValueExW(IntPtr hKey, string lpValueName, IntPtr lpReserved, out uint lpType, out uint lpData, ref uint lpcbData);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern int RegCloseKey(IntPtr hKey);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool QueryServiceStatus(IntPtr hService, out ServiceStatus lpServiceStatus);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CloseServiceHandle(IntPtr hSCObject);
}

/// <summary>
/// Read-only advisor and declarative planner for coexisting with Windows Search (<c>WSearch</c>).
/// Never modifies system services or triggers UAC automatically; any change requires explicit user
/// opt-in using the auditable, reversible plans from <see cref="BuildDisablePlan"/> and
/// <see cref="BuildRestorePlan"/>.
/// </summary>
public sealed class WindowsSearchAdvisor
{
    public const string ServiceName = "WSearch";
    public const string ServiceRegistrySubKey = @"SYSTEM\CurrentControlSet\Services\WSearch";

    readonly IWindowsSearchProbe probe;

    public WindowsSearchAdvisor(IWindowsSearchProbe? probe = null)
    {
        this.probe = probe ?? WindowsSearchServiceProbe.Instance;
    }

    /// <summary>Performs a pure read-only inspection of <c>WSearch</c> without requiring elevation.</summary>
    public WindowsSearchStatus Inspect() => Evaluate(probe.Probe());

    /// <summary>Maps Windows service registry <c>Start</c> and <c>DelayedAutostart</c> DWORD values.</summary>
    public static WindowsSearchStartMode MapRegistryStartMode(int? startValue, int? delayedAutostart) =>
        startValue switch
        {
            2 => delayedAutostart is > 0 ? WindowsSearchStartMode.AutomaticDelayed : WindowsSearchStartMode.Automatic,
            3 => WindowsSearchStartMode.Manual,
            4 => WindowsSearchStartMode.Disabled,
            _ => WindowsSearchStartMode.Unknown
        };

    /// <summary>Evaluates a raw <see cref="WindowsSearchProbeSnapshot"/> into an actionable status.</summary>
    public static WindowsSearchStatus Evaluate(WindowsSearchProbeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!snapshot.ServiceInstalled || snapshot.StartMode == WindowsSearchStartMode.NotInstalled)
        {
            string detail = string.IsNullOrWhiteSpace(snapshot.ProbeError)
                ? "Windows Search (WSearch) is not installed; no duplicate indexing risk."
                : $"Windows Search (WSearch) is not installed ({snapshot.ProbeError}).";
            return new(
                ServiceInstalled: false,
                IsRunning: false,
                StartMode: WindowsSearchStartMode.NotInstalled,
                DuplicateIndexingRisk: false,
                CanOfferOptInDisable: false,
                Detail: detail);
        }

        bool autoStart = snapshot.StartMode is WindowsSearchStartMode.Automatic or WindowsSearchStartMode.AutomaticDelayed;
        bool duplicateRisk = snapshot.IsRunning || autoStart;
        bool canOfferOptInDisable = duplicateRisk;

        string stateSummary = (snapshot.IsRunning, snapshot.StartMode) switch
        {
            (true, WindowsSearchStartMode.Automatic) =>
                "Windows Search (WSearch) is running with Automatic startup; duplicate background indexing may compete with Scout.",
            (true, WindowsSearchStartMode.AutomaticDelayed) =>
                "Windows Search (WSearch) is running with Automatic (Delayed Start) startup; duplicate background indexing may compete with Scout.",
            (true, WindowsSearchStartMode.Manual) =>
                "Windows Search (WSearch) is currently running (Manual startup); duplicate background indexing may compete with Scout while active.",
            (true, WindowsSearchStartMode.Disabled) =>
                "Windows Search (WSearch) is Disabled but still running until stopped; duplicate background indexing may continue until it stops.",
            (true, _) =>
                "Windows Search (WSearch) is currently running; duplicate background indexing may compete with Scout.",
            (false, WindowsSearchStartMode.Automatic) =>
                "Windows Search (WSearch) is configured for Automatic startup; it will index alongside Scout when started.",
            (false, WindowsSearchStartMode.AutomaticDelayed) =>
                "Windows Search (WSearch) is configured for Automatic (Delayed Start) startup; it will index alongside Scout after boot.",
            (false, WindowsSearchStartMode.Manual) =>
                "Windows Search (WSearch) is stopped and set to Manual startup; no automatic duplicate indexing risk.",
            (false, WindowsSearchStartMode.Disabled) =>
                "Windows Search (WSearch) is disabled and stopped; no duplicate indexing risk.",
            _ =>
                "Windows Search (WSearch) status could not be fully determined; leaving system configuration unchanged."
        };

        string finalDetail = string.IsNullOrWhiteSpace(snapshot.ProbeError)
            ? stateSummary
            : $"{stateSummary} Probe note: {snapshot.ProbeError}";

        return new(
            ServiceInstalled: true,
            IsRunning: snapshot.IsRunning,
            StartMode: snapshot.StartMode,
            DuplicateIndexingRisk: duplicateRisk,
            CanOfferOptInDisable: canOfferOptInDisable,
            Detail: finalDetail);
    }

    /// <summary>
    /// Builds an explicit, auditable, reversible opt-in plan to disable and stop <c>WSearch</c>.
    /// Always marks <see cref="WindowsSearchActionPlan.RequiresElevation"/> as <see langword="true"/>.
    /// </summary>
    public static WindowsSearchActionPlan BuildDisablePlan() =>
        new(
            Kind: WindowsSearchPlanKind.Disable,
            ServiceName: ServiceName,
            RequiresElevation: true,
            IsReversible: true,
            Commands:
            [
                new WindowsSearchCommand(
                    "sc.exe",
                    $"config {ServiceName} start= disabled",
                    "Set Windows Search (WSearch) startup type to Disabled."),
                new WindowsSearchCommand(
                    "sc.exe",
                    $"stop {ServiceName}",
                    "Stop the running Windows Search (WSearch) service.")
            ],
            Summary: "Opt-in plan to disable Windows Search (WSearch) to prevent duplicate background indexing alongside Scout. Requires explicit administrator confirmation and can be reversed with BuildRestorePlan().");

    /// <summary>
    /// Builds an explicit, auditable, reversible opt-in plan to restore <c>WSearch</c> to its
    /// standard Windows configuration (<c>delayed-auto</c>) and start the service.
    /// Always marks <see cref="WindowsSearchActionPlan.RequiresElevation"/> as <see langword="true"/>.
    /// </summary>
    public static WindowsSearchActionPlan BuildRestorePlan() =>
        new(
            Kind: WindowsSearchPlanKind.Restore,
            ServiceName: ServiceName,
            RequiresElevation: true,
            IsReversible: true,
            Commands:
            [
                new WindowsSearchCommand(
                    "sc.exe",
                    $"config {ServiceName} start= delayed-auto",
                    "Restore Windows Search (WSearch) startup type to Automatic (Delayed Start)."),
                new WindowsSearchCommand(
                    "sc.exe",
                    $"start {ServiceName}",
                    "Start the Windows Search (WSearch) service.")
            ],
            Summary: "Opt-in plan to restore Windows Search (WSearch) to Automatic (Delayed Start) and start the service. Requires explicit administrator confirmation.");
}

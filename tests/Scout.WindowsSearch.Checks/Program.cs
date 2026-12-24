using Scout.Core;

int passed = 0;

void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException($"Check failed: {message}");
    passed++;
}

// 1. Evaluate all WindowsSearchStartMode states (running and stopped).
{
    var autoRunning = WindowsSearchAdvisor.Evaluate(new(true, true, WindowsSearchStartMode.Automatic));
    Check(autoRunning.ServiceInstalled, "Automatic running: ServiceInstalled");
    Check(autoRunning.IsRunning, "Automatic running: IsRunning");
    Check(autoRunning.StartMode == WindowsSearchStartMode.Automatic, "Automatic running: StartMode");
    Check(autoRunning.DuplicateIndexingRisk, "Automatic running: DuplicateIndexingRisk");
    Check(autoRunning.CanOfferOptInDisable, "Automatic running: CanOfferOptInDisable");
    Check(!string.IsNullOrWhiteSpace(autoRunning.Detail), "Automatic running: Detail");

    var autoStopped = WindowsSearchAdvisor.Evaluate(new(true, false, WindowsSearchStartMode.Automatic));
    Check(autoStopped.DuplicateIndexingRisk, "Automatic stopped: DuplicateIndexingRisk");
    Check(autoStopped.CanOfferOptInDisable, "Automatic stopped: CanOfferOptInDisable");

    var delayedRunning = WindowsSearchAdvisor.Evaluate(new(true, true, WindowsSearchStartMode.AutomaticDelayed));
    Check(delayedRunning.StartMode == WindowsSearchStartMode.AutomaticDelayed, "AutomaticDelayed running: StartMode");
    Check(delayedRunning.DuplicateIndexingRisk, "AutomaticDelayed running: DuplicateIndexingRisk");
    Check(delayedRunning.CanOfferOptInDisable, "AutomaticDelayed running: CanOfferOptInDisable");

    var delayedStopped = WindowsSearchAdvisor.Evaluate(new(true, false, WindowsSearchStartMode.AutomaticDelayed));
    Check(delayedStopped.DuplicateIndexingRisk, "AutomaticDelayed stopped: DuplicateIndexingRisk");
    Check(delayedStopped.CanOfferOptInDisable, "AutomaticDelayed stopped: CanOfferOptInDisable");

    var manualStopped = WindowsSearchAdvisor.Evaluate(new(true, false, WindowsSearchStartMode.Manual));
    Check(manualStopped.ServiceInstalled, "Manual stopped: ServiceInstalled");
    Check(!manualStopped.IsRunning, "Manual stopped: IsRunning");
    Check(manualStopped.StartMode == WindowsSearchStartMode.Manual, "Manual stopped: StartMode");
    Check(!manualStopped.DuplicateIndexingRisk, "Manual stopped: no DuplicateIndexingRisk");
    Check(!manualStopped.CanOfferOptInDisable, "Manual stopped: no CanOfferOptInDisable");

    var manualRunning = WindowsSearchAdvisor.Evaluate(new(true, true, WindowsSearchStartMode.Manual));
    Check(manualRunning.DuplicateIndexingRisk, "Manual running: DuplicateIndexingRisk");
    Check(manualRunning.CanOfferOptInDisable, "Manual running: CanOfferOptInDisable");

    var disabledStopped = WindowsSearchAdvisor.Evaluate(new(true, false, WindowsSearchStartMode.Disabled));
    Check(disabledStopped.ServiceInstalled, "Disabled stopped: ServiceInstalled");
    Check(!disabledStopped.IsRunning, "Disabled stopped: IsRunning");
    Check(disabledStopped.StartMode == WindowsSearchStartMode.Disabled, "Disabled stopped: StartMode");
    Check(!disabledStopped.DuplicateIndexingRisk, "Disabled stopped: no DuplicateIndexingRisk");
    Check(!disabledStopped.CanOfferOptInDisable, "Disabled stopped: no CanOfferOptInDisable");

    var disabledRunning = WindowsSearchAdvisor.Evaluate(new(true, true, WindowsSearchStartMode.Disabled));
    Check(disabledRunning.DuplicateIndexingRisk, "Disabled running: DuplicateIndexingRisk");
    Check(disabledRunning.CanOfferOptInDisable, "Disabled running: CanOfferOptInDisable");

    var notInstalled = WindowsSearchAdvisor.Evaluate(new(false, false, WindowsSearchStartMode.NotInstalled));
    Check(!notInstalled.ServiceInstalled, "NotInstalled: ServiceInstalled == false");
    Check(!notInstalled.IsRunning, "NotInstalled: IsRunning == false");
    Check(notInstalled.StartMode == WindowsSearchStartMode.NotInstalled, "NotInstalled: StartMode");
    Check(!notInstalled.DuplicateIndexingRisk, "NotInstalled: no DuplicateIndexingRisk");
    Check(!notInstalled.CanOfferOptInDisable, "NotInstalled: no CanOfferOptInDisable");

    var notInstalledFlagMismatch = WindowsSearchAdvisor.Evaluate(new(false, true, WindowsSearchStartMode.Automatic));
    Check(!notInstalledFlagMismatch.ServiceInstalled, "ServiceInstalled=false normalizes to not installed");
    Check(!notInstalledFlagMismatch.IsRunning, "ServiceInstalled=false normalizes IsRunning to false");
    Check(notInstalledFlagMismatch.StartMode == WindowsSearchStartMode.NotInstalled, "ServiceInstalled=false normalizes StartMode");
    Check(!notInstalledFlagMismatch.DuplicateIndexingRisk, "ServiceInstalled=false has no risk");

    var unknownStopped = WindowsSearchAdvisor.Evaluate(new(true, false, WindowsSearchStartMode.Unknown, "Access denied"));
    Check(unknownStopped.ServiceInstalled, "Unknown stopped: ServiceInstalled");
    Check(unknownStopped.StartMode == WindowsSearchStartMode.Unknown, "Unknown stopped: StartMode");
    Check(!unknownStopped.DuplicateIndexingRisk, "Unknown stopped: conservative no DuplicateIndexingRisk");
    Check(!unknownStopped.CanOfferOptInDisable, "Unknown stopped: conservative no CanOfferOptInDisable");
    Check(unknownStopped.Detail.Contains("Access denied", StringComparison.Ordinal), "Unknown stopped: surfaces ProbeError");

    var unknownRunning = WindowsSearchAdvisor.Evaluate(new(true, true, WindowsSearchStartMode.Unknown));
    Check(unknownRunning.DuplicateIndexingRisk, "Unknown running: DuplicateIndexingRisk");
    Check(unknownRunning.CanOfferOptInDisable, "Unknown running: CanOfferOptInDisable");
}

// 2. Registry Start / DelayedAutostart DWORD mapping.
{
    Check(WindowsSearchAdvisor.MapRegistryStartMode(2, null) == WindowsSearchStartMode.Automatic, "Start=2, Delayed=null -> Automatic");
    Check(WindowsSearchAdvisor.MapRegistryStartMode(2, 0) == WindowsSearchStartMode.Automatic, "Start=2, Delayed=0 -> Automatic");
    Check(WindowsSearchAdvisor.MapRegistryStartMode(2, 1) == WindowsSearchStartMode.AutomaticDelayed, "Start=2, Delayed=1 -> AutomaticDelayed");
    Check(WindowsSearchAdvisor.MapRegistryStartMode(3, null) == WindowsSearchStartMode.Manual, "Start=3 -> Manual");
    Check(WindowsSearchAdvisor.MapRegistryStartMode(4, null) == WindowsSearchStartMode.Disabled, "Start=4 -> Disabled");
    Check(WindowsSearchAdvisor.MapRegistryStartMode(null, null) == WindowsSearchStartMode.Unknown, "Start=null -> Unknown");
    Check(WindowsSearchAdvisor.MapRegistryStartMode(99, null) == WindowsSearchStartMode.Unknown, "Start=99 -> Unknown");
}

// 3. Injected probe delegation (no live service modification).
{
    var stub = new StubProbe(new(true, true, WindowsSearchStartMode.AutomaticDelayed));
    var advisor = new WindowsSearchAdvisor(stub);
    var status = advisor.Inspect();
    Check(stub.Calls == 1, "Injected probe called exactly once");
    Check(status.DuplicateIndexingRisk && status.CanOfferOptInDisable, "Advisor evaluates injected snapshot");
}

// 4. Disable and Restore plans: explicit, auditable, reversible, and elevation-gated.
{
    var disable = WindowsSearchAdvisor.BuildDisablePlan();
    Check(disable.Kind == WindowsSearchPlanKind.Disable, "Disable plan kind");
    Check(disable.ServiceName == "WSearch", "Disable plan targets WSearch");
    Check(disable.RequiresElevation, "Disable plan requires elevation");
    Check(disable.IsReversible, "Disable plan is reversible");
    Check(disable.Commands.Count == 2, "Disable plan has 2 commands");
    Check(disable.Commands[0].CommandLine == "sc.exe config WSearch start= disabled", "Disable command 1 exact");
    Check(disable.Commands[1].CommandLine == "sc.exe stop WSearch", "Disable command 2 exact");
    Check(disable.Commands.All(c => !string.IsNullOrWhiteSpace(c.Description)), "Disable command descriptions present");
    Check(!string.IsNullOrWhiteSpace(disable.Summary), "Disable plan summary present");

    var restore = WindowsSearchAdvisor.BuildRestorePlan();
    Check(restore.Kind == WindowsSearchPlanKind.Restore, "Restore plan kind");
    Check(restore.ServiceName == "WSearch", "Restore plan targets WSearch");
    Check(restore.RequiresElevation, "Restore plan requires elevation");
    Check(restore.IsReversible, "Restore plan is reversible");
    Check(restore.Commands.Count == 2, "Restore plan has 2 commands");
    Check(restore.Commands[0].CommandLine == "sc.exe config WSearch start= delayed-auto", "Restore command 1 exact");
    Check(restore.Commands[1].CommandLine == "sc.exe start WSearch", "Restore command 2 exact");
    Check(restore.Commands.All(c => !string.IsNullOrWhiteSpace(c.Description)), "Restore command descriptions present");
    Check(!string.IsNullOrWhiteSpace(restore.Summary), "Restore plan summary present");
}

// 5. Safe non-throwing read-only default probe on current OS (never modifies WSearch).
{
    var defaultAdvisor = new WindowsSearchAdvisor();
    var liveStatus = defaultAdvisor.Inspect();
    Check(Enum.IsDefined(liveStatus.StartMode), "Default probe returns defined StartMode");
    Check(!string.IsNullOrWhiteSpace(liveStatus.Detail), "Default probe returns non-empty Detail");
    if (!liveStatus.ServiceInstalled)
        Check(!liveStatus.IsRunning && !liveStatus.DuplicateIndexingRisk && !liveStatus.CanOfferOptInDisable,
            "Uninstalled default probe status is consistent");
}

// 6. Consolidated 0.14.0 version parses and supersedes 0.13.55-alpha.20261215.
{
    Check(ScoutUpdateVersion.TryParse("0.14.0", out var v014) && v014 is not null, "0.14.0 parses as ScoutUpdateVersion");
    Check(ScoutUpdateVersion.TryParse("0.13.55-alpha.20261215", out var v01355) && v01355 is not null, "0.13.55-alpha.20261215 parses");
    Check(v014 is not null && v01355 is not null && v014.CompareTo(v01355) > 0, "0.14.0 > 0.13.55-alpha.20261215");
}

Console.WriteLine($"Scout.WindowsSearch.Checks: {passed}/{passed} passed.");

sealed class StubProbe(WindowsSearchProbeSnapshot snapshot) : IWindowsSearchProbe
{
    public int Calls { get; private set; }
    public WindowsSearchProbeSnapshot Probe()
    {
        Calls++;
        return snapshot;
    }
}

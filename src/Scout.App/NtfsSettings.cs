using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    bool showDiskInStatus;
    /// <summary>How the disk is read is one of the cards of Status.</summary>
    void ShowNtfsSettings()
    {
        // Legacy preference retained for compatibility; it no longer enables or disables NTFS.
        settings.NtfsSetupExplained=true;settings.Save();
        showDiskInStatus=true;ShowDiagnostics();
    }
    async Task CheckNtfsConnection()
    {
        backgroundMaintenance.Wake(BackgroundMaintenanceKind.NtfsRuntime);await RunNtfsRuntimeMaintenance();
    }
    string NtfsRuntimeDetails()
    {
        var status=ntfsRuntime.Snapshot;
        return NtfsRuntimeSummary()+UiText.Get(UiStrings.VerifiedNTFSRootsCompatible,status.VerifiedRoots,status.NativeRoots,status.CompatibleRoots)+(status.FailureClass is {Length:>0} failure?" · "+failure:"");
    }
}

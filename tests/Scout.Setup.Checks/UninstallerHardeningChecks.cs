using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Scout.Setup;

internal static class UninstallerHardeningChecks
{
    internal static async Task Run(string root, Action<bool, string> check)
    {
        // 1. UAC cancellations (Win32 1223 / SetupIntegrationException / false) must not
        // abort unprivileged app and shortcut removal; pending components stay reported.
        bool appRemoved = false;
        bool integrationRemoved = false;
        var outcomeKeyboard1223 = WindowsUninstaller.ExecuteUninstallSteps(
            () => throw new Win32Exception(1223, "Canceled by user"),
            () => true,
            () => appRemoved = true,
            () => integrationRemoved = true);
        check(
            appRemoved && integrationRemoved && outcomeKeyboard1223.KeyboardPending && !outcomeKeyboard1223.NtfsPending,
            "keyboard UAC cancellation (Win32 1223) completes unprivileged uninstall and reports keyboard pending");

        appRemoved = false;
        integrationRemoved = false;
        var outcomeKeyboardException = WindowsUninstaller.ExecuteUninstallSteps(
            () => throw new SetupIntegrationException("No autorizado", "Not authorized"),
            () => true,
            () => appRemoved = true,
            () => integrationRemoved = true);
        check(
            appRemoved && integrationRemoved && outcomeKeyboardException.KeyboardPending && !outcomeKeyboardException.NtfsPending,
            "keyboard SetupIntegrationException completes unprivileged uninstall and reports keyboard pending");

        appRemoved = false;
        integrationRemoved = false;
        var outcomeNtfsCanceled = WindowsUninstaller.ExecuteUninstallSteps(
            () => true,
            () => throw new Win32Exception(1223, "NTFS UAC canceled"),
            () => appRemoved = true,
            () => integrationRemoved = true);
        check(
            appRemoved && integrationRemoved && !outcomeNtfsCanceled.KeyboardPending && outcomeNtfsCanceled.NtfsPending,
            "NTFS service UAC cancellation completes unprivileged uninstall and reports NTFS pending");

        appRemoved = false;
        integrationRemoved = false;
        var outcomeBothPending = WindowsUninstaller.ExecuteUninstallSteps(
            () => false,
            () => false,
            () => appRemoved = true,
            () => integrationRemoved = true);
        check(
            appRemoved && integrationRemoved && outcomeBothPending.KeyboardPending && outcomeBothPending.NtfsPending,
            "both keyboard and NTFS pending states survive when elevation is declined");

        appRemoved = false;
        integrationRemoved = false;
        var outcomeClean = WindowsUninstaller.ExecuteUninstallSteps(
            () => true,
            () => true,
            () => appRemoved = true,
            () => integrationRemoved = true);
        check(
            appRemoved && integrationRemoved && !outcomeClean.KeyboardPending && !outcomeClean.NtfsPending,
            "authorized keyboard and NTFS removals leave zero pending components");

        // 2. Verified %TEMP%\Scout-Uninstall-* cleanup invariants.
        string tempRoot = Path.Combine(root, "temp-cleanup");
        string outsideRoot = Path.Combine(root, "outside-temp");
        Directory.CreateDirectory(tempRoot);
        Directory.CreateDirectory(outsideRoot);

        string validDone = Path.Combine(tempRoot, "Scout-Uninstall-" + Guid.NewGuid().ToString("N"));
        string validLivePid = Path.Combine(tempRoot, "Scout-Uninstall-" + Guid.NewGuid().ToString("N"));
        string validReferenced = Path.Combine(tempRoot, "Scout-Uninstall-" + Guid.NewGuid().ToString("N"));
        string validExcluded = Path.Combine(tempRoot, "Scout-Uninstall-" + Guid.NewGuid().ToString("N"));
        string wrongPrefix = Path.Combine(tempRoot, "Scout-Other-" + Guid.NewGuid().ToString("N"));
        string invalidGuidSuffix = Path.Combine(tempRoot, "Scout-Uninstall-not-a-guid");
        string nestedValid = Path.Combine(tempRoot, "nested", "Scout-Uninstall-" + Guid.NewGuid().ToString("N"));
        string outsideValid = Path.Combine(outsideRoot, "Scout-Uninstall-" + Guid.NewGuid().ToString("N"));

        foreach (string dir in new[] { validDone, validLivePid, validReferenced, validExcluded, wrongPrefix, invalidGuidSuffix, nestedValid, outsideValid })
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "marker.txt"), "payload");
        }

        File.WriteAllText(Path.Combine(validDone, "uninstall-owner.json"), JsonSerializer.Serialize(new { OwnerPid = 11111 }));
        File.WriteAllText(Path.Combine(validLivePid, "uninstall-owner.json"), JsonSerializer.Serialize(new { OwnerPid = 22222 }));

        check(
            WindowsUninstaller.IsValidTempRecoveryDirectory(tempRoot, validDone)
            && !WindowsUninstaller.IsValidTempRecoveryDirectory(tempRoot, wrongPrefix)
            && !WindowsUninstaller.IsValidTempRecoveryDirectory(tempRoot, invalidGuidSuffix)
            && !WindowsUninstaller.IsValidTempRecoveryDirectory(tempRoot, nestedValid)
            && !WindowsUninstaller.IsValidTempRecoveryDirectory(tempRoot, outsideValid),
            "temp recovery validation accepts only direct Scout-Uninstall-<32hex> children of tempRoot");

        int cleaned = WindowsUninstaller.CleanupVerifiedTempDirectories(
            tempRoot,
            isProcessRunning: pid => pid == 22222,
            isReferenced: path => WindowsUninstaller.Same(path, validReferenced),
            excludeDirectory: validExcluded);

        check(
            cleaned == 1
            && !Directory.Exists(validDone)
            && Directory.Exists(validLivePid)
            && Directory.Exists(validReferenced)
            && Directory.Exists(validExcluded)
            && Directory.Exists(wrongPrefix)
            && Directory.Exists(invalidGuidSuffix)
            && Directory.Exists(nestedValid)
            && Directory.Exists(outsideValid),
            "verified temp cleanup deletes only exited unreferenced Scout-Uninstall-* directories and preserves live, referenced, excluded, and outside folders");

        // Link/reparse guard inside a Scout-Uninstall-* directory must never traverse outside.
        string linkTarget = Path.Combine(outsideRoot, "protected-target");
        Directory.CreateDirectory(linkTarget);
        File.WriteAllText(Path.Combine(linkTarget, "keep.txt"), "important");
        string validWithLink = Path.Combine(tempRoot, "Scout-Uninstall-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(validWithLink);
        string innerLink = Path.Combine(validWithLink, "linked");
        if (OperatingSystem.IsWindows())
        {
            var start = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add("/c");
            start.ArgumentList.Add("mklink");
            start.ArgumentList.Add("/J");
            start.ArgumentList.Add(innerLink);
            start.ArgumentList.Add(linkTarget);
            using var proc = Process.Start(start)!;
            await proc.WaitForExitAsync();
        }
        else
        {
            Directory.CreateSymbolicLink(innerLink, linkTarget);
        }

        int linkCleaned = WindowsUninstaller.CleanupVerifiedTempDirectories(tempRoot, _ => false, excludeDirectory: validExcluded);
        // Remove validLivePid and validReferenced only if desired; check linkTarget survived and validWithLink was NOT deleted.
        check(
            Directory.Exists(validWithLink) && File.ReadAllText(Path.Combine(linkTarget, "keep.txt")) == "important",
            "verified temp cleanup refuses Scout-Uninstall-* directories containing a reparse point without touching target data");
        if (Directory.Exists(innerLink))
        {
            Directory.Delete(innerLink);
        }

        // 3. PID-wait helper only deletes after owner PID exits and validates prefix.
        string pidWaitDir = Path.Combine(tempRoot, "Scout-Uninstall-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(pidWaitDir);
        File.WriteAllText(Path.Combine(pidWaitDir, "Scout.Setup.exe"), "copy");
        bool blockedWhileRunning = !WindowsUninstaller.CleanupVerifiedTempDirectoryAfterOwnerExit(
            tempRoot,
            pidWaitDir,
            ownerPid: 33333,
            waitForOwnerExit: (_, _) => false);
        bool rejectedWrongPrefix = !WindowsUninstaller.CleanupVerifiedTempDirectoryAfterOwnerExit(
            tempRoot,
            wrongPrefix,
            ownerPid: 33333,
            waitForOwnerExit: (_, _) => true);
        bool deletedAfterExit = WindowsUninstaller.CleanupVerifiedTempDirectoryAfterOwnerExit(
            tempRoot,
            pidWaitDir,
            ownerPid: 33333,
            waitForOwnerExit: (_, _) => true);

        check(
            blockedWhileRunning && rejectedWrongPrefix && deletedAfterExit && !Directory.Exists(pidWaitDir) && Directory.Exists(wrongPrefix),
            "PID-wait cleanup deletes only validated Scout-Uninstall-* directory after owner PID exits");
    }
}

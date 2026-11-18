using System.Buffers.Binary;
using System.Text;
using Scout;
using Scout.Core;

internal static class AppDiscoveryChecks
{
    static readonly byte[] ShellLinkClsid = [0x01, 0x14, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46];
    static readonly Guid AppUserModelFormatId = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

    public static void Run(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "Scout-app-repair-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            RunCatalogAndShortcutChecks(root, check);
            RunRegisteredAppPathChecks(root, check);
            RunSpecialAndBinaryShortcutChecks(root, check);
            RunSignatureAndStampRefreshChecks(root, check);
        }
        finally
        {
            ShortcutMetadata.Clear();
            Directory.Delete(root, true);
        }
    }

    static void RunCatalogAndShortcutChecks(string root, Action<bool, string> check)
    {
        string appDir = Path.Combine(root, "AppLive");
        Directory.CreateDirectory(appDir);
        string liveExe = Path.Combine(appDir, "myapp.exe");
        string deadExe = Path.Combine(root, "Uninstalled", "myapp.exe");
        string ghostExe = Path.Combine(root, "Gone", "ghost.exe");
        File.WriteAllText(liveExe, "mz");

        string deadShortcut = Path.Combine(root, "MyApp.lnk");
        string ghostShortcut = Path.Combine(root, "GhostApp.lnk");
        string liveShortcut = Path.Combine(root, "LiveApp.lnk");
        WriteShellLink(deadShortcut, localTarget: deadExe);
        WriteShellLink(ghostShortcut, localTarget: ghostExe);
        WriteShellLink(liveShortcut, localTarget: liveExe);

        check(
            ShortcutMetadata.TryReadBinary(deadShortcut, out var deadInfo)
            && string.Equals(deadInfo.Target, deadExe, StringComparison.OrdinalIgnoreCase),
            "binary parser extracts missing local target without COM fallback");

        check(
            LauncherSelection.IsLocalPathBroken(deadInfo.Target)
            && !LauncherSelection.IsLocalPathBroken(liveExe),
            "broken local target check flags dead executables while keeping live ones");

        var registeredWinner = LauncherSelection.SelectHealthyCatalog(
        [
            new AppCatalogCandidate(new Hit("MyApp", deadShortcut, "Apps", "StartMenu", HitKinds.App), AppCandidateSource.Shortcut, deadInfo.Target),
            new AppCatalogCandidate(new Hit("MyApp", liveExe, "Apps", "Registered", HitKinds.App), AppCandidateSource.Registered, liveExe),
            new AppCatalogCandidate(new Hit("GhostApp", ghostShortcut, "Apps", "StartMenu", HitKinds.App), AppCandidateSource.Shortcut, ghostExe)
        ]);
        check(
            registeredWinner.Count == 1
            && registeredWinner[0].Path == liveExe,
            "dead .lnk loses to healthy App Paths entry and dead .lnk without alternative is discarded");

        string shellPath = @"shell:AppsFolder\Contoso.MyApp_8wekyb3d8bbwe!App";
        var shellWinner = LauncherSelection.SelectHealthyCatalog(
        [
            new AppCatalogCandidate(new Hit("MyApp", deadShortcut, "Apps", "StartMenu", HitKinds.App), AppCandidateSource.Shortcut, deadInfo.Target),
            new AppCatalogCandidate(new Hit("MyApp", shellPath, "Apps", "Store", HitKinds.App), AppCandidateSource.Shell, shellPath)
        ]);
        check(
            shellWinner.Count == 1
            && shellWinner[0].Path == shellPath,
            "dead .lnk loses to healthy shell:AppsFolder entry with the same title");

        var liveShortcutWinner = LauncherSelection.SelectHealthyCatalog(
        [
            new AppCatalogCandidate(new Hit("LiveApp", liveExe, "Apps", "Registered", HitKinds.App), AppCandidateSource.Registered, liveExe),
            new AppCatalogCandidate(new Hit("LiveApp", liveShortcut, "Apps", "StartMenu", HitKinds.App), AppCandidateSource.Shortcut, liveExe)
        ]);
        check(
            liveShortcutWinner.Count == 1
            && liveShortcutWinner[0].Path == liveShortcut,
            "healthy .lnk retains priority over duplicate App Paths entry");
    }

    static void RunRegisteredAppPathChecks(string root, Action<bool, string> check)
    {
        string spacedDir = Path.Combine(root, "Program Tools");
        Directory.CreateDirectory(spacedDir);
        string spacedExe = Path.Combine(spacedDir, "my tool.exe");
        string quotedExe = Path.Combine(spacedDir, "quoted.exe");
        File.WriteAllText(spacedExe, "mz");
        File.WriteAllText(quotedExe, "mz");

        string envName = "SCOUT_TEST_APP_ROOT_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(envName, spacedDir);
        try
        {
            check(
                LauncherSelection.TryParseRegisteredAppTarget($"\"%{envName}%\\quoted.exe\" --headless", null, out string parsedQuoted)
                && string.Equals(parsedQuoted, quotedExe, StringComparison.OrdinalIgnoreCase),
                "App Paths parser expands %VAR%, strips quotes, and ignores trailing arguments");

            check(
                LauncherSelection.TryParseRegisteredAppTarget(spacedExe + " /minimized", null, out string parsedSpaced)
                && string.Equals(parsedSpaced, spacedExe, StringComparison.OrdinalIgnoreCase),
                "App Paths parser resolves unquoted paths containing spaces and flags");

            check(
                LauncherSelection.TryParseRegisteredAppTarget("quoted.exe", Path.Combine(root, "Missing") + ";" + spacedDir, out string fromSearchPath)
                && string.Equals(fromSearchPath, quotedExe, StringComparison.OrdinalIgnoreCase),
                "App Paths parser resolves bare executable names against registry Path directories");

            check(
                !LauncherSelection.TryParseRegisteredAppTarget($"\"%{envName}%\\missing.exe\"", null, out _)
                && !LauncherSelection.TryParseRegisteredAppTarget(Path.Combine(spacedDir, "notes.txt"), null, out _)
                && !LauncherSelection.TryParseRegisteredAppTarget(@"\\fileserver\share\app.exe", null, out _),
                "App Paths rejects missing executables, non-exe files, and UNC network paths");
        }
        finally
        {
            Environment.SetEnvironmentVariable(envName, null);
        }

        check(
            LauncherSelection.IsAuxiliaryRegisteredApp("unins000.exe", @"C:\Apps\unins000.exe", "Uninstall App")
            && LauncherSelection.IsAuxiliaryRegisteredApp("setup.exe", @"C:\Apps\setup.exe", "Setup")
            && LauncherSelection.IsAuxiliaryRegisteredApp("helper.exe", @"C:\Apps\crashreporter.exe", "Crash Reporter")
            && !LauncherSelection.IsAuxiliaryRegisteredApp("Code.exe", @"C:\Apps\Code.exe", "Visual Studio Code"),
            "auxiliary installer and uninstaller App Paths entries are filtered without hiding real apps");
    }

    static void RunSpecialAndBinaryShortcutChecks(string root, Action<bool, string> check)
    {
        string darwinShortcut = Path.Combine(root, "MsiApp.lnk");
        WriteShellLink(darwinShortcut, hasDarwinBlock: true);
        check(
            ShortcutMetadata.TryReadBinary(darwinShortcut, out var darwinInfo)
            && darwinInfo.HasDarwinId
            && !LauncherSelection.IsLocalPathBroken(darwinInfo.Target, darwinInfo.HasDarwinId, darwinInfo.HasAppUserModelId),
            "MSI Darwin advertised shortcuts parse cleanly and are preserved without disk target");

        string storeShortcut = Path.Combine(root, "Calculator.lnk");
        WriteShellLink(storeShortcut, hasIdList: true, hasAppUserModelId: true);
        check(
            ShortcutMetadata.TryReadBinary(storeShortcut, out var storeInfo)
            && storeInfo.HasAppUserModelId
            && !LauncherSelection.IsLocalPathBroken(storeInfo.Target, storeInfo.HasDarwinId, storeInfo.HasAppUserModelId)
            && !LauncherSelection.IsLocalPathBroken(@"C:\Program Files\WindowsApps\Contoso.Calculator_1.0\calc.exe", hasAppUserModelId: true, pathExists: _ => false, isReadyFixedDrive: _ => true),
            "AppUserModelId shortcuts parse cleanly and are preserved even when WindowsApps target is inaccessible");

        string networkShortcut = Path.Combine(root, "NetTool.lnk");
        WriteShellLink(networkShortcut, networkTarget: (@"\\offline-server\tools", @"bin\tool.exe"));
        check(
            ShortcutMetadata.TryReadBinary(networkShortcut, out var netInfo)
            && netInfo.Target.StartsWith(@"\\offline-server\tools", StringComparison.OrdinalIgnoreCase)
            && !LauncherSelection.IsLocalPathBroken(netInfo.Target),
            "network LinkInfo shortcuts parse UNC targets and tolerate offline shares");

        check(
            !LauncherSelection.IsLocalPathBroken("https://scout.local/docs")
            && !LauncherSelection.IsLocalPathBroken("ms-settings:display")
            && !LauncherSelection.IsLocalPathBroken(@"%UNSET_SCOUT_VAR%\tool.exe")
            && !LauncherSelection.IsLocalPathBroken(@"E:\Offline\tool.exe", isReadyFixedDrive: _ => false),
            "URI, unexpanded env-var, and offline/removable drive targets are preserved");

        check(
            LauncherSelection.IsShellAppsFolderSpecialPath(@"Microsoft.WindowsCalculator_8wekyb3d8bbwe!App")
            && LauncherSelection.IsShellAppsFolderSpecialPath(@"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\notepad.exe")
            && !LauncherSelection.IsShellAppsFolderSpecialPath(Path.Combine(root, "Dead", "app.exe")),
            "AppsFolder classifier preserves AppUserModelIds and KnownFolder paths while rejecting dead Win32 paths");

        string relDir = Path.Combine(root, "Portable");
        Directory.CreateDirectory(relDir);
        string relExe = Path.Combine(relDir, "app.exe");
        string relIcon = Path.Combine(relDir, "app.ico");
        File.WriteAllText(relExe, "mz");
        File.WriteAllText(relIcon, "ico");
        string envVar = "SCOUT_ICON_DIR_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(envVar, relDir);
        try
        {
            string relShortcut = Path.Combine(root, "Portable.lnk");
            WriteShellLink(
                relShortcut,
                relativePath: @"Portable\app.exe",
                iconLocation: $"%{envVar}%\\app.ico,-109",
                envIcon: $"%{envVar}%\\app.ico");
            check(
                ShortcutMetadata.TryReadBinary(relShortcut, out var relInfo)
                && string.Equals(relInfo.Target, relExe, StringComparison.OrdinalIgnoreCase)
                && string.Equals(relInfo.Icon, relIcon, StringComparison.OrdinalIgnoreCase)
                && relInfo.Index == -109,
                "binary parser resolves relative targets, %VAR% icon locations, and negative icon indices");
        }
        finally
        {
            Environment.SetEnvironmentVariable(envVar, null);
        }

        string storeLikeCatalog = Path.Combine(root, "StoreCatalog.lnk");
        WriteShellLink(storeLikeCatalog, hasIdList: true, hasAppUserModelId: true);
        var preservedCatalog = LauncherSelection.SelectHealthyCatalog(
        [
            new AppCatalogCandidate(new Hit("Store App", storeLikeCatalog, "Apps", "StartMenu", HitKinds.App), AppCandidateSource.Shortcut, "", HasAppUserModelId: true, HasIdListOnly: true),
            new AppCatalogCandidate(new Hit("Shell App", @"shell:AppsFolder\Pkg!App", "Apps", "Store", HitKinds.App), AppCandidateSource.Shell, @"shell:AppsFolder\Pkg!App")
        ]);
        check(preservedCatalog.Count == 2, "valid Store/AppUserModelId and shell:AppsFolder apps remain in catalogue");
    }

    static void RunSignatureAndStampRefreshChecks(string root, Action<bool, string> check)
    {
        string exeA = Path.Combine(root, "v1.exe");
        string exeB = Path.Combine(root, "v2.exe");
        File.WriteAllText(exeA, "v1");
        File.WriteAllText(exeB, "v2-longer");
        string lnk = Path.Combine(root, "Mutable.lnk");
        WriteShellLink(lnk, localTarget: exeA);

        var first = ShortcutMetadata.Read(lnk);
        string sig1 = LauncherSelection.ComputeAppSignature(lnk, first.Target, first.Icon, first.Index);

        WriteShellLink(lnk, localTarget: exeB);
        File.SetLastWriteTimeUtc(lnk, DateTime.UtcNow.AddSeconds(5));
        var second = ShortcutMetadata.Read(lnk);
        string sig2 = LauncherSelection.ComputeAppSignature(lnk, second.Target, second.Icon, second.Index);

        check(
            string.Equals(first.Target, exeA, StringComparison.OrdinalIgnoreCase)
            && string.Equals(second.Target, exeB, StringComparison.OrdinalIgnoreCase)
            && sig1 != sig2,
            "modified .lnk invalidates cached target automatically and changes AppSignature");

        string sigIdx = LauncherSelection.ComputeAppSignature(lnk, second.Target, second.Icon, 2);
        check(sigIdx != sig2, "AppSignature detects icon index changes even when target and icon file stay identical");

        string storeLnk = Path.Combine(root, "StoreKey.lnk");
        WriteShellLink(storeLnk, hasIdList: true, hasAppUserModelId: true);
        ShortcutMetadata.Read(storeLnk);
        check(
            string.Equals(ShortcutMetadata.CachedTarget(storeLnk), storeLnk, StringComparison.OrdinalIgnoreCase),
            "CachedTarget returns shortcut path instead of empty string for targetless special links");
    }

    static void WriteShellLink(
        string path,
        string? localTarget = null,
        (string NetName, string Suffix)? networkTarget = null,
        string? relativePath = null,
        string? iconLocation = null,
        string? envTarget = null,
        string? envIcon = null,
        bool hasIdList = false,
        bool hasDarwinBlock = false,
        bool hasAppUserModelId = false)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.Unicode, leaveOpen: true);

        uint flags = 0x80; // IsUnicode
        if (hasIdList)
        {
            flags |= 0x01;
        }
        if (localTarget is not null || networkTarget is not null)
        {
            flags |= 0x02;
        }
        if (relativePath is not null)
        {
            flags |= 0x08;
        }
        if (iconLocation is not null)
        {
            flags |= 0x40;
        }
        if (envTarget is not null)
        {
            flags |= 0x0200;
        }
        if (hasDarwinBlock)
        {
            flags |= 0x1000;
        }
        if (envIcon is not null)
        {
            flags |= 0x4000;
        }

        // 76-byte ShellLinkHeader
        bw.Write(0x4Cu);
        bw.Write(ShellLinkClsid);
        bw.Write(flags);
        bw.Write(0u); // FileAttributes
        bw.Write(0L); // CreationTime
        bw.Write(0L); // AccessTime
        bw.Write(0L); // WriteTime
        bw.Write(0u); // FileSize
        bw.Write(0);  // IconIndex
        bw.Write(1u); // ShowCommand
        bw.Write((ushort)0); // HotKey
        bw.Write((ushort)0); // Reserved1
        bw.Write(0u); // Reserved2
        bw.Write(0u); // Reserved3

        if (hasIdList)
        {
            // Minimal valid IDList: 4-byte item + 2-byte terminator = 6 bytes
            bw.Write((ushort)6);
            bw.Write((ushort)4);
            bw.Write((ushort)0x1F50);
            bw.Write((ushort)0);
        }

        if (localTarget is not null)
        {
            string? dir = Path.GetDirectoryName(localTarget);
            string file = Path.GetFileName(localTarget);
            string basePath = string.IsNullOrEmpty(dir) ? localTarget : dir;
            string suffix = string.IsNullOrEmpty(dir) ? "" : file;
            byte[] baseUni = Encoding.Unicode.GetBytes(basePath + "\0");
            byte[] suffixUni = Encoding.Unicode.GetBytes(suffix + "\0");
            int headerSize = 0x24;
            int volOff = headerSize;
            int baseAnsiOff = volOff + 16;
            int suffixAnsiOff = baseAnsiOff + 1;
            int baseUniOff = suffixAnsiOff + 1;
            int suffixUniOff = baseUniOff + baseUni.Length;
            int totalSize = suffixUniOff + suffixUni.Length;

            bw.Write((uint)totalSize);
            bw.Write((uint)headerSize);
            bw.Write(0x01u); // VolumeIDAndLocalBasePath
            bw.Write((uint)volOff);
            bw.Write((uint)baseAnsiOff);
            bw.Write(0u); // CommonNetworkRelativeLinkOffset
            bw.Write((uint)suffixAnsiOff);
            bw.Write((uint)baseUniOff);
            bw.Write((uint)suffixUniOff);
            bw.Write(new byte[16]); // VolumeID stub
            bw.Write((byte)0);      // empty ANSI base
            bw.Write((byte)0);      // empty ANSI suffix
            bw.Write(baseUni);
            bw.Write(suffixUni);
        }
        else if (networkTarget is not null)
        {
            byte[] netAnsi = Encoding.ASCII.GetBytes(networkTarget.Value.NetName + "\0");
            byte[] suffixUni = Encoding.Unicode.GetBytes(networkTarget.Value.Suffix + "\0");
            int headerSize = 0x24;
            int netOff = headerSize;
            int netBlockSize = 20 + netAnsi.Length;
            int suffixAnsiOff = netOff + netBlockSize;
            int suffixUniOff = suffixAnsiOff + 1;
            int totalSize = suffixUniOff + suffixUni.Length;

            bw.Write((uint)totalSize);
            bw.Write((uint)headerSize);
            bw.Write(0x02u); // CommonNetworkRelativeLinkAndPathSuffix
            bw.Write(0u);    // VolumeIDOffset
            bw.Write(0u);    // LocalBasePathOffset
            bw.Write((uint)netOff);
            bw.Write((uint)suffixAnsiOff);
            bw.Write(0u);    // LocalBasePathOffsetUnicode
            bw.Write((uint)suffixUniOff);

            bw.Write((uint)netBlockSize);
            bw.Write(0u);    // Flags
            bw.Write(20u);   // NetNameOffset
            bw.Write(0u);    // DeviceNameOffset
            bw.Write(0u);    // NetworkProviderType
            bw.Write(netAnsi);
            bw.Write((byte)0); // empty ANSI suffix
            bw.Write(suffixUni);
        }

        if (relativePath is not null)
        {
            bw.Write((ushort)relativePath.Length);
            bw.Write(Encoding.Unicode.GetBytes(relativePath));
        }
        if (iconLocation is not null)
        {
            bw.Write((ushort)iconLocation.Length);
            bw.Write(Encoding.Unicode.GetBytes(iconLocation));
        }

        if (envTarget is not null)
        {
            WriteEnvBlock(bw, 0xA0000001u, envTarget);
        }
        if (envIcon is not null)
        {
            WriteEnvBlock(bw, 0xA0000007u, envIcon);
        }
        if (hasDarwinBlock)
        {
            WriteEnvBlock(bw, 0xA0000006u, "{00000000-0000-0000-0000-000000000000}");
        }
        if (hasAppUserModelId)
        {
            // SerializedPropertyStorage with 1SPS, AppUserModelFormatId, PID=5
            byte[] aumidBytes = Encoding.Unicode.GetBytes("Contoso.Calculator!App\0");
            int valueSize = 4 + 4 + 1 + 4 + 4 + aumidBytes.Length;
            int storageSize = 4 + 4 + 16 + valueSize + 4;
            int blockSize = 4 + 4 + storageSize + 4;

            bw.Write((uint)blockSize);
            bw.Write(0xA0000009u);
            bw.Write((uint)storageSize);
            bw.Write(0x53505331u); // "1SPS"
            bw.Write(AppUserModelFormatId.ToByteArray());
            bw.Write((uint)valueSize);
            bw.Write(5u); // PKEY_AppUserModel_ID
            bw.Write((byte)0);
            bw.Write((ushort)0x001F); // VT_LPWSTR
            bw.Write((ushort)0);
            bw.Write((uint)("Contoso.Calculator!App\0".Length));
            bw.Write(aumidBytes);
            bw.Write(0u); // property terminator
            bw.Write(0u); // storage terminator
        }

        bw.Write(0u); // ExtraData terminal block
        bw.Flush();
        File.WriteAllBytes(path, ms.ToArray());
    }

    static void WriteEnvBlock(BinaryWriter bw, uint signature, string value)
    {
        bw.Write(788u);
        bw.Write(signature);
        byte[] ansi = new byte[260];
        byte[] ansiSrc = Encoding.ASCII.GetBytes(value);
        Array.Copy(ansiSrc, ansi, Math.Min(ansiSrc.Length, 259));
        bw.Write(ansi);
        byte[] uni = new byte[520];
        byte[] uniSrc = Encoding.Unicode.GetBytes(value);
        Array.Copy(uniSrc, uni, Math.Min(uniSrc.Length, 518));
        bw.Write(uni);
    }
}

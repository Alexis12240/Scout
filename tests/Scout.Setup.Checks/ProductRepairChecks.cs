using System.Text.Json.Nodes;
using Scout.Setup.Core;

internal static class ProductRepairChecks
{
    internal static async Task Run(string root,Action<bool,string> check)
    {
        async Task Reject<T>(Func<Task> action,string label)where T:Exception
        {bool failed=false;try{await action();}catch(T){failed=true;}check(failed,label);}
        string profile=Path.Combine(root,"repair-profile"),settings=Path.Combine(profile,"settings.json");
        var priorCulture=System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            foreach(string language in new[]{"es-MX","en-US"})
            {
                System.Globalization.CultureInfo.CurrentUICulture=System.Globalization.CultureInfo.GetCultureInfo(language=="es-MX"?"en-US":"es-MX");
                string fresh=Path.Combine(root,"first-install-"+language,"settings.json");
                SetupPreferences.SaveSelection(fresh,"Violet",false,false,language);
                check(JsonNode.Parse(File.ReadAllText(fresh))!["UILanguage"]!.GetValue<string>()==language,"first installation persists explicit "+language+" despite opposite Windows UI culture");
                SetupPreferences.SaveSelection(fresh,"Amber",true,false,language=="es-MX"?"en-US":"es-MX");
                check(JsonNode.Parse(File.ReadAllText(fresh))!["UILanguage"]!.GetValue<string>()==language,"repair preserves the saved app language "+language+" when the panel language was not chosen");
                string chosen=language=="es-MX"?"en-US":"es-MX";
                SetupPreferences.SaveSelection(fresh,"Amber",true,false,chosen,languageChosen:true);
                check(JsonNode.Parse(File.ReadAllText(fresh))!["UILanguage"]!.GetValue<string>()==chosen,"repair applies a language the user picked explicitly in the panel ("+chosen+")");
                SetupPreferences.SaveSelection(fresh,"Amber",true,false,language,languageChosen:true);
            }
        }
        finally{System.Globalization.CultureInfo.CurrentUICulture=priorCulture;}
        Directory.CreateDirectory(profile);
        File.WriteAllText(settings,"{\"BrandColor\":\"Violet\",\"StartWithWindows\":false,\"SearchFolders\":[\"D:/Personal\"],\"FutureOption\":{\"value\":42},\"SemanticModel\":\"preserved\"}");
        foreach(string color in new[]{"Violet","Cyan","Coral","Amber"})
        {
            SetupPreferences.SaveSelection(settings,color,true,false);
            var saved=JsonNode.Parse(File.ReadAllText(settings))!;
            check(saved["BrandColor"]!.GetValue<string>()==color&&saved["StartWithWindows"]!.GetValue<bool>(),"repair persists selected color "+color+" and startup on an existing profile");
            check(saved["SearchFolders"]![0]!.GetValue<string>()=="D:/Personal"&&saved["FutureOption"]!["value"]!.GetValue<int>()==42&&saved["SemanticModel"]!.GetValue<string>()=="preserved","repair preserves unknown and unrelated preferences for "+color);
        }
        SetupPreferences.SaveSelection(settings,"Cyan",false,false);
        check(JsonNode.Parse(File.ReadAllText(settings))!["UILanguage"] is null,"repair preserves legacy implicit Spanish instead of silently adopting Windows language");
        check(JsonNode.Parse(File.ReadAllText(settings))!["StartWithWindows"]!.GetValue<bool>()==false,"repair persists explicit startup opt out");
        File.WriteAllText(settings,"{broken");
        await Reject<System.Text.Json.JsonException>(()=>{SetupPreferences.SaveSelection(settings,"Amber",true,false);return Task.CompletedTask;},"malformed settings fail without being replaced by defaults");
        check(File.ReadAllText(settings)=="{broken","malformed existing preferences remain byte-for-byte intact");
        File.WriteAllText(settings,"{}");
        using(var denied=new FileStream(settings,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            await Reject<IOException>(()=>{SetupPreferences.SaveSelection(settings,"Amber",true,false);return Task.CompletedTask;},"locked settings report failure instead of false saved status");
        string payload=Path.Combine(root,"uninstall-payload");Directory.CreateDirectory(payload);
        File.WriteAllText(Path.Combine(payload,"Scout.exe"),"fixture executable");File.WriteAllText(Path.Combine(payload,"Scout.dll"),"fixture assembly");
        Directory.CreateDirectory(Path.Combine(payload,"uninstall"));File.WriteAllText(Path.Combine(payload,"uninstall","Scout.Setup.exe"),"fixture uninstaller");
        var manifest=await PackageManifest.CreateAsync(payload,"1.0");
        var engine=new TransactionalInstaller(new FixtureHost());
        async Task<string> Install(string name)
        {string target=Path.Combine(root,name);await engine.InstallAsync(new(payload,target,manifest));return target;}
        string data=Path.Combine(root,"preserved-user-data");Directory.CreateDirectory(data);File.WriteAllText(Path.Combine(data,"index.sqlite"),"personal index");
        string target=await Install("uninstall-clean"),identity=TransactionalInstaller.InstalledIdentity(target);
        string repairTarget=await Install("repair-verify");
        check((await engine.VerifyInstalledAsync(repairTarget)).Count==0,"repair verification of an intact installation reports no problems");
        File.WriteAllText(Path.Combine(repairTarget,"Scout.dll"),"tampered assembly");File.Delete(Path.Combine(repairTarget,"Scout.exe"));
        var damaged=await engine.VerifyInstalledAsync(repairTarget);
        check(damaged.Count==2&&damaged.Contains("Scout.dll")&&damaged.Contains("Scout.exe")&&File.ReadAllText(Path.Combine(repairTarget,"Scout.dll"))=="tampered assembly","repair verification lists every damaged or missing file and modifies nothing");
        // Installing again is what brings a broken installation back, and it must not stay in the way of the next ones.
        await engine.InstallAsync(new(payload,repairTarget,manifest));
        check((await engine.VerifyInstalledAsync(repairTarget)).Count==0&&!Directory.EnumerateFileSystemEntries(root,".repair-verify.scout-*").Any(p=>!p.EndsWith("setup.lock")),"installing again repairs damaged and missing files and leaves no copy behind");
        File.WriteAllText(Path.Combine(repairTarget,"Scout.dll"),"damaged again");File.Delete(Path.Combine(repairTarget,"Scout.exe"));
        await Reject<OperationCanceledException>(()=>new TransactionalInstaller(new FixtureHost{Checkpoint=(name,_)=>name=="published"?throw new OperationCanceledException():ValueTask.CompletedTask}).InstallAsync(new(payload,repairTarget,manifest)),"an interrupted repair reports its interruption");
        check(File.ReadAllText(Path.Combine(repairTarget,"Scout.dll"))=="damaged again"&&(await engine.VerifyInstalledAsync(repairTarget)).Count==2,"an interrupted repair puts back exactly what was there");
        File.WriteAllText(Path.Combine(repairTarget,"mine.txt"),"mine");
        await Reject<InstallationRecoveryException>(()=>engine.InstallAsync(new(payload,repairTarget,manifest)),"a repair still refuses a folder with files that are not Scout's");
        check(File.ReadAllText(Path.Combine(repairTarget,"mine.txt"))=="mine","the file that is not Scout's survives the refused repair");
        string copy=Path.Combine(root,"verified-uninstaller-copy");
        check(await TransactionalInstaller.CopyUninstallerAsync(target,copy)==identity&&File.ReadAllText(Path.Combine(copy,"Scout.Setup.exe"))=="fixture uninstaller","maintenance copy matches the committed installation manifest before launch");
        await Reject<IOException>(()=>TransactionalInstaller.CopyUninstallerAsync(target,copy),"maintenance copy never overwrites an existing directory");
        await Reject<InstallationRecoveryException>(()=>engine.UninstallAsync(target,Guid.NewGuid().ToString("N")),"uninstall refuses stale installation identity");
        await Reject<InstallationBusyException>(()=>new TransactionalInstaller(new FixtureHost{Busy=true}).UninstallAsync(target,identity),"uninstall refuses an active installation before deleting files");
        check(File.Exists(Path.Combine(target,"Scout.exe")),"failed uninstall leaves executable intact");
        await engine.UninstallAsync(target,identity);
        check(!Directory.Exists(target)&&File.ReadAllText(Path.Combine(data,"index.sqlite"))=="personal index","uninstall removes owned binaries while preserving external personal data");
        target=await Install("uninstall-unknown");identity=TransactionalInstaller.InstalledIdentity(target);File.WriteAllText(Path.Combine(target,"original.txt"),"private original");
        await Reject<InstallationRecoveryException>(()=>engine.UninstallAsync(target,identity),"unknown files prevent uninstall instead of being recursively deleted");
        check(File.ReadAllText(Path.Combine(target,"original.txt"))=="private original"&&File.Exists(Path.Combine(target,"Scout.exe")),"unknown original and all binaries survive rejected removal");
        target=await Install("uninstall-modified");identity=TransactionalInstaller.InstalledIdentity(target);File.WriteAllText(Path.Combine(target,"Scout.dll"),"user changed bytes");
        File.WriteAllText(Path.Combine(target,"uninstall","Scout.Setup.exe"),"modified executable");
        await Reject<InstallationRecoveryException>(()=>TransactionalInstaller.CopyUninstallerAsync(target,Path.Combine(root,"rejected-copy")),"modified uninstaller fails manifest verification before the copy is executable");
        await Reject<InstallationRecoveryException>(()=>engine.UninstallAsync(target,identity),"modified managed binaries prevent uninstall before deletion");
        check(File.Exists(Path.Combine(target,"Scout.exe")),"verification covers all files before deleting the first one");
        target=await Install("uninstall-partial");identity=TransactionalInstaller.InstalledIdentity(target);File.Delete(Path.Combine(target,"Scout.dll"));
        await engine.UninstallAsync(target,identity);
        check(!Directory.Exists(target),"interrupted uninstall resumes with remaining verified files and marker");
        string link=Path.Combine(root,"uninstall-linked");
        try
        {
            if(OperatingSystem.IsWindows())
            {
                var start=new System.Diagnostics.ProcessStartInfo("cmd.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                start.ArgumentList.Add("/c");start.ArgumentList.Add("mklink");start.ArgumentList.Add("/J");start.ArgumentList.Add(link);start.ArgumentList.Add(data);
                using var process=System.Diagnostics.Process.Start(start)!;await process.WaitForExitAsync();
                if(process.ExitCode!=0)throw new IOException("Cannot create junction fixture: "+await process.StandardError.ReadToEndAsync());
            }
            else Directory.CreateSymbolicLink(link,data);
            await Reject<IOException>(()=>engine.UninstallAsync(link,Guid.NewGuid().ToString("N")),"uninstall rejects a reparse destination before traversing personal data");
            await Reject<IOException>(()=>{SetupPreferences.SaveSelection(Path.Combine(link,"settings.json"),"Cyan",true,false);return Task.CompletedTask;},"preference persistence refuses linked profile directories");
            check(!File.Exists(Path.Combine(data,"settings.json"))&&File.ReadAllText(Path.Combine(data,"index.sqlite"))=="personal index","reparse rejection leaves target profile untouched");
        }
        finally{if(Directory.Exists(link))Directory.Delete(link);}
    }
}

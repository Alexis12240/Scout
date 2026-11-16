using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;
using Scout.Shell;

internal static class TaskContractChecks
{
    internal static void Run(Action<bool,string> check,string executable,string legacy,string profile,string? actualTaskXmlPath=null)
    {
        const string sid="S-1-5-21-100-200-300-1001",otherSid="S-1-5-21-100-200-300-1002";
        var ns=ScoutStartupTask.Ns;
        string xml=ScoutStartupTask.CreateXml(sid,executable),name=ScoutStartupTask.Name(sid);
        check(ScoutStartupTask.IsOwned(xml,sid,new[]{executable}),"generated logon task has verifiable user, product and executable ownership");
        var document=XDocument.Parse(xml);
        var principal=document.Descendants(ns+"Principal").Single();
        check(principal.Element(ns+"UserId")!.Value==sid&&principal.Element(ns+"LogonType")!.Value=="InteractiveToken"&&principal.Element(ns+"RunLevel")!.Value=="LeastPrivilege","logon task uses own interactive user with limited privileges and no password");
        check(document.Descendants(ns+"LogonTrigger").Single().Element(ns+"UserId")!.Value==sid&&document.Descendants(ns+"Delay").Single().Value=="PT0S","logon trigger names the same user and has no artificial delay");
        check(document.Descendants(ns+"ExecutionTimeLimit").Single().Value=="PT0S"&&document.Descendants(ns+"AllowHardTerminate").Single().Value=="false","scheduler cannot terminate a long-running Scout after its default runtime limit");
        foreach(string setting in new[]{"DisallowStartIfOnBatteries","StopIfGoingOnBatteries","RunOnlyIfIdle","RunOnlyIfNetworkAvailable","WakeToRun"})
            check(document.Descendants(ns+setting).Single().Value=="false","logon startup has no unintended power/network/idle gate: "+setting);
        check(document.Descendants(ns+"Arguments").Single().Value=="--background"&&document.Descendants(ns+"Command").Single().Value==executable,"task directly launches the same background command as HKCU Run");
        check(name!=ScoutStartupTask.Name(otherSid)&&name!=ScoutStartupTask.Name(sid,profile),"task names are isolated by user SID and explicit data profile");
        check(ScoutStartupTask.Name(sid,profile)==ScoutStartupTask.Name(sid,profile.ToUpperInvariant()),"profile scope follows Windows case-insensitive path identity");
        check(ScoutStartupTask.Plan(null,false,sid,executable).Action==StartupRegistrationAction.None,"disabled preference does not create a task");
        check(ScoutStartupTask.Plan(xml,false,sid,executable).Action==StartupRegistrationAction.Delete,"turning startup off removes the owned scheduled task");
        check(ScoutStartupTask.Plan(ScoutStartupTask.CreateXml(sid,legacy),true,sid,executable).Action==StartupRegistrationAction.Conflict,"same task name cannot claim a different executable");
        check(ScoutStartupTask.Plan(ScoutStartupTask.CreateXml(sid,legacy),true,sid,executable,recognizedExecutables:new[]{executable,legacy}).Action==StartupRegistrationAction.Write,"setup can migrate only its explicit known legacy executable");
        string scoped=ScoutStartupTask.CreateXml(sid,executable,profile,true);
        check(ScoutStartupTask.IsOwned(scoped,sid,new[]{executable},profile)&&!ScoutStartupTask.IsOwned(scoped,sid,new[]{executable}),"custom profile and NTFS receipt are owned only within that exact profile");
        var mutations=new Dictionary<string,Action<XDocument>>{
            ["missing product source"]=d=>d.Descendants(ns+"Source").Single().Remove(),
            ["different ownership URI"]=d=>d.Descendants(ns+"URI").Single().Value="other",
            ["different principal"]=d=>d.Descendants(ns+"Principal").Single().Element(ns+"UserId")!.Value=otherSid,
            ["elevated principal"]=d=>d.Descendants(ns+"RunLevel").Single().Value="HighestAvailable",
            ["password principal"]=d=>d.Descendants(ns+"LogonType").Single().Value="Password",
            ["global logon"]=d=>d.Descendants(ns+"LogonTrigger").Single().Element(ns+"UserId")!.Remove(),
            ["another user's trigger"]=d=>d.Descendants(ns+"LogonTrigger").Single().Element(ns+"UserId")!.Value=otherSid,
            ["second trigger"]=d=>d.Descendants(ns+"Triggers").Single().Add(new XElement(ns+"BootTrigger")),
            ["second action"]=d=>d.Descendants(ns+"Actions").Single().Add(new XElement(ns+"Exec",new XElement(ns+"Command",executable))),
            ["custom arguments"]=d=>d.Descendants(ns+"Arguments").Single().Value="--unknown-option",
            ["custom working directory"]=d=>d.Descendants(ns+"WorkingDirectory").Single().Value=profile,
            ["foreign execution context"]=d=>d.Descendants(ns+"Actions").Single().SetAttributeValue("Context","other")};
        foreach(var mutation in mutations)
        {
            var modified=XDocument.Parse(xml);mutation.Value(modified);
            check(ScoutStartupTask.Plan(modified.ToString(),false,sid,executable).Action==StartupRegistrationAction.Conflict,"task deletion preserves "+mutation.Key);
        }
        check(!ScoutStartupTask.IsOwned("<!DOCTYPE Task [<!ENTITY x SYSTEM 'file:///secret'>]><Task>&x;</Task>",sid,new[]{executable}),"task XML parser rejects DTD/entity expansion");

        var store=new FakeStore();
        ScoutStartupIntegration.Apply(store,true,sid,executable);
        check(store.Run is null&&store.Tasks.ContainsKey(name),"enable registers one verified task without a duplicate Run entry");
        store.Run=ScoutStartupRegistration.CreateCommand(executable);
        ScoutStartupIntegration.Apply(store,true,sid,executable);
        check(store.Run is null&&store.Tasks.Count==1,"upgrade removes the owned legacy Run entry after verifying its task");
        ScoutStartupIntegration.Apply(store,false,sid,executable);
        check(store.Run is null&&store.Tasks.Count==0,"disable clears task and Run together without a permanent fallback");
        store=new FakeStore{Run="foreign entry"};
        Reject(()=>ScoutStartupIntegration.Apply(store,true,sid,executable));
        check(store.Mutations==0&&store.Run is string,"foreign Run entry prevents task registration before any mutation");
        store=new FakeStore();store.Tasks[name]=xml.Replace(ScoutStartupTask.Source,"Other product",StringComparison.Ordinal);
        Reject(()=>ScoutStartupIntegration.Apply(store,true,sid,executable));
        check(store.Mutations==0&&store.Run is null,"foreign task prevents Run changes before any mutation");
        store=new FakeStore{DisabledByWindows=true};
        Reject(()=>ScoutStartupIntegration.Apply(store,true,sid,executable));
        check(store.Mutations==0,"Windows-disabled startup is not bypassed with a new task");
        store=new FakeStore{Run=ScoutStartupRegistration.CreateCommand(executable),DisabledByWindows=true};store.Tasks[name]=xml;
        ScoutStartupIntegration.Apply(store,false,sid,executable);
        check(store.Run is null&&store.Tasks.Count==0,"off still removes both owned paths when Windows approval is disabled");
        store=new FakeStore{Run=ScoutStartupRegistration.CreateCommand(executable),FailNextRun=true};
        Reject(()=>ScoutStartupIntegration.Apply(store,true,sid,executable));
        check(store.Run is string&&store.Tasks.Count==0,"failed legacy Run removal restores it and rolls back the newly created scheduled task");
        store=new FakeStore{FailNextTaskAfterWrite=true};
        Reject(()=>ScoutStartupIntegration.Apply(store,true,sid,executable));
        check(store.Run is null&&store.Tasks.Count==0,"failed task verification after registration removes the attempted task");
        store=new FakeStore{Run=ScoutStartupRegistration.CreateCommand(executable),FailNextRun=true};store.Tasks[name]=xml;
        Reject(()=>ScoutStartupIntegration.Apply(store,false,sid,executable));
        check(store.Run is string&&store.Tasks[name]==xml,"failed disable restores the exact existing task and startup command");
        store=new FakeStore();
        Reject(()=>ScoutStartupIntegration.Apply(store,true,sid,executable,persist:()=>throw new IOException("settings locked")));
        check(store.Run is null&&store.Tasks.Count==0,"failed setup preference save leaves neither an orphan task nor a Run entry");
        store=new FakeStore{Run=ScoutStartupRegistration.CreateCommand(executable)};store.Tasks[name]=xml;store.Tasks["Raycast untouched"]="foreign";
        ScoutStartupIntegration.RemoveOwned(store,sid,executable);
        check(store.Run is null&&store.Tasks.Count==1&&store.Tasks.ContainsKey("Raycast untouched"),"uninstall removes only its exact owned task and Run entry");
        store=new FakeStore{Run=ScoutStartupRegistration.CreateCommand(legacy)};store.Tasks[name]=ScoutStartupTask.CreateXml(sid,legacy);
        ScoutStartupIntegration.RemoveOwned(store,sid,executable);
        check(store.Mutations==0,"uninstall preserves another executable's task and Run entry");

        if(OperatingSystem.IsWindows())
        {
            object? scheduler=null,definition=null;
            try
            {
                using var user=WindowsIdentity.GetCurrent();string currentSid=user.User!.Value;
                var normalized=XDocument.Parse(ScoutStartupTask.CreateXml(currentSid,executable));
                normalized.Descendants(ns+"RunLevel").Single().Remove();
                normalized.Descendants(ns+"LogonTrigger").Single().Element(ns+"UserId")!.Value=user.Name;
                check(ScoutStartupTask.IsOwned(normalized.ToString(),currentSid,new[]{executable}),"Windows-normalized current account trigger and omitted default LUA retain exact task ownership");
                var elevated=new XDocument(normalized);elevated.Descendants(ns+"Principal").Single().Add(new XElement(ns+"RunLevel","HighestAvailable"));
                check(!ScoutStartupTask.IsOwned(elevated.ToString(),currentSid,new[]{executable}),"normalized task never accepts an elevated principal");
                var grouped=new XDocument(normalized);grouped.Descendants(ns+"Principal").Single().Add(new XElement(ns+"GroupId","S-1-5-32-544"));
                check(!ScoutStartupTask.IsOwned(grouped.ToString(),currentSid,new[]{executable}),"normalized task never accepts a group principal");
                var wrongSid=new XDocument(normalized);wrongSid.Descendants(ns+"Principal").Single().Element(ns+"UserId")!.Value=otherSid;
                check(!ScoutStartupTask.IsOwned(wrongSid.ToString(),currentSid,new[]{executable}),"current account name does not authorize a principal with a different SID");
                var wrongAccount=new XDocument(normalized);wrongAccount.Descendants(ns+"LogonTrigger").Single().Element(ns+"UserId")!.Value=user.Name+"-other";
                check(!ScoutStartupTask.IsOwned(wrongAccount.ToString(),currentSid,new[]{executable}),"normalized task preserves another account without translating names or contacting a domain");
                check(!ScoutStartupTask.IsOwned(normalized.ToString(),otherSid,new[]{executable}),"current account alias cannot authorize a task for a different requested SID");
                if(actualTaskXmlPath is not null)
                {
                    string actualXml=File.ReadAllText(actualTaskXmlPath),actualExecutable=XDocument.Parse(actualXml).Descendants(ns+"Command").Single().Value;
                    check(ScoutStartupTask.IsOwned(actualXml,currentSid,new[]{actualExecutable}),"exported real Windows-normalized task retains exact current-user ownership (evidence file remains outside repository)");
                }
                string absentProfile=Path.Combine(profile,"read-only-absent-task-"+Guid.NewGuid().ToString("N"));
                using(var actualStore=new WindowsScoutStartupStore(currentSid,executable,absentProfile,null))
                    check(actualStore.ReadTask(ScoutStartupTask.Name(currentSid,absentProfile)) is null,"actual COM store treats a nonexistent task as absent even when interop maps HRESULT to FileNotFoundException");
                scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!);dynamic service=scheduler!;service.Connect();definition=service.NewTask(0);dynamic task=definition;
                task.XmlText=ScoutStartupTask.CreateXml(currentSid,executable,profile,true);
                check(ScoutStartupTask.IsOwned((string)task.XmlText,currentSid,new[]{executable},profile),"Windows Task Scheduler parses and round-trips the actual XML without registering any task");
                check((int)task.Principal.LogonType==3&&(int)task.Principal.RunLevel==0,"Windows COM resolves the task as InteractiveToken and LUA");
            }
            finally{if(definition is not null)Marshal.FinalReleaseComObject(definition);if(scheduler is not null)Marshal.FinalReleaseComObject(scheduler);}
        }
        void Reject(Action action){bool rejected=false;try{action();}catch(Exception error)when(error is InvalidOperationException or IOException){rejected=true;}check(rejected,"expected startup change failure remains visible");}
    }
    sealed class FakeStore:IScoutStartupStore
    {
        internal object? Run;
        internal Dictionary<string,string> Tasks=new();
        internal bool DisabledByWindows,FailNextRun,FailNextTaskAfterWrite;
        internal int Mutations;
        public bool IsRunDisabledByWindows()=>DisabledByWindows;
        public object? ReadRun()=>Run;
        public void WriteRun(object? value){Mutations++;if(FailNextRun){FailNextRun=false;throw new IOException("registry fixture");}Run=value;}
        public string? ReadTask(string name)=>Tasks.GetValueOrDefault(name);
        public void WriteTask(string name,string xml){Mutations++;Tasks[name]=xml;if(FailNextTaskAfterWrite){FailNextTaskAfterWrite=false;throw new IOException("task verification fixture");}}
        public void DeleteTask(string name){Mutations++;Tasks.Remove(name);}
    }
}

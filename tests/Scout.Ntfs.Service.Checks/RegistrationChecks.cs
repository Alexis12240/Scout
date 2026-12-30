using Scout.Ntfs.Service;

/// <summary>SCM switch and rollback of the NTFS service, against an in-memory SCM.</summary>
static class RegistrationChecks
{
    const string Name="ScoutNtfs-0123456789ABCDEF";
    const string Owner="S-1-5-21-1000-1000-1000-1001";
    const string NewDirectory=@"C:\Program Files\Scout NTFS\ScoutNtfs-0123456789ABCDEF\payload-0011223344556677";
    const string OldBinary="\"C:\\Program Files\\Scout NTFS\\ScoutNtfs-0123456789ABCDEF\\Scout.Ntfs.Service.exe\"";

    /// <summary>Minimal SCM model: one service with an ImagePath and a running flag.</summary>
    sealed class FakeScm:IServiceControl
    {
        public string? Image;
        public bool Running;
        public bool StuckRunning;
        public Func<string[],int?>? Override;
        public readonly List<string> Log=[];

        public int Run(string[] arguments)
        {
            Log.Add(string.Join(' ',arguments));
            if(Override?.Invoke(arguments) is int forced)
                return forced;
            switch(arguments[0])
            {
                case "create":
                    if(Image is not null)
                        return ScmError.ServiceExists;
                    Image=arguments[3];
                    return 0;
                case "config":
                    if(Image is null)
                        return ScmError.ServiceDoesNotExist;
                    Image=arguments[3];
                    return 0;
                case "start":
                    if(Image is null)
                        return ScmError.ServiceDoesNotExist;
                    if(Running)
                        return ScmError.ServiceAlreadyRunning;
                    Running=true;
                    return 0;
                case "stop":
                    if(!Running)
                        return ScmError.ServiceNotActive;
                    Running=StuckRunning;
                    return 0;
                case "delete":
                    if(Image is null)
                        return ScmError.ServiceDoesNotExist;
                    Image=null;
                    return 0;
                default:
                    return Image is null?ScmError.ServiceDoesNotExist:0;
            }
        }
        public string? ImagePath(string name)=>Image;
        public uint ProcessId(string name,bool runningOnly)=>Running?4242u:0u;
        public bool WaitUntil(Func<bool> condition,TimeSpan timeout)=>condition();
    }

    static bool Throws(Action action)
    {
        try{action();}
        catch(IOException){return true;}
        return false;
    }

    public static void Run(Action<bool,string> check)
    {
        string binary=ScmArguments.Binary(NewDirectory);
        check(binary=="\""+NewDirectory+"\\Scout.Ntfs.Service.exe\"","binPath is quoted around a path containing spaces");
        check(ScmArguments.Security(Owner)=="D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;LCRP;;;"+Owner+")","service DACL keeps owner at query-status and start only");
        check(ScmArguments.Create(Name,binary).SequenceEqual(["create",Name,"binPath=",binary,"start=","demand","DisplayName=",ScmArguments.DisplayName]),
            "create passes binPath as one argument, never re-split by a shell");
        check(ScmArguments.Configure(Name,binary).TakeLast(2).SequenceEqual(["start=","demand"]),"an update takes away the automatic start of an earlier version");

        // Fresh installation.
        var fresh=new FakeScm();
        new ServiceRegistration(fresh).Commit(Name,Owner,NewDirectory);
        check(fresh.Image==binary&&fresh.Running,"fresh installation registers the verified folder and starts it");
        check(fresh.Log.Any(l=>l.StartsWith("sdset "+Name,StringComparison.Ordinal))&&fresh.Log.Any(l=>l.StartsWith("failure "+Name,StringComparison.Ordinal))
            &&fresh.Log.Any(l=>l=="failureflag "+Name+" 1"),"fresh installation applies DACL and supervised recovery policy");

        // Update of a running service: one binPath switch, restart on the new folder.
        var update=new FakeScm{Image=OldBinary,Running=true};
        new ServiceRegistration(update).Commit(Name,Owner,NewDirectory);
        check(update.Image==binary&&update.Running&&update.Log.First()=="stop "+Name,"update stops, switches binPath and restarts on the new version");

        // Start failure after the switch restores the previous binPath and restarts it.
        var failedStart=new FakeScm{Image=OldBinary,Running=true};
        bool newStartRefused=false;
        failedStart.Override=arguments=>
        {
            if(arguments[0]=="start"&&failedStart.Image==binary)
            {
                newStartRefused=true;
                return 1053;
            }
            return null;
        };
        check(Throws(()=>new ServiceRegistration(failedStart).Commit(Name,Owner,NewDirectory))&&newStartRefused,"start failure of the new version is reported");
        check(failedStart.Image==OldBinary&&failedStart.Running,"failed update restores the previous binPath and restarts the previous service");

        // A new version that never reaches running also rolls back.
        var neverRuns=new FakeScm{Image=OldBinary,Running=false};
        neverRuns.Override=arguments=>arguments[0]=="start"&&neverRuns.Image==binary?0:null;
        check(Throws(()=>new ServiceRegistration(neverRuns).Commit(Name,Owner,NewDirectory))&&neverRuns.Image==OldBinary&&!neverRuns.Running,
            "version that never runs is rolled back; a previously stopped service stays stopped");

        // Failure while securing a freshly created entry removes that entry.
        var failedSecurity=new FakeScm{Override=arguments=>arguments[0]=="sdset"?5:null};
        check(Throws(()=>new ServiceRegistration(failedSecurity).Commit(Name,Owner,NewDirectory))&&failedSecurity.Image is null,
            "a created service that cannot be secured is deleted again");

        // A service that does not stop blocks the update before any SCM change.
        var stuck=new FakeScm{Image=OldBinary,Running=true,StuckRunning=true};
        check(Throws(()=>new ServiceRegistration(stuck).Commit(Name,Owner,NewDirectory))&&stuck.Image==OldBinary
            &&!stuck.Log.Any(l=>l.StartsWith("config",StringComparison.Ordinal)||l.StartsWith("create",StringComparison.Ordinal)),
            "a service that does not stop is never reconfigured");

        // Concurrent registration between lookup and create is handled as an update.
        var raced=new FakeScm();
        bool raceInjected=false;
        raced.Override=arguments=>
        {
            if(arguments[0]=="create"&&!raceInjected)
            {
                raceInjected=true;
                raced.Image=OldBinary;
                return ScmError.ServiceExists;
            }
            return null;
        };
        new ServiceRegistration(raced).Commit(Name,Owner,NewDirectory);
        check(raced.Image==binary&&raced.Running,"service registered concurrently is switched by config instead of failing");

        // Removal tolerates an absent service and never touches files.
        check(new ServiceRegistration(new FakeScm()).Remove(Name)==0,"removing an absent service succeeds");
        var installed=new FakeScm{Image=OldBinary,Running=true};
        check(new ServiceRegistration(installed).Remove(Name)==0&&installed.Image is null&&!installed.Running,"removal stops and deletes the registration");
    }
}

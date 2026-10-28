using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Text.Json;
using System.Management;
using Scout.Core;

if(args is ["--probe-ntfs",var probeReport]){NtfsProbe.Run(probeReport);return;}
if(args is ["--probe-ntfs-service",var serviceReport,var fixtureParent]){NtfsServiceProbe.Run(serviceReport,fixtureParent);return;}

if(args is ["--self-test"])
{
    string root=Path.Combine(Path.GetTempPath(),"Scout-maintenance-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);int checks=0;
    void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
    try
    {
        string source=Path.Combine(root,"source");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"settings.json"),"{}");
        string database=Path.Combine(source,"state.sqlite");
        using var live=new SqliteConnection($"Data Source={database};Pooling=False;Default Timeout=1");live.Open();
        using var command=live.CreateCommand();command.CommandText="PRAGMA journal_mode=WAL;CREATE TABLE data(value INTEGER);INSERT INTO data VALUES(7)";command.ExecuteNonQuery();
        Check(File.Exists(database+"-wal"),"fixture retains an actual live WAL before backup");bool verified=false;
        QuiescentBackup.Create(source,Path.Combine(root,"backup"),()=>
        {
            command.CommandText="INSERT INTO data VALUES(9)";bool blocked=false;try{command.ExecuteNonQuery();}catch(SqliteException error)when(error.SqliteErrorCode==5){blocked=true;}
            Check(blocked,"writer reservations prevent application writes during backup and exit callback");verified=true;
        });
        using(var snapshot=QuiescentBackup.Open(Path.Combine(root,"backup/state.sqlite"),true))
        {using var read=snapshot.CreateCommand();read.CommandText="SELECT sum(value) FROM data";Check((long)read.ExecuteScalar()! ==7,"standalone backup includes committed WAL data");}
        Check(verified&&File.ReadAllText(Path.Combine(root,"backup/settings.json"))=="{}","verified backup contains preserved settings before exit callback");
        command.CommandText="INSERT INTO data VALUES(11)";command.ExecuteNonQuery();Check(true,"original database remains writable after reservations are released");
        File.WriteAllText(Path.Combine(source,"broken.sqlite"),"not SQLite");bool called=false,rejected=false;
        try{QuiescentBackup.Create(source,Path.Combine(root,"failed"),()=>called=true);}catch(SqliteException){rejected=true;}
        Check(rejected&&!called,"invalid source prevents any residual-process termination callback");
        Console.WriteLine($"{checks} maintenance checks passed");
    }
    finally
    {
        SqliteConnection.ClearAllPools();string absolute=Path.GetFullPath(root);
        if(!absolute.StartsWith(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(absolute).StartsWith("Scout-maintenance-",StringComparison.Ordinal))throw new InvalidOperationException("Unsafe fixture cleanup path.");
        Directory.Delete(absolute,true);
    }
    return;
}

if(args is not ["--finish-requested-exit",var pidText,var executable,var sourceDirectory,var backupDirectory])
    throw new ArgumentException("Use --self-test or --finish-requested-exit <pid> <expected-exe> <source-data> <new-backup> after the user has requested Exit.");
int pid=int.Parse(pidText);string expected=Path.GetFullPath(executable);
using var residual=Process.GetProcessById(pid);DateTime start=residual.StartTime;
void Validate()
{
    residual.Refresh();
    if(residual.HasExited)return;
    if(residual.StartTime!=start||!string.Equals(residual.MainModule?.FileName,expected,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(expected).Equals("Scout.exe",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Residual process identity changed.");
}
List<(int Pid,DateTime Start,string Path)> OwnedModels(bool rejectOtherOwners)
{
    var result=new List<(int,DateTime,string)>();
    foreach(var model in Process.GetProcessesByName("llama-server"))using(model)
    {
        using var query=new ManagementObjectSearcher($"SELECT ParentProcessId,ExecutablePath FROM Win32_Process WHERE ProcessId={model.Id}");query.Options.Timeout=TimeSpan.FromSeconds(3);
        using var rows=query.Get();int? parent=null;string? modelPath=null;
        foreach(ManagementObject row in rows)using(row){parent=Convert.ToInt32(row["ParentProcessId"]);modelPath=row["ExecutablePath"] as string;}
        if(model.HasExited)continue;
        if(parent!=pid){if(rejectOtherOwners)throw new InvalidOperationException("A model belongs to another process; recovery stopped.");continue;}
        if(string.IsNullOrWhiteSpace(modelPath))throw new InvalidOperationException("Cannot verify owned model executable.");
        result.Add((model.Id,model.StartTime,modelPath));
    }
    return result;
}
Validate();OwnedModels(true);bool terminated=false;var stoppedModels=new List<int>();
QuiescentBackup.Create(Path.GetFullPath(sourceDirectory),Path.GetFullPath(backupDirectory),()=>
{
    Validate();var owned=OwnedModels(true);
    if(!residual.HasExited)
    {
        residual.Kill(entireProcessTree:false);
        if(!residual.WaitForExit(20000))throw new TimeoutException("Residual process did not exit.");terminated=true;
    }
    // Job-object cleanup normally retires the model. Also inspect the short
    // start/assign race; never terminate unrelated launched applications.
    foreach(var item in owned.Concat(OwnedModels(false)).DistinctBy(m=>m.Pid))
    {
        try
        {
            using var model=Process.GetProcessById(item.Pid);
            if(model.HasExited)continue;
            if(model.StartTime!=item.Start)throw new InvalidOperationException("Model process identity changed.");
            model.Kill(entireProcessTree:false);if(!model.WaitForExit(10000))throw new TimeoutException("Owned model did not exit.");stoppedModels.Add(item.Pid);
        }
        catch(ArgumentException){/* OS job cleanup already retired this PID. */}
    }
});
Console.WriteLine(JsonSerializer.Serialize(new{backup=Path.GetFullPath(backupDirectory),verified=true,residual_process=pid,residual_terminated_after_backup=terminated,owned_models_stopped=stoppedModels,personal_databases_replaced=false}));

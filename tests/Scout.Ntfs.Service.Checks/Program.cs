// Portable checks for the NTFS service component. Everything runs unelevated in
// fresh temporary folders: no SCM call, no Program Files write, no real service pipe.
int checks=0;
void Check(bool pass,string name)
{
    if(!pass)
        throw new Exception("FAIL "+name);
    checks++;
    Console.WriteLine("PASS "+name);
}

string root=Path.Combine(Path.GetTempPath(),"Scout-ntfs-service-checks-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    InstallerChecks.Run(root,Check);
    RetentionChecks.Run(root,Check);
    RegistrationChecks.Run(Check);
    await BrokerChecks.Run(root,Check);
    ProtocolChecks.Run(Check);
}
finally
{
    // Only the fixture created by this run is removed.
    try{Directory.Delete(root,true);}catch(IOException){}catch(UnauthorizedAccessException){}
}
Console.WriteLine(checks+" NTFS service checks passed");

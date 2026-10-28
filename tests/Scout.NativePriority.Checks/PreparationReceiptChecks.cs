using Scout.Core;
static class PreparationReceiptChecks
{
    public static void Run(string parent,Action<bool,string> check)
    {
        string folder=Path.Combine(parent,"setup-receipt"),file=Path.Combine(folder,"ntfs-preparation.json");Directory.CreateDirectory(folder);
        check(!NtfsPreparationReceipt.WasAttempted(file),"missing setup acknowledgement never suppresses normal first preparation");
        const string prepared="{\"SchemaVersion\":1,\"Product\":\"Scout\",\"AuthorizationAttempted\":true,\"Outcome\":\"Prepared\"}";
        File.WriteAllText(file,prepared);check(NtfsPreparationReceipt.WasAttempted(file),"app recognizes the installer's separate successful-authorization acknowledgement");
        File.WriteAllText(file,prepared.Replace("Prepared","Declined"));check(NtfsPreparationReceipt.WasAttempted(file),"dismissed setup UAC is acknowledged without pretending the NTFS component is ready");
        foreach(string invalid in new[]{prepared.Replace("\"Scout\"","\"Other\""),prepared.Replace("\"SchemaVersion\":1","\"SchemaVersion\":2"),prepared.Replace("true","false"),prepared.Replace("Prepared","Downloading"),"[]","{broken",prepared.Replace(":1",":\"1\"")})
        {File.WriteAllText(file,invalid);check(!NtfsPreparationReceipt.WasAttempted(file),"foreign unsupported or corrupt setup acknowledgement is ignored");}
        File.WriteAllText(file,new string(' ',4097)+prepared);check(!NtfsPreparationReceipt.WasAttempted(file),"oversized receipt cannot become an unbounded startup read");
        File.WriteAllText(file,prepared);string link=Path.Combine(folder,"linked.json");File.CreateSymbolicLink(link,file);
        check(!NtfsPreparationReceipt.WasAttempted(link),"setup acknowledgement cannot be read through a symbolic link");File.Delete(link);
        string child=Path.Combine(folder,"linked-folder");Directory.CreateSymbolicLink(child,folder);
        check(!NtfsPreparationReceipt.WasAttempted(Path.Combine(child,"ntfs-preparation.json")),"ancestor link cannot redirect startup acknowledgement to another data scope");Directory.Delete(child);
        check(File.ReadAllText(file)==prepared,"reading acknowledgement neither patches preferences nor modifies its receipt");
    }
}

using System.Xml.Linq;
using Scout.Shell;

internal static class ReminderTaskChecks
{
    internal static void Run(Action<bool,string> check,string executable,string other,string profile)
    {
        const string sid="S-1-5-21-100-200-300-1001",otherSid="S-1-5-21-100-200-300-1002";
        var ns=ScoutStartupTask.Ns;var at=new DateTime(2026,12,30,1,5,30,DateTimeKind.Utc);
        string xml=ScoutReminderTask.CreateXml(sid,executable,at,false),alarm=ScoutReminderTask.CreateXml(sid,executable,at,true);
        var task=XDocument.Parse(xml);
        check(task.Descendants(ns+"StartBoundary").Count()==3&&task.Descendants(ns+"StartBoundary").All(one=>one.Value=="2026-12-30T01:05:30Z"),"reminder: no trigger opens Scout before its hour, which a change of clock does not move");
        check(task.Descendants(ns+"EndBoundary").All(one=>one.Value=="2027-01-29T01:05:30Z")&&task.Descendants(ns+"StartWhenAvailable").Single().Value=="true","reminder: a missed one is made up for, within a month");
        check(task.Descendants(ns+"LogonTrigger").Single().Element(ns+"UserId")!.Value==sid&&task.Descendants(ns+"SessionStateChangeTrigger").Single().Element(ns+"UserId")!.Value==sid,"reminder: only the user's own return counts");
        check(task.Descendants(ns+"WakeToRun").Single().Value=="false"&&XDocument.Parse(alarm).Descendants(ns+"WakeToRun").Single().Value=="true","reminder: only an alarm wakes the computer");
        check(task.Descendants(ns+"Arguments").Single().Value=="--background"&&task.Descendants(ns+"RunLevel").Single().Value=="LeastPrivilege"&&task.Descendants(ns+"LogonType").Single().Value=="InteractiveToken","reminder: Scout opens hidden, without privileges or a password");
        foreach(string gate in new[]{"DisallowStartIfOnBatteries","StopIfGoingOnBatteries","RunOnlyIfIdle","RunOnlyIfNetworkAvailable"})
            check(task.Descendants(ns+gate).Single().Value=="false","reminder: nothing else holds it back: "+gate);
        check(!XDocument.Parse(ScoutReminderTask.CreateXml(sid,executable,at,false,sessions:false)).Descendants(ns+"LogonTrigger").Any(),"reminder: without the session triggers the hour is still there");
        string name=ScoutReminderTask.Name(sid,false);
        check(new[]{ScoutReminderTask.Name(sid,true),ScoutReminderTask.Name(otherSid,false),ScoutReminderTask.Name(sid,false,profile),ScoutStartupTask.Name(sid)}.All(one=>one!=name),"reminder: alarm, user and profile have a task of their own");
        check(ScoutReminderTask.IsOwned(xml,sid,false)&&ScoutReminderTask.IsOwned(xml,sid,false,null,executable)&&!ScoutReminderTask.IsOwned(xml,sid,false,null,other),"reminder: uninstalling removes only the task that opens that Scout");
        check(!ScoutReminderTask.IsOwned(xml,sid,true)&&!ScoutReminderTask.IsOwned(xml,otherSid,false)&&!ScoutReminderTask.IsOwned(xml,sid,false,profile)&&ScoutReminderTask.IsOwned(ScoutReminderTask.CreateXml(sid,executable,at,false,profile),sid,false,profile),"reminder: kind, user and profile have to match");
        foreach(var (what,change) in new (string,Action<XDocument>)[]{("another product",d=>d.Descendants(ns+"Source").Single().Value="Other"),("another program",d=>d.Descendants(ns+"Command").Single().Value=Path.Combine(Path.GetDirectoryName(executable)!,"Other.exe")),("other arguments",d=>d.Descendants(ns+"Arguments").Single().Value="--other"),("a second action",d=>d.Descendants(ns+"Actions").Single().Add(new XElement(ns+"Exec"))),("privileges",d=>d.Descendants(ns+"RunLevel").Single().Value="HighestAvailable")})
        {
            var changed=XDocument.Parse(xml);change(changed);
            check(!ScoutReminderTask.IsOwned(changed.ToString(),sid,false),"reminder: left alone with "+what);
        }
        check(!ScoutReminderTask.IsOwned("<!DOCTYPE Task [<!ENTITY x SYSTEM 'file:///secret'>]><Task>&x;</Task>",sid,false),"reminder: no outside entities are read");
    }
}

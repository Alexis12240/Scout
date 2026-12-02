using Scout;
using Scout.Core;

static class ResultPublisherChecks
{
    sealed record Row(string Path,string Group,string Kind,string Title="");

    static readonly Dictionary<string,int> Ranks=new()
    {
        [ResultGroups.Calculator]=-2,[ResultGroups.BestMatch]=-1,[ResultGroups.Pinned]=1,[ResultGroups.Applications]=3,
        [ResultGroups.Documents]=10,[ResultGroups.Web]=90,
    };
    static readonly IComparer<string> GroupOrder=Comparer<string>.Create((a,b)=>
    {
        int order=Ranks.GetValueOrDefault(a,5).CompareTo(Ranks.GetValueOrDefault(b,5));
        return order!=0?order:StringComparer.Ordinal.Compare(a,b);
    });

    static string Url(string query)=>"https://www.google.com/search?q="+Uri.EscapeDataString(query);

    static ResultPublisher<Row> Create()=>new(
        new(r=>r.Path,r=>r.Group,r=>r.Kind,(a,b)=>a==b),
        query=>new Row(Url(query),ResultGroups.Web,HitKinds.Web,"web:"+query));

    static ResultQuery All(string text,int root=0)=>new(SearchModes.All,root,text);

    internal static void Run(Action<bool,string> check)
    {
        var publisher=Create();
        var app=new Row("C:\\Apps\\Editor.lnk",ResultGroups.Applications,HitKinds.App);
        var doc=new Row("C:\\Docs\\informe.pdf",ResultGroups.Documents,HitKinds.File);
        var duplicate=new Row("c:\\docs\\INFORME.pdf",ResultGroups.Documents,HitKinds.File,"later");
        var pinned=new Row("C:\\Docs\\informe.pdf",ResultGroups.Pinned,HitKinds.File,"pinned");
        var calc=new Row("calc:2+2",ResultGroups.Calculator,HitKinds.Command);

        var plan=publisher.Plan([doc,app,duplicate,pinned,calc],All("informe"),GroupOrder,null);
        check(plan.Items.Select(r=>r.Group).SequenceEqual([ResultGroups.Calculator,ResultGroups.Pinned,ResultGroups.Applications,ResultGroups.Web]),"results: rows follow the group order with the web search last");
        check(plan.Items.Count(r=>r.Path.Equals(doc.Path,StringComparison.OrdinalIgnoreCase))==1&&plan.Items[1]==pinned,"results: one row per path, case-insensitive, keeping the best-ranked group");
        check(plan.QueryChanged&&plan.Query.Key==SearchModes.All+"|0|informe"&&publisher.QueryKey==plan.Query.Key,"results: the first publication of a query records it as current");
        check(plan.LocalCount==3&&plan.DocumentCount==1&&plan.HasWeb&&!plan.NoLocal,"results: local, document and web counts describe the ordered rows");

        var staleWeb=new Row(Url("informe"),ResultGroups.Web,HitKinds.Web,"stale");
        var webPlan=publisher.Plan([staleWeb,doc],All("informe"),GroupOrder,null);
        check(webPlan.Items.Count(r=>r.Kind==HitKinds.Web)==1&&webPlan.Items[^1].Title=="web:informe","results: an existing web row for the query is replaced by the trailing one");
        check(!webPlan.QueryChanged,"results: the same mode, root and text is not a new query");

        var filesPlan=Create().Plan([doc],new(SearchModes.Files,0,"informe"),GroupOrder,null);
        var emptyPlan=Create().Plan([app],All(""),GroupOrder,null);
        check(!filesPlan.HasWeb&&!emptyPlan.HasWeb,"results: no web row outside the All mode or for an empty query");

        var noLocal=Create().Plan([],All("zzz"),GroupOrder,null);
        check(noLocal.NoLocal&&noLocal.LocalCount==0,"results: a query with only the web row has no local result");
        check(!Create().Plan([],new(SearchModes.Web,0,"zzz"),GroupOrder,null).NoLocal&&!Create().Plan([],All(""),GroupOrder,null).NoLocal,"results: web mode and the empty query never report missing local results");

        publisher=Create();
        var first=publisher.Plan([app,doc],All("e"),GroupOrder,null);
        (bool changed,Row? selection)=publisher.Apply(first);
        check(changed&&selection==app&&publisher.Visible.SequenceEqual(first.Items)&&publisher.Publications==1&&publisher.Changes==1,"results: applying a plan fills the visible list and selects the first row");
        (changed,selection)=publisher.Apply(publisher.Plan([app,doc],All("e"),GroupOrder,app));
        check(!changed&&publisher.Publications==2&&publisher.Changes==1,"results: an identical publication counts as published but not changed");

        check(publisher.NoteSelectionChanged()&&publisher.UserSelected,"results: a selection outside a publication is the user's");
        var refreshed=publisher.Plan([app,doc,new Row("C:\\Docs\\nuevo.txt",ResultGroups.Documents,HitKinds.File)],All("e"),GroupOrder,doc);
        (_,selection)=publisher.Apply(refreshed);
        check(refreshed.Retained==doc&&selection==doc,"results: the user's choice survives a refresh of the same query");
        var other=publisher.Plan([app,doc],All("ed"),GroupOrder,doc);
        (_,selection)=publisher.Apply(other);
        check(other.QueryChanged&&other.Retained is null&&selection==app,"results: a new query selects its first row again");

        publisher.ResetUserSelection();
        var sameQuery=publisher.Plan([app,doc],All("ed"),GroupOrder,doc);
        check(sameQuery.Retained is null,"results: typing resets the user's choice");

        using(publisher.BeginReconcile())
        {
            check(publisher.Reconciling&&!publisher.NoteSelectionChanged()&&!publisher.UserSelected,"results: selection changes made while reconciling are not the user's");
        }
        check(!publisher.Reconciling,"results: reconciliation ends with its scope");

        var visible=publisher.Visible;
        publisher.Apply(publisher.Plan([doc],All("ed"),GroupOrder,null));
        check(ReferenceEquals(visible,publisher.Visible)&&publisher.Visible.Count==2&&publisher.Visible[0]==doc&&publisher.Visible[1].Kind==HitKinds.Web,"results: the visible collection is reconciled in place, never replaced");

        var cmdPublisher=new ResultPublisher<Row>(
            new(r=>r.Path,r=>r.Group,r=>r.Kind,(a,b)=>a==b,r=>r.Title),
            query=>new Row(Url(query),ResultGroups.Web,HitKinds.Web,"web:"+query));
        var cmdRow=new Row("cmd:hibernate",ResultGroups.Commands,HitKinds.Command,"Hibernar");
        var lateHiberDoc=new Row("C:\\Docs\\hiber.txt",ResultGroups.BestMatch,HitKinds.File,"hiber.txt");
        var (_,stage1Sel)=cmdPublisher.Apply(cmdPublisher.Plan([cmdRow],All("hiber"),GroupOrder,null));
        check(stage1Sel==cmdRow,"results: command is selected at index 0 in stage 1");
        var hiberPlan=cmdPublisher.Plan([cmdRow,lateHiberDoc],All("hiber"),GroupOrder,stage1Sel);
        var (_,stage2Sel)=cmdPublisher.Apply(hiberPlan);
        check(stage2Sel==cmdRow,"results: late exact-stem file does not steal selection from command with system intent");

        var appRow=new Row("C:\\Apps\\VisualStudioCode.lnk",ResultGroups.Applications,HitKinds.App,"Visual Studio Code");
        var latePartialDoc=new Row("C:\\Docs\\visual_notes.pdf",ResultGroups.BestMatch,HitKinds.File,"visual_notes.pdf");
        var (_,appStage1)=cmdPublisher.Apply(cmdPublisher.Plan([appRow],All("visual"),GroupOrder,null));
        var (_,appStage2)=cmdPublisher.Apply(cmdPublisher.Plan([appRow,latePartialDoc],All("visual"),GroupOrder,appStage1));
        check(appStage2==appRow,"results: late non-exact document does not steal selection from app at index 0");

        var weakAppRow=new Row("C:\\Apps\\Presto.lnk",ResultGroups.Applications,HitKinds.App,"Presto");
        var exactPresupuestoDoc=new Row("C:\\Docs\\Presupuesto.xlsx",ResultGroups.BestMatch,HitKinds.File,"Presupuesto.xlsx");
        var (_,weakAppStage1)=cmdPublisher.Apply(cmdPublisher.Plan([weakAppRow],All("presupuesto"),GroupOrder,null));
        var (_,exactDocStage2)=cmdPublisher.Apply(cmdPublisher.Plan([weakAppRow,exactPresupuestoDoc],All("presupuesto"),GroupOrder,weakAppStage1));
        check(exactDocStage2==exactPresupuestoDoc,"results: exact filename match with strictly higher BestMatch score and no system intent can take selection");
    }
}

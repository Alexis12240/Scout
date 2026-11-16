using Microsoft.Data.Sqlite;
using Scout.Core;

static class ProjectRankingChecks
{
    internal static void Run(Action<bool,string> check)
    {
        Hit H(int n)=>new("nebula_protocol.h",$"C:/fixtures/revision-{n}/nebula_protocol.h","fixture","different version "+n,"Archivo");
        var code=Enumerable.Range(0,12).Select(H).ToArray();
        var report=new Hit("nebula_z_overview.pdf","C:/fixtures/nebula_z_overview.pdf","fixture","project evidence","Archivo");
        var mixed=HybridSearch.Fuse("nebula",code,code.Append(report).ToArray(),code.Select(h=>new SemanticHit(h,1)).ToArray());
        check(mixed.Take(2).Any(h=>h.Hit.Path==report.Path),"project query diversifies repeated names without a format preference");
        check(mixed.Count==13&&mixed.Select(h=>h.Hit.Path).Distinct().Count()==13,"same-name versions remain separate accessible results");
        check(mixed.Where(h=>h.Hit.Title=="nebula_protocol.h").Select(h=>h.Hit.Preview).Distinct().Count()==12,"different contents and their evidence are never merged by filename");
        var exact=HybridSearch.Fuse("nebula_protocol.h",[report],code,[new(report,1)]);
        check(exact.Take(12).All(h=>h.Hit.Title=="nebula_protocol.h"),"explicit full filename preserves all matching locations ahead of unrelated content");
        var repeat=HybridSearch.Fuse("nebula",code,code.Append(report).ToArray(),code.Select(h=>new SemanticHit(h,1)).ToArray());
        check(mixed.SequenceEqual(repeat),"diversified ranking is deterministic and retains source ranks and RRF scores");
        var revisions=Enumerable.Range(1,12).Select(i=>new Hit($"nebula_dashboard_v{i:D2}.py",$"C:/fixtures/nebula_dashboard_v{i:D2}.py","fixture","version "+i,"Archivo")).ToArray();
        var series=HybridSearch.Fuse("nebula",revisions,revisions.Append(report).ToArray(),revisions.Select(h=>new SemanticHit(h,1)).ToArray());
        check(series.Take(2).Any(h=>h.Hit.Path==report.Path)&&series.Count==13,"version series diversifies broad queries while retaining every distinct file");
        check(DocumentNameRanking.Family("main.c")==DocumentNameRanking.Family("main.h")&&DocumentNameRanking.Family("sensor_32.c")!=DocumentNameRanking.Family("sensor_64.c"),"alternate formats share presentation series but meaningful numbers remain distinct");
        check(DocumentNameRanking.Score("nebula_documentation.txt","nebula")>DocumentNameRanking.Score("unrelated.txt","nebula"),"document names do not inherit launcher auxiliary-tool penalties");
        foreach(var (project,extension,marker) in new[]{("quartz","pdf","v"),("atlas","md","rev"),("tulip","txt","version"),("delta","docx","revision")})
        {
            Hit Revision(int n)=>new($"{project}_manual_{marker}{n}.{extension}",$"C:/fixtures/{project}/{n}.{extension}","fixture","independent content "+n,"Archivo");
            var older=Revision(1);var newest=Revision(9);var agreement=Revision(5);
            var padding=Enumerable.Range(10,28).Select(Revision).ToArray();
            var lexical=new[]{newest,agreement}.Concat(padding).Append(older).ToArray();
            var semantic=new[]{older,agreement}.Concat(padding).Append(newest).Select(h=>new SemanticHit(h,0)).ToArray();
            var general=HybridSearch.Fuse("domain shapes",lexical,[],semantic);
            check(general.Take(3).Any(h=>h.Hit.Path==older.Path),project+": older semantic head remains visible among many newer versions");
            check(general.Take(3).Any(h=>h.Hit.Path==newest.Path),project+": independent lexical head remains visible without a recency boost");
            check(general.Count==lexical.Length&&general.Single(h=>h.Hit.Path==older.Path).LexicalRank==lexical.Length,project+": every revision and original source rank retained");
            var reversed=HybridSearch.Fuse("domain shapes",lexical.Reverse().ToArray(),[],semantic.Reverse().ToArray());
            check(reversed.Take(3).Any(h=>h.Hit.Path==older.Path)&&reversed.Take(3).Any(h=>h.Hit.Path==newest.Path),project+": source relevance can favor either end of the version series");
            check(HybridSearch.Fuse(older.Title,lexical,[older],semantic).First().Hit.Path==older.Path,project+": requested old filename stays ahead of other revisions");
        }
        check(DocumentNameRanking.Version("sample_v01.002.pdf")=="1.2"&&DocumentNameRanking.Version("sample_REV00.txt")=="0"&&DocumentNameRanking.Version("sensor_32.c") is null,"explicit revision labels normalize without interpreting sensor numbers or ordering releases");
        check(DocumentNameRanking.Family("sample_REV00.pdf")==DocumentNameRanking.Family("sample_revision02.md"),"explicit revision markers work across formats");
        var sharedA=new Hit("orbit_v1.pdf","C:/a/orbit_v1.pdf","fixture","copy A","Archivo");
        var sharedB=sharedA with{Path="C:/b/orbit_v1.pdf",Preview="copy B"};
        var otherVersion=sharedA with{Title="orbit_v2.pdf",Path="C:/c/orbit_v2.pdf"};
        var unrelated=sharedA with{Title="other.pdf",Path="C:/d/other.pdf"};
        var fillers=Enumerable.Range(0,28).Select(i=>new Hit("orbit_v"+(i+10)+".pdf","C:/padding/"+i+".pdf","fixture","padding","Archivo")).ToArray();
        var duplicateHeads=HybridSearch.Fuse("orbital measurements",new[]{otherVersion,sharedA,unrelated}.Concat(fillers).Append(sharedB).ToArray(),[],new[]{sharedB,sharedA}.Concat(fillers).Append(otherVersion).Select(h=>new SemanticHit(h,0)).ToArray());
        check(duplicateHeads.Take(3).Count(h=>h.Hit.Title==sharedA.Title)==1,"a different source head cannot exempt another location of an already displayed filename");
        check(Math.Abs(duplicateHeads.Single(h=>h.Hit.Path==sharedA.Path).Score-2.0/62)<1e-12,"source-head protection leaves the original RRF score unchanged");
        var folder=Path.Combine(Path.GetTempPath(),"ScoutProjectRanking-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try
        {
            var database=Path.Combine(folder,"index.sqlite");var store=new IndexStore(database);store.ConfigureAccess([folder]);
            using(var db=new SqliteConnection("Data Source="+database))
            {
                db.Open();using var insert=db.CreateCommand();
                insert.CommandText="INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,$n,$root,1,1,$b,1,'.txt')";
                insert.Parameters.AddWithValue("$p","");insert.Parameters.AddWithValue("$n","");insert.Parameters.AddWithValue("$root",folder);insert.Parameters.AddWithValue("$b","");
                void Add(string path,string body,bool present=true)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);if(present)File.WriteAllText(path,body);
                    insert.Parameters["$p"].Value=path;insert.Parameters["$n"].Value=Path.GetFileName(path);insert.Parameters["$b"].Value=body;insert.ExecuteNonQuery();
                }
                for(int i=0;i<120;i++)Add(Path.Combine(folder,"revision-"+i,"nebula_protocol.h"),"nebula version "+i);
                Add(Path.Combine(folder,"nebula_z_overview.pdf"),string.Concat(Enumerable.Repeat("nebula project overview ",3000)));
                Add(Path.Combine(folder,"nebula_a.pdf"),"nebula",false);
                var names=store.SearchNames("nebula");
                // The name budget is the caller's page limit (default 100 since 0.13.5).
                check(names.Count==100&&names.Any(h=>h.Title=="nebula_z_overview.pdf"),"repeated filenames cannot consume the whole name candidate budget before a long document");
                check(store.SearchNames("nebula",limit:10).Any(h=>h.Title=="nebula_z_overview.pdf"),"distinct family admission also holds under a small caller budget");
                check(names.All(h=>h.Title!="nebula_a.pdf"),"inaccessible name candidates do not consume an admitted family");
                check(store.SearchNames("nebula_protocol.h").Count==100&&store.SearchNames("nebula_protocol.h",limit:7).Count==7,"exact filename keeps the existing bounded location search");
                using var update=db.CreateCommand();update.CommandText="UPDATE files SET body=CASE WHEN name='nebula_protocol.h' THEN $large ELSE 'tiny' END";
                update.Parameters.AddWithValue("$large",new string('x',10000));update.ExecuteNonQuery();
                check(store.SearchNames("nebula").Select(h=>h.Path).SequenceEqual(names.Select(h=>h.Path)),"name ranking is independent of stored body length");
            }
            var readOnly=new IndexStore(database,readOnly:true);readOnly.ConfigureAccess([]);bool refused=false;
            try{readOnly.RemoveExcludedDerivativesAsync().GetAwaiter().GetResult();}catch(SqliteException ex)when(ex.SqliteErrorCode==8){refused=true;}
            check(refused&&store.Count()==122,"read-only lexical inspection refuses derivative deletion and preserves rows");
            var semanticPath=Path.Combine(folder,"semantic.sqlite");var semantic=new SemanticStore(semanticPath);
            var document=new IndexedDocument(Path.Combine(folder,"fixture.txt"),"fixture",folder,1,1);
            semantic.Put(document,"fixture",["original"],[new float[]{1,0}],2);
            var semanticReadOnly=new SemanticStore(semanticPath,readOnly:true);refused=false;
            try{semanticReadOnly.Put(document,"fixture",["changed"],[new float[]{0,1}],2);}catch(SqliteException ex)when(ex.SqliteErrorCode==8){refused=true;}
            check(refused&&semanticReadOnly.State().Chunks==1,"read-only semantic inspection refuses vector writes");
            var absent=Path.Combine(folder,"absent","index.sqlite");refused=false;
            try{new IndexStore(absent,readOnly:true).Count();}catch(SqliteException){refused=true;}
            check(refused&&!Directory.Exists(Path.GetDirectoryName(absent)),"read-only inspection cannot create a missing profile directory");
        }
        finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
    }
}

using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>What programs leave on the disk goes after what a person keeps, and is still there when asked for.</summary>
static class FileUseChecks
{
    internal static void Run(Action<bool,string> check)
    {
        string[] mine=[@"C:\Users\ana\Documents\boda.docx",@"D:\Fotos\boda.HEIC",@"C:\code\app\Program.cs",@"C:\Users\ana\Downloads\boda.zip",@"E:\planos\pieza.sldprt",@"C:\notas\licencias de obra.pdf",@"C:\Windows 11 trucos\notas.txt"];
        string[] programs=[@"C:\Users\ana\AppData\Roaming\X\boda.txt",@"C:\Program Files\X\readme.txt",@"C:\juego\boda.pak",@"C:\juego\boda.dat",@"C:\juego\boda",@"C:\x\LICENSE.txt",@"C:\x\locales\es.txt",@"C:\Windows\boda.png",@"C:\x\settings.json",@"C:\x\boda.log"];
        check(!mine.Any(p=>FileUse.IsProgramFile(p)),"documents, photos, projects and plans are the person's: "+string.Join(", ",mine.Where(p=>FileUse.IsProgramFile(p))));
        check(programs.All(p=>FileUse.IsProgramFile(p)),"data, caches, licenses and languages are the programs': "+string.Join(", ",programs.Where(p=>!FileUse.IsProgramFile(p))));

        const string temp=@"C:\Users\ana\AppData\Local\Temp\Obra";
        check(FileUse.IsProgramFile(temp+@"\boda.txt")&&!FileUse.IsProgramFile(temp+@"\boda.txt",temp)&&!FileUse.IsProgramFile(temp+@"\boda.txt","Obra")&&FileUse.IsProgramFile(temp+@"\boda.log",temp)&&FileUse.IsProgramFile(temp+@"\cache\boda.txt",temp)
            &&FileUse.IsProgramFile(@"C:\Users\ana\AppData\Roaming\X\boda.txt","ana")&&FileUse.IsProgramFile(@"C:\Windows\boda.png",@"C:\"),"a folder chosen by the person is theirs wherever it is, and what programs leave below it is not");
        check(!FileUse.IsProgramFile(@"C:\Users\ana\AppData\Local\Packages\Chat\LocalState\shared\transfers\2026-12\boda.pdf","ana")&&FileUse.IsProgramFile(@"C:\Users\ana\AppData\Local\Packages\Chat\LocalState\boda.pdf","ana"),"a document received in a chat is the person's, though it lives in AppData");

        Hit H(string path,string text="")=>new(path[(path.LastIndexOf('/')+1)..],path,"C:/x",text,HitKinds.File);
        var data=Enumerable.Range(0,30).Select(i=>H($"C:/x/app{i}/boda_{i}.pak","boda")).ToArray();
        var photo=H("C:/x/fotos/boda en la playa.jpg");var letter=H("C:/x/cartas/invitacion.docx","los esperamos a la boda");
        var fused=HybridSearch.Fuse("boda",data.Append(letter).ToArray(),data.Append(photo).ToArray(),data.Select(h=>new SemanticHit(h,.9f)).ToArray());
        check(fused.Take(2).Select(h=>h.Hit.Path).Order().SequenceEqual(new[]{letter.Path,photo.Path}.Order())&&fused.Count==32,"thirty files of programs do not hide a photo and a letter, and none is lost");
        check(HybridSearch.Fuse("boda_3.pak",data.Append(letter).ToArray(),data.Append(photo).ToArray()).First().Hit.Path==data[3].Path,"typing the extension brings that file first");
        var config=H("C:/x/app/settings.json");
        check(HybridSearch.Fuse("settings.json",[letter],[photo,config]).First().Hit.Path==config.Path,"the exact name of a data file brings it first");

        var word=H("C:/x/app/boda.json");
        check(HybridSearch.Fuse("boda",[],[word,photo]).First().Hit.Path==photo.Path,"one loose word is not asking for the data file called like that");
        var admits=FileUse.Meant("boda",false,_=>true);
        check(admits(photo.Path)&&!admits(word.Path)&&FileUse.Meant("boda",true,_=>true)(word.Path)&&FileUse.Meant("boda .json",false,_=>true)(word.Path)&&!FileUse.Meant("boda",true,_=>false)(photo.Path),"the search by meaning keeps its places for the person, except with a filter, and permissions still rule");

        // One plain word: the meaning counts, and a file with that name still leads.
        var pets=H("C:/x/vacunas de Luna.pdf","cartilla de la veterinaria");var named=H("C:/x/perro.docx","otra cosa");
        var said=Enumerable.Range(0,6).Select(i=>H($"C:/x/tareas/lista{i}.txt","pasear al perro")).ToArray();
        SemanticHit S(Hit hit,double standout)=>new(hit,(float)(.3+standout/20)){Standout=standout};
        var meaning=new[]{S(pets,6),S(named,2)}.Concat(said.Select((h,i)=>S(h,-.5-i*.1))).ToArray();
        var animal=HybridSearch.Fuse("perro",said,[named],meaning).Select(h=>h.Hit.Path).ToList();
        check(animal.IndexOf(named.Path)<2&&animal.IndexOf(pets.Path)<2,"one word finds what it means above the files that only mention it: "+string.Join(", ",animal.Take(3)));

        var album=H("C:/x/fotos/boda.jpg");
        var best=LauncherSelection.BestMatch("boda",[],[],[],[H("C:/x/app/boda.log"),album]);
        check(best?.Hit.Path==album.Path,"the best match is not a file of a program: "+best?.Hit.Path);
        Folders(check);
        Stored(check);
    }

    /// <summary>A program installed anywhere is recognized by what surrounds its texts, and the person's folders are not.</summary>
    static void Folders(Action<bool,string> check)
    {
        const string root=@"D:\Cosas";
        IEnumerable<string> Many(string folder,string extension,int count)=>Enumerable.Range(0,count).Select(i=>$@"{folder}\f{i}{extension}");
        var paths=new List<string>{root+@"\Editor\editor.exe",root+@"\Editor\manual.pdf",root+@"\Editor\ayuda\es\boda.html",root+@"\Kart\saves\boda.csv",root+@"\Kart\saves\boda.docx",
            root+@"\Downloads\setup.exe",root+@"\Downloads\boda.txt",root+@"\suelto.exe",root+@"\boda.txt",root+@"\miapp\app.csproj",root+@"\miapp\app.exe",root+@"\miapp\boda.md",root+@"\Pocos\boda.txt",root+@"\Pocos\a.dat"};
        foreach(var folder in new[]{@"\Editor",@"\Downloads",@"\miapp",""})paths.AddRange(Many(root+folder,".dll",4));
        paths.AddRange(Many(root+@"\Kart\saves",".dat",20));
        var map=ProgramFolderMap.From(paths,[root]);
        string[] programs=[@"\Editor\ayuda\es\boda.html",@"\Kart\saves\boda.csv"],mine=[@"\Editor\manual.pdf",@"\Kart\saves\boda.docx",@"\Downloads\boda.txt",@"\boda.txt",@"\miapp\boda.md",@"\Pocos\boda.txt"];
        check(programs.All(p=>map.Holds(root+p))&&!mine.Any(p=>map.Holds(root+p)),"texts that live with a program are its own, and letters, downloads and projects are not: "+string.Join(", ",mine.Where(p=>map.Holds(root+p)).Concat(programs.Where(p=>!map.Holds(root+p)))));
        var before=FileUse.ProgramFolderMap;
        try
        {
            FileUse.ProgramFolderMap=map;
            Hit H(string path)=>new(path[(path.LastIndexOf('\\')+1)..],root+path,"Cosas","boda",HitKinds.File);
            var help=H(programs[0]);var letter=H(mine[1]);
            check(HybridSearch.Fuse("boda",[help,letter],[help]).First().Hit.Path==letter.Path&&!FileUse.Meant("boda",false,_=>true)(help.Path),"the help page of a program goes after the person's letter");
        }
        finally{FileUse.ProgramFolderMap=before;}
        // Source code has a bit of everything: one plain word finds the note that means it.
        Hit C(string name)=>new(name,"C:/x/"+name,"C:/x","",HitKinds.File);
        var found=HybridSearch.Fuse("mole",[],[],[new SemanticHit(C("Cristal.cs"),.7f){Standout=2.4},new SemanticHit(C("receta.txt"),.69f){Standout=2.2}]);
        check(found.First().Hit.Title=="receta.txt"&&found.Count==2,"one plain word does not bring source code before a note that means the same");
    }

    static void Stored(Action<bool,string> check)
    {
        var folder=Path.Combine(Path.GetTempPath(),"ScoutFileUse-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try
        {
            var database=Path.Combine(folder,"index.sqlite");var store=new IndexStore(database);store.ConfigureAccess([folder]);
            using(var db=new SqliteConnection("Data Source="+database))
            {
                db.Open();using var insert=db.CreateCommand();
                insert.CommandText="INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,$n,$root,1,1,$b,1,$e)";
                foreach(var name in new[]{"$p","$n","$b","$e"})insert.Parameters.AddWithValue(name,"");
                insert.Parameters.AddWithValue("$root",folder);
                void Add(string name,string body)
                {
                    var path=Path.Combine(folder,name);File.WriteAllText(path,body);
                    insert.Parameters["$p"].Value=path;insert.Parameters["$n"].Value=name;insert.Parameters["$b"].Value=body;insert.Parameters["$e"].Value=Path.GetExtension(name);insert.ExecuteNonQuery();
                }
                // Distinct words, so that each one is its own family and really competes for a place.
                for(int i=0;i<150;i++)Add($"boda {(char)('a'+i/26)}{(char)('a'+i%26)}.log","boda boda boda");
                Add("mi hermana y su boda en la playa.jpg","");
                Add("carta larga.txt","boda "+string.Concat(Enumerable.Repeat("palabras de la familia ",400)));
            }
            var names=store.SearchNames("boda",limit:20);var texts=store.SearchContent("boda",limit:20);
            check(names.Count==20&&names[0].Title=="mi hermana y su boda en la playa.jpg","150 files of programs do not use up the places by name: "+names.FirstOrDefault()?.Title);
            check(texts.Count==20&&texts[0].Title=="carta larga.txt","nor the places by content: "+texts.FirstOrDefault()?.Title);
            check(store.SearchNames("boda.log",limit:20).All(h=>h.Title.EndsWith(".log",StringComparison.Ordinal)),"asking for the extension brings them");
        }
        finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
    }
}

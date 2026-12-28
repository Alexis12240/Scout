using Scout.Core;

static class LevelQueryChecks
{
    internal static void Run(Action<bool,string> check)
    {
        (bool,string,int?)? Read(string text)=>LevelQuery.Parse(text) is { } asked?(asked.Brightness,asked.Text,asked.Value):null;
        foreach(var text in new[]{"vol","VOL ","vol|","vol+","¡vol!"})check(Read(text)==(false,"vol",null),"level: a sign that slipped in changes nothing: "+text);
        foreach(var text in new[]{"volumen 40","volumen 40%","volumen 40 %","volumen al 40","Volumen a 40|"})check(Read(text)==(false,"volumen 40",40),"level: the number is the one that was written: "+text);
        check(Read("brillo 0")==(true,"brillo 0",0)&&Read("brightness to 100")==(true,"brightness 100",100),"level: brightness, in both languages");
        check(Read("brillo al cien por ciento")==(true,"brillo 100",100)&&Read("volumen setenta y cinco")==(false,"volumen 75",75)&&Read("volumen cien años") is null,"level: the number in words is the same number");
        foreach(var text in new[]{"","v","voll","volver","volumen 101","volumen -5","volumen 40 50","volumen de ventas","brisa","mi volumen","|"})check(Read(text) is null,"level: this is a search: "+text);
        check(LevelQuery.Parse("vo") is {Certain:false}&&LevelQuery.Parse("vol") is {Certain:true},"level: two letters may still mean something else");

        var volume=LevelQuery.Parse("volumen")!;
        check(volume.Covers("volume-50")&&!volume.Covers("brightness-50")&&!volume.Covers("disk-management")&&LevelQuery.Parse("bri")!.Covers("brightness-50"),"level: only the rows that do the same are left out");
        foreach(var word in new[]{"vol","volu","volumen"})
            check(!LauncherSelection.Commands(word,SearchModes.All,false,new(false,false,false,false,false,false,SemanticModes.Balanced),new Dictionary<string,int>()).Any(command=>command.Id=="scout-ntfs"),"level: the volume does not bring the fast disk reading: "+word);
    }
}

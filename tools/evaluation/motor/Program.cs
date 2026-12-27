// Mide cuánto espera quien busca por significado, con el motor y el modelo reales, sin abrir Scout.
using System.Diagnostics;
using System.Reflection;
using Scout;
string servidor=args[0],modelo=args[1];int pasadas=int.Parse(args[2]);
var info=typeof(SemanticEngineSession).GetMethod("InfoForQuery",BindingFlags.Instance|BindingFlags.NonPublic)
    ??typeof(SemanticEngineSession).GetMethod("Info",BindingFlags.Instance|BindingFlags.NonPublic)!;
Console.WriteLine("consulta usa "+info.Name);
Task<SemanticEngineInfo> Info(SemanticEngineSession s,CancellationToken t)=>(Task<SemanticEngineInfo>)info.Invoke(s,[t])!;
string datos=Path.Combine(Path.GetTempPath(),"motor-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(datos);
var opciones=new SemanticEngineOptions("LlamaCpp","CPU","CPU",servidor,modelo,"Balanced");
async Task<double> Buscar(int letras,int pausa)
{
    await using var sesion=new SemanticEngineSession(opciones,datos);
    for(int i=0;i<letras;i++)
    {
        using var tecla=new CancellationTokenSource();var consulta=Info(sesion,tecla.Token);
        await Task.Delay(pausa);tecla.Cancel();
        try{await consulta;}catch(OperationCanceledException){}
    }
    var reloj=Stopwatch.StartNew();await Info(sesion,default);await sesion.Embed(["contrato de renta del departamento"],"query",default);
    return reloj.Elapsed.TotalMilliseconds;
}
Console.WriteLine($"primer arranque del proceso: {await Buscar(0,0):F0} ms");
var sinEscribir=new List<double>();var escribiendo=new List<double>();
for(int i=0;i<pasadas;i++){sinEscribir.Add(await Buscar(0,0));escribiendo.Add(await Buscar(6,300));}
string Lista(List<double> v)=>$"mediana {v.Order().ElementAt(v.Count/2):F0} ms ({string.Join(", ",v.Select(x=>x.ToString("F0")))})";
Console.WriteLine("arranques siguientes: "+Lista(sinEscribir));
Console.WriteLine("espera tras la última de 6 pausas al escribir: "+Lista(escribiendo));

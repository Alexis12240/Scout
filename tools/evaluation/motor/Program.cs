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

// El índice y el motor, uno detrás del otro o a la vez, con un índice inventado del tamaño del de la laptop.
var esperado=typeof(SemanticEngineSession).GetProperty("ExpectedProfile",BindingFlags.Instance|BindingFlags.NonPublic);
if(esperado is not null)
{
    string perfil;await using(var s=new SemanticEngineSession(opciones,datos))perfil=(await Info(s,default)).Profile;
    string archivo=SemanticEngineSession.NativeStorePath(datos,perfil);var azar=new Random(7);
    float[] V(){var v=new float[256];for(int i=0;i<256;i++)v[i]=(float)(azar.NextDouble()-.5);return Scout.Core.SemanticMath.Normalize(v,256);}
    {
        var guardar=new Scout.Core.SemanticStore(archivo);var lote=new List<Scout.Core.SemanticStore.SemanticBatchPublishItem>();
        for(int d=0;d<16500;d++){lote.Add(new(new("C:/x/"+d+".txt","d"+d,"C:/x",1,1),perfil,Enumerable.Range(0,13).Select(i=>string.Concat(Enumerable.Repeat("texto de relleno "+d+" "+i+" ",60))).ToArray(),Enumerable.Range(0,13).Select(_=>V()).ToArray(),256));if(lote.Count==200){guardar.PutBatch(lote);lote.Clear();}}
        if(lote.Count>0)guardar.PutBatch(lote);
    }
    async Task<double> Completa(bool alaVez)
    {
        await using var s=new SemanticEngineSession(opciones,datos);var indice=new Scout.Core.SemanticStore(archivo);
        var w=Stopwatch.StartNew();var motor=Info(s,default);Task antes=Task.CompletedTask;
        if(alaVez){string p=await (Task<string>)esperado.GetValue(s)!;antes=Task.Run(()=>indice.TryWarmSearchSnapshot(p,256));}
        await motor;var v=(await s.Embed(["contrato de renta"],"query",default))[0];await antes;
        await Task.Run(()=>indice.Search(v,perfil,256,null,default));return w.Elapsed.TotalMilliseconds;
    }
    var seguidos=new List<double>();var juntos=new List<double>();await Completa(false);
    for(int i=0;i<pasadas;i++){seguidos.Add(await Completa(false));juntos.Add(await Completa(true));}
    Console.WriteLine("búsqueda completa, motor y luego índice: "+Lista(seguidos));
    Console.WriteLine("búsqueda completa, a la vez: "+Lista(juntos));
}

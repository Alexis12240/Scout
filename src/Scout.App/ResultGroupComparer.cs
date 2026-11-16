using System.Collections;
using System.Windows.Data;
namespace Scout;
internal sealed class ResultGroupComparer : IComparer
{
    readonly bool question,home;
    internal ResultGroupComparer(bool question=false,bool home=false){this.question=question;this.home=home;}
    int Rank(string name)=>name switch
    {
        "Calculadora"=>-2,
        "Internet"=>question?-1:90,
        "Scout"=>home?4:0,
        "Favoritos" or "Fijados"=>1,
        "Favoritos automáticos" or "Frecuentes"=>2,
        "Aplicaciones" or "Sugerencias"=>3,
        "Comandos"=>home?5:4,
        "Audio y video"=>9,
        "Coincidencias de texto"=>20,
        "Documentos"=>10,
        "Archivos · nombre"=>10,
        "Archivos · ruta"=>11,
        "Coincidencias de contenido"=>20,
        "Contenido · bibliotecas"=>30,
        _=>5
    };
    public int Compare(object? a,object? b)
    {
        string Name(object? value)=>(value as CollectionViewGroup)?.Name?.ToString()??value?.ToString()??"";
        var left=Name(a);var right=Name(b);
        int order=Rank(left).CompareTo(Rank(right));
        return order!=0?order:System.StringComparer.Ordinal.Compare(left,right);
    }
}

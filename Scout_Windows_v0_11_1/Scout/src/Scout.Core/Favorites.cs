namespace Scout.Core;
public sealed record Favorite(string Id,string Title,string Target,string Kind,string Project="",string Alias="",uint Modifiers=0,uint Key=0);
public static class FavoriteRules
{
    public static string Alias(string text)=>string.Join(" ",Ranking.Normalize(text).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
    public static void Validate(Favorite value,IEnumerable<Favorite> existing)
    {
        if(string.IsNullOrWhiteSpace(value.Title)||string.IsNullOrWhiteSpace(value.Target))throw new ArgumentException("El nombre y el destino son obligatorios.");
        if(value.Alias.Length>40||value.Alias.Any(char.IsControl))throw new ArgumentException("Alias de hasta 40 caracteres, sin controles.");
        if(value.Key!=0&&!Hotkeys.Valid(value.Modifiers,value.Key))throw new ArgumentException("El atajo necesita modificadores y una tecla válida.");
        foreach(var other in existing.Where(f=>f.Id!=value.Id))
        {
            if(value.Alias.Length>0&&Alias(other.Alias)==Alias(value.Alias))throw new ArgumentException("Ese alias ya pertenece a otro favorito.");
            if(value.Key!=0&&value.Key==other.Key&&value.Modifiers==other.Modifiers)throw new ArgumentException("Ese atajo ya pertenece a otro favorito.");
            if(value.Target.Equals(other.Target,StringComparison.OrdinalIgnoreCase))throw new ArgumentException("El destino ya está en favoritos.");
        }
    }
}

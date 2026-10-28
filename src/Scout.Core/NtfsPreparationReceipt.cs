using System.Text.Json;
namespace Scout.Core;

/// <summary>A local acknowledgement of a prior UAC attempt, never evidence of
/// privilege, journal access or completed setup. Scout still verifies the service.</summary>
public static class NtfsPreparationReceipt
{
    public static bool WasAttempted(string path)
    {
        try
        {
            if(!File.Exists(path)||new FileInfo(path).Length>4096)return false;
            for(string? part=Path.GetFullPath(path);part is not null;part=Path.GetDirectoryName(part))
            {var info=new FileInfo(part);if(info.LinkTarget is not null||(File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)return false;}
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            using var json=JsonDocument.Parse(stream,new JsonDocumentOptions{MaxDepth=8});var value=json.RootElement;
            return value.ValueKind==JsonValueKind.Object&&value.TryGetProperty("SchemaVersion",out var schema)&&schema.TryGetInt32(out int version)&&version==1
                &&value.TryGetProperty("Product",out var product)&&product.ValueKind==JsonValueKind.String&&product.GetString()=="Scout"
                &&value.TryGetProperty("AuthorizationAttempted",out var attempted)&&attempted.ValueKind==JsonValueKind.True
                &&value.TryGetProperty("Outcome",out var outcome)&&outcome.ValueKind==JsonValueKind.String&&outcome.GetString() is "Prepared" or "Declined";
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException){return false;}
    }
}

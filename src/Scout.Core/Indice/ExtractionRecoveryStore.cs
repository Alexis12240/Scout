using System.Text.Json;
namespace Scout.Core;

/// <summary>Inspects completed extraction outputs independently of a live parser.
/// A current catalog revision and an available extractor contract are mandatory;
/// incompatible historical outputs are preserved, never silently converted.</summary>
internal sealed class ExtractionRecoveryStore(IndexStore store,ContentReaderSnapshot reader):IWorkRecoveryStore
{
    public bool IsCurrent(WorkBinding binding)=>store.IsMediaCurrent(binding.Document);
    public MaterializationEvidence Inspect(WorkBinding binding,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        const string prefix="extraction-v1|";
        if(!binding.Profile.StartsWith(prefix,StringComparison.Ordinal)||binding.Profile.Length>16384)
            return new(MaterializationState.Unsupported,"extract");
        if(!IsCurrent(binding))return new(MaterializationState.Obsolete,"extract");
        using var contract=JsonDocument.Parse(binding.Profile[prefix.Length..],new JsonDocumentOptions{MaxDepth=4});
        var fields=contract.RootElement;
        if(fields.ValueKind!=JsonValueKind.Array||fields.GetArrayLength()!=3||!fields[0].TryGetInt32(out int version)||version<0)
            throw new InvalidDataException("Contrato de recuperación de extracción inválido.");
        var revision=store.CaptureExtractionRevision(binding.Document.Path,version,false);
        if(revision is null||revision.FileId!=fields[1].GetString()||revision.RevisionId!=fields[2].GetString()
            ||revision.Document.Stamp!=binding.Document.Stamp||revision.Document.Bytes!=binding.Document.Bytes
            ||revision.Document.RevisionEpoch!=binding.Document.RevisionEpoch)
            return new(MaterializationState.Obsolete,"extract");
        if(store.ExtractionMaterialized(revision))return new(MaterializationState.Present,"extract");
        return new(version==reader.Version(binding.Document.Path)?MaterializationState.Missing:MaterializationState.Unsupported,"extract");
    }
}

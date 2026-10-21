using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scout.Core;

/// <summary>
/// Additive, explicit contract for future profiles. Existing opaque profile IDs
/// remain legacy identities; missing metadata must not be guessed from them.
/// This type does not select a backend, migrate an index or schedule backfill.
/// </summary>
public sealed record EmbeddingContractDescriptor(
    string Model,string Revision,string WeightsSha256,string TokenizerProcessor,
    string DocumentTemplate,string QueryTemplate,string Modality,string Pooling,
    int Dimension,string Normalization,string NumericPolicy,string TokenCoverage,
    string RuntimeSha256,string VectorEncoding="float32-little-endian")
{
    public const string Schema="scout.embedding.v1";
    public string ProfileId
    {
        get
        {
            string[] fields=[Schema,Model,Revision,WeightsSha256,TokenizerProcessor,DocumentTemplate,QueryTemplate,
                Modality,Pooling,Dimension.ToString(System.Globalization.CultureInfo.InvariantCulture),Normalization,
                NumericPolicy,TokenCoverage,RuntimeSha256,VectorEncoding];
            if(Dimension<=0||fields.Any(string.IsNullOrWhiteSpace))throw new ArgumentException("Embedding contract is incomplete; retain legacy_unknown instead of inventing metadata.");
            if(!IsSha256(WeightsSha256)||!IsSha256(RuntimeSha256))throw new ArgumentException("Weights/runtime require SHA-256 identities.");
            // Ordered JSON strings give unambiguous lengths/escaping and culture independence.
            return Schema+":"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(fields))));
        }
    }
    static bool IsSha256(string value)=>value.Length==64&&value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');
}

/// <summary>Inactive F6 experiment. Callers must explicitly opt into a separate profile/index and evaluate quality.</summary>
public static class ContentEmbeddingExperiment
{
    public const string DocumentTemplate="scout.content.v1:title: document | text: {text}";
    public static string Prepare(string text)=>"title: document | text: "+(text??throw new ArgumentNullException(nameof(text)));
    public static EmbeddingContractDescriptor Profile(EmbeddingContractDescriptor baseline)=>baseline with {DocumentTemplate=DocumentTemplate};
}

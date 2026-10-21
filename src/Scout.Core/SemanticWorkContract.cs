using System.Security.Cryptography;
using System.Text;

namespace Scout.Core;

/// <summary>Versioned source/transform/model agreement. Metadata revision is not a
/// content hash; existing exact-input cache and source proofs remain authoritative.</summary>
public sealed record SemanticWorkContract(int Version,string Parent,string Stage,string SourceRevision,string Extraction,string Profile,int Dimension)
{
    public static SemanticWorkContract For(IndexedDocument document,string profile)
    {
        if(string.IsNullOrWhiteSpace(profile))throw new ArgumentException("A verified profile is required.",nameof(profile));
        string parent="root:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(document.Root.ToUpperInvariant())));
        string stage=profile.Contains("|media-v1|",StringComparison.Ordinal)?"media":"text";
        return new(1,parent,stage,SemanticJobStore.Revision(document),$"body:{document.ContentVersion}:epoch:{document.RevisionEpoch}",profile,256);
    }
}

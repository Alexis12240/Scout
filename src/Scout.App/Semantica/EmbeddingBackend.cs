using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
namespace Scout;

internal enum EmbeddingInputKind { Document,SearchQuery,CodeQuery,MultimodalQuery }
internal sealed record EmbeddingProfile(string Id,int Dimension,string ModelSha256,string RuntimeSha256,string InputPolicy);
internal sealed record EmbeddingMetrics(TimeSpan Startup,TimeSpan Request,int Inputs,int NativeDimension,long? PromptTokens);
internal sealed record EmbeddingBatch(string ProfileId,float[][] Vectors,EmbeddingMetrics Metrics);
internal interface IEmbeddingBackend : IAsyncDisposable
{
    EmbeddingProfile Profile {get;}
    Task StartAsync(CancellationToken token);
    Task<EmbeddingBatch> EmbedAsync(IReadOnlyList<string> inputs,EmbeddingInputKind kind,CancellationToken token);
}
internal static class EmbeddingText
{
    internal static string Document(string title,string text)=>"title: "+title+" | text: "+text;
    internal static string Prepare(string input,EmbeddingInputKind kind)=>kind switch
    {
        EmbeddingInputKind.Document or EmbeddingInputKind.MultimodalQuery=>input,
        EmbeddingInputKind.SearchQuery=>"task: search result | query: "+input,
        EmbeddingInputKind.CodeQuery=>"task: code retrieval | query: "+input,
        _=>throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scout;

internal enum NativeMediaKind { Image, Audio }
internal sealed partial class LlamaEmbeddingBackend
{
    public bool HasProjector=>options.Projector is not null;
    internal string MediaProfileId=>options.Projector is null?throw new InvalidOperationException("Falta el proyector multimodal."):
        Profile.Id+"|media-v1|mmproj:"+options.Projector.Sha256.ToLowerInvariant()+"|image-tokens=70-280|marker-only|first256-l2";

    // Only bounded, decoded local derivatives reach the API. Never send a path or
    // a remote URL: the supervised server receives bytes over authenticated loopback.
    public async Task<EmbeddingBatch> EmbedMediaAsync(byte[] bytes,NativeMediaKind kind,CancellationToken token)
    {
        ThrowIfDisposed();
        if(options.Projector is null)throw new InvalidOperationException("El motor no tiene proyector multimodal.");
        if(bytes is null||bytes.Length<12||bytes.Length>16*1024*1024)throw new ArgumentException("Medio vacío o superior a 16 MiB.");
        if(kind is not (NativeMediaKind.Image or NativeMediaKind.Audio))throw new ArgumentOutOfRangeException(nameof(kind));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        bool ready=false;
        try
        {
            await StartCore(linked.Token).ConfigureAwait(false);CheckProcess();
            ready=true;
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(linked.Token);deadline.CancelAfter(options.RequestTimeout);
            // The native embedding endpoint accepts the same mtmd marker for image
            // and audio, preserving BOS/media/EOS framing without a caption prompt.
            var payload=new{content=new{prompt_string="<__media__>",multimodal_data=new[]{Convert.ToBase64String(bytes)}}};
            using var content=new StringContent(JsonSerializer.Serialize(payload),Encoding.UTF8,"application/json");
            var watch=Stopwatch.StartNew();
            using var response=await client!.PostAsync("embedding",content,deadline.Token).ConfigureAwait(false);
            if(!response.IsSuccessStatusCode)
            {
                using var error=await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false),cancellationToken:deadline.Token).ConfigureAwait(false);
                string message=error.RootElement.TryGetProperty("error",out var detail)&&detail.TryGetProperty("message",out var messageElement)?messageElement.GetString()??"":"";
                throw new InvalidOperationException($"Inferencia multimedia HTTP {(int)response.StatusCode}: {message[..Math.Min(message.Length,400)]} · {process?.Diagnostic}");
            }
            using var document=await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false),cancellationToken:deadline.Token).ConfigureAwait(false);
            CheckProcess();
            var root=document.RootElement;
            // /embedding returns [{index,embedding:[[...]]}]. The single sequence
            // must have exactly one pooled vector; reject token-level output.
            if(root.ValueKind!=JsonValueKind.Array||root.GetArrayLength()!=1)throw new InvalidDataException("Respuesta multimedia sin secuencia única.");
            var row=root[0];var vectors=row.GetProperty("embedding");
            if(vectors.ValueKind!=JsonValueKind.Array||vectors.GetArrayLength()!=1)throw new InvalidDataException("Respuesta multimedia sin pooling único.");
            using var adapted=JsonSerializer.SerializeToDocument(new{data=new[]{new{index=0,embedding=vectors[0]}}});
            return new EmbeddingBatch(MediaProfileId,ParseVectors(adapted.RootElement,1,options.NativeDimension),new EmbeddingMetrics(startup,watch.Elapsed,1,options.NativeDimension,null));
        }
        catch(OperationCanceledException) when(!linked.IsCancellationRequested){await StopCore().ConfigureAwait(false);throw new TimeoutException("La inferencia multimedia excedió el plazo.");}
        catch(OperationCanceledException) when(ready&&token.IsCancellationRequested&&!lifetime.IsCancellationRequested&&process is {HasExited:false}){throw;}
        catch{await StopCore().ConfigureAwait(false);throw;}
        finally{gate.Release();}
    }
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scout.Core;

public sealed record PdfVisualPage(int Page,byte[] Bytes);
public sealed record PdfEncodedVector(string Profile,float[] Vector,double Milliseconds);
public sealed record PdfEncodedTextBatch(string Profile,IReadOnlyList<float[]> Vectors,double Milliseconds);
public sealed record PdfMediaActivity(int Page,int Total,string Stage,int Encoded=0,int Reused=0,double Milliseconds=0);
public sealed record PdfMediaResult(bool Complete,int Completed,int Total);

public sealed class PdfMediaExecution
{
    public required Func<int,CancellationToken,Task<PdfTextProgress>> EnsureText {get;init;}
    public required Func<int,int,int,CancellationToken,IAsyncEnumerable<PdfVisualPage>> Read {get;init;}
    public required Func<PdfVisualPage,CancellationToken,Task<PdfEncodedVector>> EncodeVisual {get;init;}
    public required Func<string,CancellationToken,Task<PdfEncodedVector>> EncodeText {get;init;}
    public Func<IReadOnlyList<string>,CancellationToken,Task<PdfEncodedTextBatch>>? EncodeTextBatch {get;init;}
    public int EncodeBatchMax {get;init;}=16;
    public required Func<int,byte[],MediaOptions,CancellationToken,Task<ContentExtraction>> Ocr {get;init;}
    public required Func<CancellationToken,Action,Task> Wait {get;init;}
    public required Func<CancellationToken,Task> CheckBudget {get;init;}
    public Action? GraphCheckpoint {get;init;}
    public Action<PdfMediaActivity>? Progress {get;init;}
}

/// <summary>Owns page order, bounded quanta, native/OCR channels, cache identities
/// and fenced semantic publication. Called under the existing media turn/leases;
/// adapters supply native IO and inference without acquiring another shared turn.</summary>
public sealed class PdfMediaProcessor(MultimodalStore sidecar,PdfPageTextStore pages,SemanticJobStore? jobs,Func<IndexedDocument,bool> current,TimeProvider? timeProvider=null)
{
    public static string Contract(MediaOptions options)=>options.PdfSelectiveOcrEnabled?"pdf-pages-selective-ocr-v2:"+options.OcrLanguage:"";

    public async Task<PdfMediaResult> RunAsync(IndexedDocument doc,string textProfile,string profile,MediaOptions options,
        SemanticJobLease? lease,PdfMediaExecution host,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();ArgumentException.ThrowIfNullOrWhiteSpace(textProfile);ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        if(host.EncodeBatchMax<1)throw new ArgumentOutOfRangeException(nameof(host.EncodeBatchMax));
        int encodeBatchMax=Math.Min(host.EncodeBatchMax,64);
        var captured=JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(options))!;
        if(!captured.IsValid)throw new InvalidDataException("Opciones PDF inválidas.");
        bool Current()=>current(doc);
        void Check(){token.ThrowIfCancellationRequested();if(!Current())throw new SemanticSourceChangedException("El PDF cambió durante el lote.");}
        async Task Wait(){await host.Wait(token,()=>{if(jobs is not null&&lease is not null)jobs.Renew(lease);host.GraphCheckpoint?.Invoke();});Check();}
        void SaveCheckpoint(int completed,Action save,bool commit=false)
        {
            if(jobs is not null&&lease is not null)jobs.Checkpoint(lease,completed,Current,save,commit);
            else{if(!Current())throw new SemanticSourceChangedException("La revisión del documento cambió durante el trabajo.");save();if(!Current())throw new SemanticSourceChangedException("La revisión cambió al publicar; el buscador la excluirá por firma.");host.GraphCheckpoint?.Invoke();}
        }
        Check();string processor=Contract(captured);
        await Task.Run(()=>LegacyDerivedReview.ReviewPdf(pages,sidecar,doc,profile,processor,Current,token),token);
        var progress=await Task.Run(()=>sidecar.PdfProgress(doc,profile,processor),token);
        var text=await Task.Run(()=>pages.Progress(doc),token);
        int quantum=Math.Min(captured.MaxPages,4),target=checked(progress.Completed+quantum);
        while(text.Total==0||text.Completed<Math.Min(target,text.Total))
        {
            await Wait();await host.EnsureText(20,token);Check();
            var after=await Task.Run(()=>pages.Progress(doc),token);
            if(after.Total<1||after.Completed<=text.Completed||after.Completed>after.Total||text.Total>0&&after.Total!=text.Total)
                throw new InvalidDataException("El lector de texto PDF no confirmó progreso válido.");
            text=after;
        }
        int total=text.Total;
        if(total<1||progress.Completed>total||progress.Total>0&&progress.Total!=total)throw new InvalidDataException("Total PDF incompatible con su revisión.");
        bool revisit=false;int repairPage=0;
        if(progress.Completed==total)
        {
            var pending=await Task.Run(()=>sidecar.PendingPdfOcr(doc,profile,processor),token);
            if(pending is null){await Task.Run(()=>SaveCheckpoint(total,()=>{},commit:true),token);return new(true,total,total);}
            var now=(timeProvider??TimeProvider.System).GetUtcNow();
            if(pending.RetryAt>now){if(jobs is not null&&lease is not null)jobs.Retry(lease,"OCR PDF pendiente: "+pending.Reason,pending.RetryAt-now);return new(false,total,total);}
            revisit=true;repairPage=pending.Page;quantum=1;target=repairPage;
        }
        var proof=await Task.Run(()=>sidecar.PrepareSourceProof(doc,token),token);Check();
        int first=revisit?repairPage-1:progress.Completed;int visited=0;
        using var readAheadCts=CancellationTokenSource.CreateLinkedTokenSource(token);
        await using var pageReader=host.Read(first,total,quantum,readAheadCts.Token).GetAsyncEnumerator(readAheadCts.Token);
        Task<bool>? nextPageTask=null;
        try
        {
            while(await (nextPageTask??pageReader.MoveNextAsync().AsTask()).ConfigureAwait(false))
            {
                var page=pageReader.Current;
                nextPageTask=visited+1<quantum?pageReader.MoveNextAsync().AsTask():null;
                await Wait();
                if(page.Page!=(revisit?repairPage:progress.Completed+1)||visited>=quantum||page.Page>total||page.Page>target||page.Bytes is null||page.Bytes.Length is <1 or >16*1024*1024)
                    throw new InvalidDataException("Página PDF fuera de secuencia o presupuesto.");
            host.Progress?.Invoke(new(page.Page,total,"visual"));
            var units=new List<MediaVectorUnit>();
            string key=await Task.Run(()=>Convert.ToHexString(SHA256.HashData(page.Bytes)),token);
            var visual=await Task.Run(()=>sidecar.CachedPublished(key,profile,doc),token);
            visual=await Vector(key,visual,profile,()=>host.EncodeVisual(page,token),"visual");
            units.Add(new(key,"pdf_visual",page.Page,null,null,visual));
            var native=await Task.Run(()=>pages.Read(doc,page.Page,1),token);Check();
            if(native.TotalPages!=total||native.Pages.Count!=1||native.Pages[0].Page!=page.Page||native.Pages[0].Text.Length>4_000_000)
                throw new InvalidDataException("Falta el texto nativo de la página PDF.");
            var pageText=native.Pages[0];PdfPageOcr? ocr=null;string? pendingReason=null;
            if(captured.PdfSelectiveOcrEnabled&&pageText.NeedsOcr)
            {
                ocr=await Task.Run(()=>pages.ReadOcr(doc,page.Page,processor),token);
                if(ocr?.Coverage is not (ExtractionCoverage.Complete or ExtractionCoverage.Empty))
                {
                    await Wait();host.Progress?.Invoke(new(page.Page,total,"ocr"));
                    ContentExtraction? extraction=null;string? failure=null;
                    try{extraction=await host.Ocr(page.Page,page.Bytes,captured,token);}
                    catch(Exception error) when(error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or TimeoutException or NotSupportedException || error is OperationCanceledException&&!token.IsCancellationRequested)
                    {failure=error.GetType().Name;}
                    Check();
                    if(extraction is not null)
                    {
                        if(!extraction.ExtractorProfile.StartsWith("windows-ocr-v2",StringComparison.Ordinal)||
                            !Enum.IsDefined(extraction.Coverage)||extraction.Text.Length>ContentReader.MaxTextChars)
                            throw new InvalidDataException("Contrato OCR PDF inválido.");
                        ocr=extraction.Coverage is ExtractionCoverage.Unsupported or ExtractionCoverage.Skipped
                            ? (ocr??new("",[],processor)) with{Coverage=extraction.Coverage,Reason=extraction.Reason}
                            : FilterOcr(page.Page,pageText.Text,extraction,processor) with{Coverage=extraction.Coverage,Reason=extraction.Reason};
                    }
                    else ocr=(ocr??new("",[],processor)) with{Coverage=ExtractionCoverage.Partial,Reason=failure};
                    await Task.Run(()=>SaveCheckpoint(progress.Completed,()=>pages.SaveOcr(doc,page.Page,ocr,Current)),token);
                }
                if(ocr.Coverage is not (ExtractionCoverage.Complete or ExtractionCoverage.Empty))
                    pendingReason=ocr.Coverage+": "+ocr.Reason;
            }
            // Audit (P21/P22): pdf_text units in MultimodalStore carry per-page MediaEvidence for
            // page-level PDF navigation and extend past ContentReader's document cap, whereas
            // SemanticStore only holds page-less document chunks. Keep pdf_text published under
            // the existing contract and batch pdf_text + pdf_ocr inference calls up to encodeBatchMax.
            var pendingChunks=new List<(string Channel,string Key,string Input,MediaRegion? Region)>();
            foreach(var channel in new[]{(Text:pageText.Text,Name:"pdf_text"),(Text:ocr?.Text??"",Name:"pdf_ocr")})
            {
                int searchFrom=0;
                foreach(string chunk in SemanticMath.Chunks(channel.Text))
                {
                    int found=channel.Text.IndexOf(chunk,searchFrom,StringComparison.Ordinal);
                    int currentOffset=found>=0?found:searchFrom;
                    searchFrom=Math.Min(channel.Text.Length,currentOffset+1);
                    if(string.IsNullOrWhiteSpace(chunk))continue;
                    if(units.Count+pendingChunks.Count>=4096)throw new InvalidDataException("La página supera el presupuesto de vectores.");
                    string input="title: "+doc.Title+" | text: "+chunk;
                    string textKey="pdf-text:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(textProfile+"\n"+input)));
                    var region=channel.Name=="pdf_ocr"?RegionForChunk(ocr,currentOffset,chunk.Length):null;
                    pendingChunks.Add((channel.Name,textKey,input,region));
                }
            }
            if(pendingChunks.Count>0)
            {
                var pageVectors=new Dictionary<string,float[]>(StringComparer.Ordinal);
                var queuedKeys=new HashSet<string>(StringComparer.Ordinal);
                var uncached=new List<(string Key,string Input,string Channel)>();
                var duplicateHits=new List<string>();
                foreach(var chunk in pendingChunks)
                {
                    await Wait();
                    if(pageVectors.ContainsKey(chunk.Key)||queuedKeys.Contains(chunk.Key))
                    {
                        duplicateHits.Add(chunk.Channel);
                        continue;
                    }
                    var cached=await Task.Run(()=>sidecar.CachedPublished(chunk.Key,profile,doc),token);
                    Check();
                    if(cached is not null)
                    {
                        pageVectors[chunk.Key]=cached;
                        host.Progress?.Invoke(new(page.Page,total,chunk.Channel,Reused:1));
                    }
                    else
                    {
                        queuedKeys.Add(chunk.Key);
                        uncached.Add((chunk.Key,chunk.Input,chunk.Channel));
                    }
                }
                if(uncached.Count>0)
                {
                    if(host.EncodeTextBatch is not null)
                    {
                        for(int offset=0;offset<uncached.Count;offset+=encodeBatchMax)
                        {
                            int count=Math.Min(encodeBatchMax,uncached.Count-offset);
                            var batchSlice=uncached.GetRange(offset,count);
                            await Wait();
                            await host.CheckBudget(token);Check();
                            var batchResult=await host.EncodeTextBatch(batchSlice.Select(x=>x.Input).ToArray(),token);
                            await host.CheckBudget(token);Check();
                            if(batchResult.Profile!=textProfile||!double.IsFinite(batchResult.Milliseconds)||batchResult.Milliseconds<0
                                ||batchResult.Vectors is null||batchResult.Vectors.Count!=batchSlice.Count)
                                throw new InvalidDataException("Perfil o métricas PDF incompatibles.");
                            var normalized=new float[batchSlice.Count][];
                            for(int i=0;i<batchSlice.Count;i++)
                            {
                                try{normalized[i]=SemanticMath.Normalize(batchResult.Vectors[i],SemanticModelContract.Dimension);}
                                catch(ArgumentException error){throw new InvalidDataException("Vector PDF inválido.",error);}
                            }
                            await Task.Run(()=>SaveCheckpoint(progress.Completed,()=>
                            {
                                for(int i=0;i<batchSlice.Count;i++)sidecar.Cache(batchSlice[i].Key,profile,normalized[i]);
                            }),token);
                            for(int i=0;i<batchSlice.Count;i++)pageVectors[batchSlice[i].Key]=normalized[i];
                            host.Progress?.Invoke(new(page.Page,total,batchSlice[0].Channel,Encoded:batchSlice.Count,Milliseconds:batchResult.Milliseconds));
                        }
                    }
                    else
                    {
                        foreach(var item in uncached)
                        {
                            await Wait();
                            var vector=await Vector(item.Key,null,textProfile,()=>host.EncodeText(item.Input,token),item.Channel);
                            pageVectors[item.Key]=vector;
                        }
                    }
                }
                foreach(string channel in duplicateHits)host.Progress?.Invoke(new(page.Page,total,channel,Reused:1));
                foreach(var chunk in pendingChunks)units.Add(new(chunk.Key,chunk.Channel,page.Page,null,null,pageVectors[chunk.Key],chunk.Region));
            }
            Check();int frontier=revisit?progress.Completed:page.Page;
            var state=new MediaDocumentState(doc.Path,doc.Title,doc.Root,doc.Stamp,doc.Bytes,profile,
                frontier==total?"complete":"partial",$"{page.Page:N0}/{total:N0} páginas visuales y de texto semántico · continuación automática por página",doc.RevisionEpoch);
            await Task.Run(()=>SaveCheckpoint(page.Page,
                ()=>sidecar.PublishPdfPage(state,page.Page,total,units,Current,processor,proof,revisit,pendingReason,(timeProvider??TimeProvider.System).GetUtcNow().AddMinutes(30)),commit:false),token);
            visited++;progress=new(frontier,total);host.Progress?.Invoke(new(page.Page,total,"published"));

            async Task<float[]> Vector(string cacheKey,float[]? cached,string expected,Func<Task<PdfEncodedVector>> encode,string stage)
            {
                if(cached is not null){Check();host.Progress?.Invoke(new(page.Page,total,stage,Reused:1));return cached;}
                await host.CheckBudget(token);Check();var result=await encode();await host.CheckBudget(token);Check();
                if(result.Profile!=expected||!double.IsFinite(result.Milliseconds)||result.Milliseconds<0)throw new InvalidDataException("Perfil o métricas PDF incompatibles.");
                float[] vector;try{vector=SemanticMath.Normalize(result.Vector,SemanticModelContract.Dimension);}
                catch(ArgumentException error){throw new InvalidDataException("Vector PDF inválido.",error);}
                await Task.Run(()=>SaveCheckpoint(progress.Completed,()=>sidecar.Cache(cacheKey,profile,vector)),token);
                host.Progress?.Invoke(new(page.Page,total,stage,Encoded:1,Milliseconds:result.Milliseconds));return vector;
            }
        }
        nextPageTask=null;
        }
        finally
        {
            readAheadCts.Cancel();
            if(nextPageTask is not null)
            {
                try{await nextPageTask.ConfigureAwait(false);}
                catch(OperationCanceledException){}
            }
        }
        Check();if(visited==0)throw new InvalidDataException("El lector visual PDF no confirmó ninguna página.");
        await Task.Run(()=>LegacyDerivedReview.ReviewPdf(pages,sidecar,doc,profile,processor,Current,token),token);
        bool complete=await Task.Run(()=>sidecar.IsCurrent(doc,profile,processor),token);
        if(complete)await Task.Run(()=>SaveCheckpoint(progress.Completed,()=>{},commit:true),token);
        else if(progress.Completed<total){if(jobs is not null&&lease is not null)jobs.Yield(lease);}
        else
        {
            var pending=sidecar.PendingPdfOcr(doc,profile,processor);var delay=(pending?.RetryAt??(timeProvider??TimeProvider.System).GetUtcNow())-(timeProvider??TimeProvider.System).GetUtcNow();
            if(jobs is not null&&lease is not null)jobs.Retry(lease,"OCR PDF pendiente: "+pending?.Reason,delay>TimeSpan.Zero?delay:TimeSpan.Zero);
        }
        return new(complete,progress.Completed,total);
    }

    // Keep OCR's UTF-16 offsets/regions while removing lines already present in
    // the native text channel. Index words by line to avoid rescanning all words
    // for every line of a large OCR response.
    public static PdfPageOcr FilterOcr(int page,string nativeText,ContentExtraction extraction,string contract)
    {
        if(page<1||nativeText.Length>4_000_000||extraction.Text.Length>ContentReader.MaxTextChars)throw new InvalidDataException("Texto OCR fuera de presupuesto.");
        string Normalize(string value)=>string.Join(" ",value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
        string digital=Normalize(nativeText);var lines=extraction.Text.Split('\n');var starts=new int[lines.Length];
        for(int i=1;i<lines.Length;i++)starts[i]=starts[i-1]+lines[i-1].Length+1;
        var words=new Dictionary<int,List<MediaEvidence>>();
        foreach(var word in extraction.Media??[])
        {
            if(word.StartUtf16<0||word.LengthUtf16<0||word.StartUtf16>extraction.Text.Length-word.LengthUtf16)throw new InvalidDataException("Offsets OCR inválidos.");
            int line=Array.BinarySearch(starts,word.StartUtf16);if(line<0)line=~line-1;
            if(line<0||word.StartUtf16+word.LengthUtf16>starts[line]+lines[line].Length)continue;
            if(!words.TryGetValue(line,out var group))words[line]=group=[];group.Add(word);
        }
        var output=new StringBuilder();var evidence=new List<MediaEvidence>();
        for(int i=0;i<lines.Length;i++)
        {
            string normalized=Normalize(lines[i]);if(normalized.Length==0||digital.Contains(normalized,StringComparison.Ordinal))continue;
            int destination=output.Length;output.Append(lines[i]).Append('\n');
            if(words.TryGetValue(i,out var group))foreach(var word in group)
                evidence.Add(word with{Channel="pdf_ocr",Page=page,StartUtf16=destination+word.StartUtf16-starts[i]});
        }
        return new(output.ToString(),evidence,contract);
    }

    static MediaRegion? RegionForChunk(PdfPageOcr? ocr,int chunkStart,int chunkLength)
    {
        if(ocr is null||ocr.Evidence.Count==0)
        {
            return null;
        }
        int chunkEnd=chunkStart+chunkLength;
        MediaRegion? overlap=null;
        MediaRegion? fallback=null;
        foreach(var item in ocr.Evidence)
        {
            if(item.Region is null)
            {
                continue;
            }
            fallback??=item.Region;
            if(item.StartUtf16>=chunkStart&&item.StartUtf16<chunkEnd)
            {
                return item.Region;
            }
            if(overlap is null&&item.StartUtf16<chunkEnd&&item.StartUtf16+item.LengthUtf16>chunkStart)
            {
                overlap=item.Region;
            }
        }
        return overlap??fallback;
    }
}

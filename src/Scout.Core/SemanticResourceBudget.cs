namespace Scout.Core;

/// <summary>Limits Scout-owned payloads, not model allocator/process RAM or tokenizer output.</summary>
public sealed class SemanticResourceBudget
{
    public const int MaxBodyCharacters=500_000;
    public const long MaxBodyBytes=MaxBodyCharacters*2L;
    public const long MaxReadAheadBytes=2*MaxBodyBytes;
    // Native backends pack up to 16 sequences per GPU call (8 on CPU, split by the
    // worker), so a free machine sends 16 chunks per request; the byte budget still
    // splits large inputs without truncation.
    public const int MaxBatchInputs=16;
    /// <summary>Chunks per encode request under the process policy: one while the user
    /// is active or resources are constrained, the full native batch otherwise.</summary>
    public static int TextBatchSize(ResourcePolicy policy)=>policy.BatchSize<=1?1:MaxBatchInputs;
    public const int MaxCheckpointWriters=1;
    public long BatchBytes {get;}
    public SemanticResourceBudget(long batchBytes=64*1024)
    {if(batchBytes is <8192 or >1048576)throw new ArgumentOutOfRangeException(nameof(batchBytes));BatchBytes=batchBytes;}
    public static SemanticResourceBudget FromEnvironment()
    {
        var value=Environment.GetEnvironmentVariable("SCOUT_SEMANTIC_BATCH_BYTES");
        if(string.IsNullOrWhiteSpace(value))return new();
        if(!long.TryParse(value,out var bytes))throw new InvalidDataException("SCOUT_SEMANTIC_BATCH_BYTES debe ser un entero de 8192 a 1048576.");
        return new(bytes);
    }
    public static long TextBytes(string text)=>checked(text.Length*2L);
    public static void ValidateBody(string body)
    {if(TextBytes(body)>MaxBodyBytes)throw new InvalidDataException("El cuerpo supera el presupuesto de 500000 caracteres; no se trunca ni se cambia el perfil.");}
    // SQLite length(body) counts code points; supplementary characters use two UTF-16 units.
    public static bool CanPrefetch(long currentBytes,int nextCharacters)=>nextCharacters>=0&&nextCharacters*4L<=MaxBodyBytes&&currentBytes+nextCharacters*4L<=MaxReadAheadBytes;
    public int BatchCount(string title,IReadOnlyList<string> chunks,int offset,int desired)
    {
        int count=0;long bytes=0;
        for(int i=offset;i<chunks.Count&&count<Math.Min(desired,MaxBatchInputs);i++)
        {
            var inputBytes=checked(("title: ".Length+title.Length+" | text: ".Length+chunks[i].Length)*2L);
            if(bytes+inputBytes>BatchBytes){if(count==0)throw new InvalidDataException("Una entrada preparada supera el presupuesto de bytes; no se trunca contenido.");break;}
            bytes+=inputBytes;count++;
        }
        return count;
    }
    public void ValidateBatch(IReadOnlyList<string> inputs,int dimension,out long textBytes,out long vectorBytes)
    {
        textBytes=inputs.Sum(TextBytes);vectorBytes=checked(inputs.Count*(long)dimension*sizeof(float));
        if(inputs.Count is <1 or >MaxBatchInputs||textBytes>BatchBytes||dimension!=256||vectorBytes>MaxBatchInputs*256L*sizeof(float))
            throw new InvalidDataException("El lote excede el presupuesto de payloads de Scout.");
    }
}

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Scout.Core;

public sealed record SemanticInputPlan(int Version,string Transform,string InputDigest,int Inputs)
{
    public static SemanticInputPlan ForText(string title,IReadOnlyList<string> chunks)
    {
        // Length-framed UTF-16 code units preserve every character (including
        // unpaired historical surrogates) without allocating a second body.
        if(!BitConverter.IsLittleEndian)throw new PlatformNotSupportedException("UTF-16LE plan requires little-endian code units.");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string text){Span<byte> length=stackalloc byte[4];BinaryPrimitives.WriteInt32LittleEndian(length,text.Length);hash.AppendData(length);hash.AppendData(MemoryMarshal.AsBytes(text.AsSpan()));}
        Add(title);foreach(var chunk in chunks)Add(chunk);
        return new(1,"text-chunks-v2-utf16-safe",Convert.ToHexString(hash.GetHashAndReset()),chunks.Count);
    }
}

public sealed partial class SemanticJobStore
{
    public void BindInputPlan(SemanticJobLease lease,SemanticInputPlan plan,Func<bool> current)
    {
        ArgumentNullException.ThrowIfNull(plan);ArgumentNullException.ThrowIfNull(current);
        if(plan.Version!=1||plan.Inputs<1||string.IsNullOrWhiteSpace(plan.Transform)||plan.InputDigest.Length!=64||!plan.InputDigest.All(Uri.IsHexDigit))throw new ArgumentException("Invalid prepared input plan.",nameof(plan));
        lock(gate)
        {
            using var db=Open();Fence(db,lease);
            if(!current()){FinishCore(db,lease,"superseded",null,0);throw new SemanticSourceChangedException("La revisión cambió antes de preparar sus entradas.");}
            string json=JsonSerializer.Serialize(plan);
            using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
            c.CommandText="SELECT plan_json FROM semantic_input_plan WHERE job_key=$k";c.Parameters.AddWithValue("$k",lease.Key);
            string? previous=c.ExecuteScalar() as string;
            if(previous is not null&&previous!=json)
            {
                // Ordinal counters cannot attest a different transform. Exact
                // checkpoints remain in the vector DB for selective verification.
                Exec(db,"UPDATE semantic_job SET checkpoint=0 WHERE key=$k",("$k",lease.Key));
                ResetStages(db,lease.Key);
                Exec(db,"UPDATE semantic_work_stage SET checkpoint=0 WHERE job_key=$k",("$k",lease.Key));
            }
            c.CommandText="INSERT INTO semantic_input_plan VALUES($k,$j) ON CONFLICT(job_key) DO UPDATE SET plan_json=excluded.plan_json";c.Parameters.AddWithValue("$j",json);c.ExecuteNonQuery();
            Exec(db,"UPDATE semantic_work_stage SET state='completed',updated_ms=$n WHERE job_key=$k AND stage='validate'",("$k",lease.Key),("$n",Now));tx.Commit();
        }
    }
    public SemanticInputPlan? InputPlan(string key)
    {
        lock(gate){using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT plan_json FROM semantic_input_plan WHERE job_key=$k";c.Parameters.AddWithValue("$k",key);return c.ExecuteScalar() is string json?JsonSerializer.Deserialize<SemanticInputPlan>(json):null;}
    }
}

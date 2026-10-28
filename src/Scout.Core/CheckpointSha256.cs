using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
namespace Scout.Core;

// FIPS 180-4 SHA-256 state for file fingerprints, never for secret/key material.
// Persist only block-aligned states. Final digests remain standard SHA-256,
// preserving all existing content IDs and proof contracts.
internal sealed class CheckpointSha256
{
    static readonly uint[] K={0x428a2f98,0x71374491,0xb5c0fbcf,0xe9b5dba5,0x3956c25b,0x59f111f1,0x923f82a4,0xab1c5ed5,0xd807aa98,0x12835b01,0x243185be,0x550c7dc3,0x72be5d74,0x80deb1fe,0x9bdc06a7,0xc19bf174,0xe49b69c1,0xefbe4786,0x0fc19dc6,0x240ca1cc,0x2de92c6f,0x4a7484aa,0x5cb0a9dc,0x76f988da,0x983e5152,0xa831c66d,0xb00327c8,0xbf597fc7,0xc6e00bf3,0xd5a79147,0x06ca6351,0x14292967,0x27b70a85,0x2e1b2138,0x4d2c6dfc,0x53380d13,0x650a7354,0x766a0abb,0x81c2c92e,0x92722c85,0xa2bfe8a1,0xa81a664b,0xc24b8b70,0xc76c51a3,0xd192e819,0xd6990624,0xf40e3585,0x106aa070,0x19a4c116,0x1e376c08,0x2748774c,0x34b0bcb5,0x391c0cb3,0x4ed8aa4a,0x5b9cca4f,0x682e6ff3,0x748f82ee,0x78a5636f,0x84c87814,0x8cc70208,0x90befffa,0xa4506ceb,0xbef9a3f7,0xc67178f2};
    readonly uint[] h={0x6a09e667,0xbb67ae85,0x3c6ef372,0xa54ff53a,0x510e527f,0x9b05688c,0x1f83d9ab,0x5be0cd19};
    readonly byte[] buffer=new byte[64];int buffered;
    internal long Count {get;private set;}
    internal void Append(ReadOnlySpan<byte> data)
    {
        Count=checked(Count+data.Length);
        if(buffered>0)
        {
            int take=Math.Min(64-buffered,data.Length);data[..take].CopyTo(buffer.AsSpan(buffered));buffered+=take;data=data[take..];
            if(buffered==64){Compress(buffer);buffered=0;}
        }
        while(data.Length>=64){Compress(data[..64]);data=data[64..];}
        if(!data.IsEmpty){data.CopyTo(buffer);buffered=data.Length;}
    }
    void Compress(ReadOnlySpan<byte> block)
    {
        Span<uint> w=stackalloc uint[64];for(int i=0;i<16;i++)w[i]=BinaryPrimitives.ReadUInt32BigEndian(block[(i*4)..]);
        unchecked
        {
            for(int i=16;i<64;i++){uint x=w[i-15],y=w[i-2];w[i]=w[i-16]+(BitOperations.RotateRight(x,7)^BitOperations.RotateRight(x,18)^(x>>3))+w[i-7]+(BitOperations.RotateRight(y,17)^BitOperations.RotateRight(y,19)^(y>>10));}
            uint a=h[0],b=h[1],c=h[2],d=h[3],e=h[4],f=h[5],g=h[6],hh=h[7];
            for(int i=0;i<64;i++)
            {
                uint t1=hh+(BitOperations.RotateRight(e,6)^BitOperations.RotateRight(e,11)^BitOperations.RotateRight(e,25))+((e&f)^(~e&g))+K[i]+w[i];
                uint t2=(BitOperations.RotateRight(a,2)^BitOperations.RotateRight(a,13)^BitOperations.RotateRight(a,22))+((a&b)^(a&c)^(b&c));
                hh=g;g=f;f=e;e=d+t1;d=c;c=b;b=a;a=t1+t2;
            }
            h[0]+=a;h[1]+=b;h[2]+=c;h[3]+=d;h[4]+=e;h[5]+=f;h[6]+=g;h[7]+=hh;
        }
    }
    internal byte[] Finish()
    {
        var copy=new CheckpointSha256();h.CopyTo(copy.h,0);buffer.CopyTo(copy.buffer,0);copy.buffered=buffered;copy.Count=Count;
        Span<byte> padding=stackalloc byte[128];padding.Clear();padding[0]=0x80;
        int length=buffered<56?64-buffered:128-buffered;
        BinaryPrimitives.WriteUInt64BigEndian(padding[(length-8)..],unchecked((ulong)Count*8));copy.Append(padding[..length]);
        var result=new byte[32];for(int i=0;i<8;i++)BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(i*4),copy.h[i]);return result;
    }
    internal byte[] Export()
    {
        if(buffered!=0||Count%64!=0)throw new InvalidOperationException("Un checkpoint SHA-256 requiere bloques completos.");
        var result=new byte[80];"SCTS2561"u8.CopyTo(result);BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(8),Count);
        for(int i=0;i<8;i++)BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(16+i*4),h[i]);
        SHA256.HashData(result.AsSpan(0,48)).CopyTo(result,48);return result;
    }
    internal static CheckpointSha256 Restore(byte[] state,long expectedOffset)
    {
        if(state.Length!=80||!state.AsSpan(0,8).SequenceEqual("SCTS2561"u8)||expectedOffset<0||expectedOffset%64!=0
            ||BinaryPrimitives.ReadInt64LittleEndian(state.AsSpan(8))!=expectedOffset
            ||!CryptographicOperations.FixedTimeEquals(SHA256.HashData(state.AsSpan(0,48)),state.AsSpan(48)))throw new InvalidDataException("Checkpoint SHA-256 inválido.");
        var hash=new CheckpointSha256{Count=expectedOffset};for(int i=0;i<8;i++)hash.h[i]=BinaryPrimitives.ReadUInt32BigEndian(state.AsSpan(16+i*4));return hash;
    }
}

using System;
using System.IO;
using System.Text;
namespace Scout;
internal sealed record NativeAudioCrop(byte[] Bytes,double Start,double End);
internal sealed partial class NativeAudioWindow
{
    internal static NativeAudioCrop Trim(byte[] wave)
    {
        int data=-1,length=0,rate=0,channels=0,bits=0;
        for(int p=12;p+8<=wave.Length;)
        {
            uint n=BitConverter.ToUInt32(wave,p+4);if(n>wave.Length-p-8)throw new InvalidDataException("WAV truncado.");string id=Encoding.ASCII.GetString(wave,p,4);
            if(id=="fmt "&&n>=16){if(BitConverter.ToUInt16(wave,p+8)!=1)throw new InvalidDataException("WAV PCM requerido.");channels=BitConverter.ToUInt16(wave,p+10);rate=BitConverter.ToInt32(wave,p+12);bits=BitConverter.ToUInt16(wave,p+22);}
            if(id=="data"){data=p+8;length=(int)n;break;}p=checked(p+8+(int)n+((int)n&1));
        }
        if(data<0||channels!=1||bits!=16||rate!=16000)throw new InvalidDataException("Formato de ventana de audio inválido.");
        int samples=length/2,block=rate/10,first=-1,last=0;
        for(int start=0;start<samples;start+=block)
        {
            int end=Math.Min(samples,start+block);double sum=0;for(int i=start;i<end;i++){double v=BitConverter.ToInt16(wave,data+i*2)/32768d;sum+=v*v;}
            if(Math.Sqrt(sum/Math.Max(1,end-start))>=.003){if(first<0)first=start;last=end;}
        }
        if(first<0)return new([],0,0);first=Math.Max(0,first-rate/10);last=Math.Min(samples,last+rate/10);
        byte[] output=new byte[44+(last-first)*2];using var stream=new MemoryStream(output);using var writer=new BinaryWriter(stream);writer.Write(Encoding.ASCII.GetBytes("RIFF"));writer.Write(output.Length-8);writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));writer.Write(16);writer.Write((short)1);writer.Write((short)1);writer.Write(rate);writer.Write(rate*2);writer.Write((short)2);writer.Write((short)16);writer.Write(Encoding.ASCII.GetBytes("data"));writer.Write(output.Length-44);writer.Write(wave,data+first*2,output.Length-44);
        return new(output,first/(double)rate,last/(double)rate);
    }
}

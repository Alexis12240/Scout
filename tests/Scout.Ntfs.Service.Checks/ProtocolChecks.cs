using System.Buffers.Binary;
using Scout.Core;

/// <summary>Framing rules of the broker protocol, checked on in-memory streams.</summary>
static class ProtocolChecks
{
    static bool Rejects<T>(Func<Task> action) where T:Exception
    {
        try{action().GetAwaiter().GetResult();}
        catch(T){return true;}
        return false;
    }

    public static void Run(Action<bool,string> check)
    {
        var stream=new MemoryStream();
        NtfsBrokerProtocol.WriteAsync(stream,new NtfsRequest("enum",Position:9,High:77),CancellationToken.None).GetAwaiter().GetResult();
        stream.Position=0;
        var request=NtfsBrokerProtocol.ReadAsync<NtfsRequest>(stream,CancellationToken.None).GetAwaiter().GetResult();
        check(request is {Operation:"enum",Position:9,High:77},"request round-trips with its USN bound");

        var legacy=new MemoryStream();
        byte[] body="{\"Operation\":\"enum\",\"Position\":3}"u8.ToArray();
        byte[] header=new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header,body.Length);
        legacy.Write(header);
        legacy.Write(body);
        legacy.Position=0;
        check(NtfsBrokerProtocol.ReadAsync<NtfsRequest>(legacy,CancellationToken.None).GetAwaiter().GetResult().High==long.MaxValue,
            "a request without High keeps the unbounded default of older clients");

        var truncated=new MemoryStream(header.Concat(body.Take(5)).ToArray());
        check(Rejects<EndOfStreamException>(()=>NtfsBrokerProtocol.ReadAsync<NtfsRequest>(truncated,CancellationToken.None)),"truncated frame is rejected");
        var oversized=new NtfsReply(Error:new string('x',NtfsBrokerProtocol.MaxFrame));
        check(Rejects<InvalidDataException>(()=>NtfsBrokerProtocol.WriteAsync(new MemoryStream(),oversized,CancellationToken.None)),"oversized reply is never written");
    }
}

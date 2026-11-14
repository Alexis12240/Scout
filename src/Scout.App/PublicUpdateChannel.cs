using System;
using Scout.Core;
namespace Scout;
internal static class PublicUpdateChannel
{
    internal const string PublisherKey="MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAtm0YY06Wc3+8ljl7/FqEB/J8ioNPgMasNRolOp4KBwkZVqBzuD/AYjTZz5toQmWIo4EDHE6Ttj7az7fvVh9ivEJxqWrxSgWphXyG0q+P/yPGl3MEUAXYRBS/1NsRr1fDwKovXx08CMzBjyTjx4CkXI5cekcl487fzKw+K4ByeqfPotOK9IhUl+pOjRQwHEAOQnORtcqgDiMRQAVHqqQcpelADEd2Jf5JkMfC/ScLd/LJsor7wdKSTHVtQ0qC80eNx2BPlvIuDpvsZUahUDLaIPLFz82+H4bvZS5s7/l12rSz0H6GcRlqncAC2PJmM7thv1ImN1zBAK+JtR/NTzEIEl2Resp2A7dkIFLWGVwQE9VrcqVK2M7Mu3NUZ2OkLlf5lgv+uGgjZTr/oJnPXRKxnAWxaJNXPThRv+Gcz2WLjjNoVZJCV48h6pNVi/9gR2VjVEz2dMoTlSWTHCqugYDCsOAXaaRt64/kL2Rb/8hMbvApGcPVttkkm+vp2WYPxqyhAgMBAAE=";
    internal static ScoutUpdateSource Source(ScoutUpdateChannel channel)=>new(new Uri("https://raw.githubusercontent.com/Alexis12240/Scout-releases/main/channels/"+channel.ToString().ToLowerInvariant()+".json"),new[]{"raw.githubusercontent.com","github.com","release-assets.githubusercontent.com"});
}

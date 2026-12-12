using System;
using Scout.Core;
namespace Scout;
internal static class PublicUpdateChannel
{
    internal const string PublisherKey=ScoutPublicUpdateDefaults.PublisherKey;
    internal static ScoutUpdateSource Source(ScoutUpdateChannel channel)=>ScoutPublicUpdateDefaults.Source(channel);
}

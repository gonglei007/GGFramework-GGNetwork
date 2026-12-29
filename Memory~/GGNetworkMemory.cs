using System;
using GGFramework.Core.Memory;
using GGFramework.GGNetwork.Transport;

namespace GGFramework.MemoryIntegration
{
    public static class GGNetworkMemory
    {
        public static MemoryAccount Transport(long budget, Func<long> retainedPayload, Func<long> idleCache, Func<bool> idle,
            Action releaseCache, params Func<RawHttpClient>[] clients)
            => MemoryAccount.Owned("GGNetwork", budget, () =>
            {
                long bytes = retainedPayload();
                foreach (var get in clients)
                {
                    var client = get();
                    if (client != null) bytes = checked(bytes + 128 + client.InFlightCount * 512L);
                }
                return bytes;
            }, idleCache, () =>
            {
                foreach (var get in clients)
                    if (get()?.InFlightCount > 0) return false;
                return idle();
            }, releaseCache);
    }
}

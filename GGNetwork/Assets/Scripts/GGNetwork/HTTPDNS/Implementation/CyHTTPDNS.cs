using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GGFramework.GGNetwork.HttpDns;
using UnityEngine;
using Cache = GGFramework.GGNetwork.HTTPDNS.HTTPDNSSystem.Cache;
using Status = GGFramework.GGNetwork.HTTPDNS.HTTPDNSSystem.EStatus;

namespace GGFramework.GGNetwork.HTTPDNS
{
    internal sealed class CyHTTPDNS : HTTPDNS, IDisposable
    {
        private RawHttpDnsProvider provider;
        private HttpDnsResolver resolver;

        public void Init(string apiHost)
        {
            Dispose();
            if (string.IsNullOrWhiteSpace(apiHost)) return;

            // Existing integrations pass host[:port] and use HTTP.
            string address = apiHost.Contains("://") ? apiHost : "http://" + apiHost;
            if (!Uri.TryCreate(address, UriKind.Absolute, out var root))
            {
                Debug.LogWarning("[HttpDNS] Invalid resolver service address.");
                return;
            }

            try
            {
                provider = new RawHttpDnsProvider(new Uri(root, "/v1/dns/query"), 10, allowLegacyHttp: true);
                resolver = new HttpDnsResolver(provider);
            }
            catch (ArgumentException)
            {
                Debug.LogWarning("[HttpDNS] Invalid resolver service address.");
            }
        }

        public void Dispose()
        {
            resolver?.Dispose();
            provider?.Dispose();
            resolver = null;
            provider = null;
        }

        internal string GetCachedAddress(string domain) => Cached(domain)?.Answer.Address.ToString();
        internal string GetCachedHttpRoute(Uri original) =>
            Cached(original.IdnHost)?.GetHttpRoute(original).AbsoluteUri ?? original.AbsoluteUri;

        private HttpDnsResolution Cached(string domain)
        {
            try { return resolver != null && resolver.TryGetCached(domain, out var answer) ? answer : null; }
            catch (ArgumentException) { return null; }
        }

        public async void QueryHost(string domain, Action<Cache, Status, string> callback)
        {
            var result = await Resolve(domain);
            var cache = ToCache(result);
            callback?.Invoke(cache, cache != null ? Status.RET_SUCCESS : Status.RET_ERROR_RESULT,
                cache != null ? "OK" : "No usable DNS record");
        }

        public async void QueryHosts(string[] domains, Action<List<Cache>, Status, string> callback)
        {
            var results = await Task.WhenAll((domains ?? Array.Empty<string>()).Select(Resolve));
            var caches = results.Select(ToCache).Where(cache => cache != null).ToList();
            callback?.Invoke(caches, caches.Count > 0 ? Status.RET_SUCCESS : Status.RET_ERROR_RESULT,
                caches.Count > 0 ? "OK" : "No usable DNS records");
        }

        internal async void Translate(Uri url, Action<string, Status, string> callback)
        {
            var result = await Resolve(url.IdnHost);
            callback?.Invoke(result?.GetHttpRoute(url).AbsoluteUri ?? url.AbsoluteUri,
                result?.Answer != null ? Status.RET_SUCCESS : Status.RET_ERROR_RESULT,
                result?.Answer != null ? "OK" : "No usable DNS record");
        }

        private async Task<HttpDnsResolution> Resolve(string domain)
        {
            var current = resolver;
            if (current == null) return null;
            try
            {
                var result = await current.ResolveAsync(domain);
                return ReferenceEquals(current, resolver) ? result : null;
            }
            catch (ArgumentException) { return null; }
            catch (OperationCanceledException) { return null; }
        }

        private static Cache ToCache(HttpDnsResolution result)
        {
            if (result?.Answer == null) return null;
            var cache = new Cache { domain = result.Domain, ip = result.Answer.Address.ToString(), TTL = result.Answer.TtlSeconds };
            cache.ResetUpdateTime();
            return cache;
        }
    }
}

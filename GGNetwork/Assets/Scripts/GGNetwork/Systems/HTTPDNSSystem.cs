using System;
using System.Collections.Generic;
using UnityEngine;

namespace GGFramework.GGNetwork.HTTPDNS
{
    /// <summary>Compatibility entry for the complete GGNetwork project.</summary>
    public class HTTPDNSSystem : Singleton<HTTPDNSSystem>
    {
        public const int MIN_TTL_SECOND = 2;

        public class Cache
        {
            public string domain;
            public string ip;
            public long updateTime;
            private int ttl = 60;
            public int TTL
            {
                get => ttl;
                set => ttl = Math.Max(MIN_TTL_SECOND, value);
            }

            public int UpdatedTime => (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - updateTime);
            public void ResetUpdateTime() => updateTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        public enum EStatus { RET_SUCCESS = 1000, RET_NO_ON, RET_NO_HOST, RET_ERROR_RESULT }

        private CyHTTPDNS provider;
        private bool on;
        private string apiHost;

        public bool ON
        {
            get => on;
            set
            {
                if (on == value) return;
                on = value;
                if (on) ConfigureProvider();
                else provider?.Dispose();
            }
        }

        internal void Init(HTTPDNSFactory.Provider kind)
        {
            provider?.Dispose();
            provider = HTTPDNSFactory.CreateHTTPDNS(kind);
            on = true;
            ConfigureProvider();
        }

        public void SetAPIHost(string value)
        {
            apiHost = value;
            if (on) ConfigureProvider();
        }

        private void ConfigureProvider()
        {
            if (provider != null) provider.Init(apiHost);
        }

        public string GetURLByIP(string urlOrDomain)
        {
            if (!on || provider == null || string.IsNullOrEmpty(urlOrDomain)) return urlOrDomain;
            if (Uri.TryCreate(urlOrDomain, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttp)
                return provider.GetCachedHttpRoute(url);
            if (Uri.CheckHostName(urlOrDomain) == UriHostNameType.Dns)
                return provider.GetCachedAddress(urlOrDomain) ?? urlOrDomain;
            return urlOrDomain;
        }

        public void TranslateURL(string url, Action<string, EStatus, string> callback)
        {
            if (!on || provider == null || !Uri.TryCreate(url, UriKind.Absolute, out var original))
            {
                callback?.Invoke(url, on ? EStatus.RET_ERROR_RESULT : EStatus.RET_NO_ON, "HttpDNS unavailable");
                return;
            }
            provider.Translate(original, callback);
        }

        public void ParseHost(string domain, Action<Cache, EStatus, string> callback)
        {
            if (!on || provider == null)
            {
                callback?.Invoke(null, on ? EStatus.RET_NO_HOST : EStatus.RET_NO_ON, "HttpDNS unavailable");
                return;
            }
            provider.QueryHost(domain, callback);
        }

        public void ParseHosts(string[] domains, Action<List<Cache>, EStatus, string> callback)
        {
            if (!on || provider == null)
            {
                callback?.Invoke(null, on ? EStatus.RET_NO_HOST : EStatus.RET_NO_ON, "HttpDNS unavailable");
                return;
            }
            provider.QueryHosts(domains, callback);
        }

        public new void OnDestroy()
        {
            provider?.Dispose();
            base.OnDestroy();
        }
    }
}

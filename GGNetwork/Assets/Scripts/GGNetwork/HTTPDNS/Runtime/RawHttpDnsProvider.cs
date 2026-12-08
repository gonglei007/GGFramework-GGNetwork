using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using GGFramework.GGNetwork.Transport;
using UnityEngine;

namespace GGFramework.GGNetwork.HttpDns
{
    /// <summary>Queries a single-record HTTP endpoint using the Chengyu response shape.</summary>
    public sealed class RawHttpDnsProvider : IHttpDnsProvider, IDisposable
    {
        [Serializable]
        private sealed class Response
        {
            public string[] ipv4 = null;
            public int ttl = 0;
        }

        private readonly RawHttpClient client;
        private readonly Uri endpoint;
        private readonly int timeout;

        // Create the provider on the Unity main thread.
        public RawHttpDnsProvider(Uri endpoint, int timeoutSeconds = 10)
            : this(endpoint, timeoutSeconds, allowLegacyHttp: false) { }

        internal RawHttpDnsProvider(Uri endpoint, int timeoutSeconds, bool allowLegacyHttp)
        {
            if (endpoint == null || !endpoint.IsAbsoluteUri || !string.IsNullOrEmpty(endpoint.UserInfo) ||
                !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment) ||
                (endpoint.Scheme != Uri.UriSchemeHttps && !(endpoint.Scheme == Uri.UriSchemeHttp && (endpoint.IsLoopback || allowLegacyHttp))))
                throw new ArgumentException("Use HTTPS or a loopback HTTP endpoint without a query.", nameof(endpoint));
            if (timeoutSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));

            this.endpoint = endpoint;
            timeout = timeoutSeconds;
            client = new RawHttpClient();
        }

        public async Task<HttpDnsAnswer> QueryAsync(string domain, CancellationToken cancellation)
        {
            var query = new UriBuilder(endpoint) { Query = "domain=" + Uri.EscapeDataString(domain) };
            using var exchange = client.Create(new RawHttpRequest(query.Uri.AbsoluteUri, timeoutSeconds: timeout, redirectLimit: 0));
            var snapshot = await exchange.SendAsync(cancellation).ConfigureAwait(false);
            if (!snapshot.Succeeded || string.IsNullOrWhiteSpace(snapshot.Text)) return null;

            Response answer;
            try { answer = JsonUtility.FromJson<Response>(snapshot.Text); }
            catch (ArgumentException) { return null; }

            if (answer?.ipv4 == null || answer.ttl <= 0) return null;
            foreach (string candidate in answer.ipv4)
            {
                if (IPAddress.TryParse(candidate, out var address) &&
                    address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    return new HttpDnsAnswer(address, answer.ttl);
            }
            return null;
        }

        public void Dispose() => client.Dispose();
    }
}

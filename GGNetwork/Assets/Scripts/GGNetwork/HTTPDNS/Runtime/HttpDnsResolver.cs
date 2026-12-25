using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace GGFramework.GGNetwork.HttpDns
{
    public interface IHttpDnsProvider
    {
        Task<HttpDnsAnswer> QueryAsync(string domain, CancellationToken cancellation);
    }

    public sealed class HttpDnsAnswer
    {
        public HttpDnsAnswer(IPAddress address, int ttlSeconds)
        {
            Address = address ?? throw new ArgumentNullException(nameof(address));
            if (ttlSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(ttlSeconds));
            TtlSeconds = ttlSeconds;
        }

        public IPAddress Address { get; }
        public int TtlSeconds { get; }
    }

    public sealed class HttpDnsResolution
    {
        internal HttpDnsResolution(string domain, HttpDnsAnswer answer, bool fromCache)
        {
            Domain = domain;
            Answer = answer;
            FromCache = fromCache;
        }

        public string Domain { get; }
        public HttpDnsAnswer Answer { get; }
        public bool FromCache { get; }

        /// <summary>Apply a matching DNS result to a plain HTTP route. HTTPS keeps its original authority.</summary>
        public Uri GetHttpRoute(Uri original)
        {
            if (original == null) throw new ArgumentNullException(nameof(original));
            if (Answer == null || !original.IsAbsoluteUri || original.Scheme != Uri.UriSchemeHttp ||
                !string.Equals(original.IdnHost.TrimEnd('.'), Domain, StringComparison.OrdinalIgnoreCase))
                return original;

            return new UriBuilder(original) { Host = Answer.Address.ToString() }.Uri;
        }
    }

    /// <summary>Instance-owned DNS cache. The caller owns and disposes the provider.</summary>
    public sealed class HttpDnsResolver : IDisposable
    {
        private readonly object gate = new object();
        private readonly IHttpDnsProvider provider;
        private readonly Func<double> clock;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly Dictionary<string, (HttpDnsAnswer answer, double expires)> cache =
            new Dictionary<string, (HttpDnsAnswer, double)>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TaskCompletionSource<HttpDnsResolution>> pending =
            new Dictionary<string, TaskCompletionSource<HttpDnsResolution>>(StringComparer.OrdinalIgnoreCase);
        private bool disposed;

        public HttpDnsResolver(IHttpDnsProvider provider, Func<double> monotonicSeconds = null)
        {
            this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
            clock = monotonicSeconds ?? (() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
        }

        public bool TryGetCached(string domain, out HttpDnsResolution resolution)
        {
            lock (gate)
            {
                resolution = disposed ? null : ReadCache(Normalize(domain));
                return resolution != null;
            }
        }

        public Task<HttpDnsResolution> ResolveAsync(string domain, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            string key = Normalize(domain);
            TaskCompletionSource<HttpDnsResolution> request;
            CancellationToken ownerToken = default;
            bool start;
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException(nameof(HttpDnsResolver));
                var found = ReadCache(key);
                if (found != null) return Task.FromResult(found);
                start = !pending.TryGetValue(key, out request);
                if (start)
                {
                    request = new TaskCompletionSource<HttpDnsResolution>(TaskCreationOptions.RunContinuationsAsynchronously);
                    pending.Add(key, request);
                    ownerToken = lifetime.Token;
                }
            }

            if (start) _ = CompleteQueryAsync(key, request, ownerToken);
            return cancellation.CanBeCanceled ? WaitForCallerAsync(request.Task, cancellation) : request.Task;
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                foreach (var request in pending.Values) request.TrySetCanceled();
                pending.Clear();
                cache.Clear();
            }

            try { lifetime.Cancel(); }
            finally { lifetime.Dispose(); }
        }

        private HttpDnsResolution ReadCache(string key)
        {
            if (!cache.TryGetValue(key, out var item)) return null;
            if (clock() < item.expires) return new HttpDnsResolution(key, item.answer, true);
            cache.Remove(key);
            return null;
        }

        private async Task CompleteQueryAsync(string key, TaskCompletionSource<HttpDnsResolution> request, CancellationToken token)
        {
            HttpDnsAnswer answer = null;
            try
            {
                token.ThrowIfCancellationRequested();
                answer = await provider.QueryAsync(key, token).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                // Treat a provider failure as an unsuccessful lookup. Caller cancellation
                // is limited to that caller; disposal has already canceled all waiters.
                if (!(error is OperationCanceledException && token.IsCancellationRequested))
                    UnityEngine.Debug.LogWarning("[HttpDNS] Lookup failed: " + error.GetType().Name);
            }

            lock (gate)
            {
                if (disposed) return;
                // Keep the request visible to Dispose while the host clock runs.
                try
                {
                    if (answer != null)
                    {
                        double expires = clock() + answer.TtlSeconds;
                        if (disposed) return;
                        cache[key] = (answer, expires);
                    }
                    request.TrySetResult(new HttpDnsResolution(key, answer, false));
                }
                catch (Exception error) { request.TrySetException(error); }
                finally { pending.Remove(key); }
            }
        }

        private static async Task<HttpDnsResolution> WaitForCallerAsync(Task<HttpDnsResolution> shared, CancellationToken token)
        {
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => cancelled.TrySetResult(true)))
            {
                if (await Task.WhenAny(shared, cancelled.Task).ConfigureAwait(false) != shared)
                    token.ThrowIfCancellationRequested();
                return await shared.ConfigureAwait(false);
            }
        }

        private static string Normalize(string domain)
        {
            string name = domain?.Trim().TrimEnd('.');
            if (string.IsNullOrEmpty(name) || Uri.CheckHostName(name) != UriHostNameType.Dns)
                throw new ArgumentException("A DNS hostname is required.", nameof(domain));
            return new System.Globalization.IdnMapping().GetAscii(name).ToLowerInvariant();
        }
    }
}

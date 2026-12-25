using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using GGFramework.GGNetwork.HttpDns;
using NUnit.Framework;

public class TestHttpDnsResolver
{
    private sealed class Provider : IHttpDnsProvider
    {
        public int Calls;
        public Func<CancellationToken, Task<HttpDnsAnswer>> Send;
        public Task<HttpDnsAnswer> QueryAsync(string domain, CancellationToken token)
        {
            Calls++;
            Assert.That(domain, Is.EqualTo("example.test"));
            return Send(token);
        }
    }

    private static HttpDnsAnswer Record(string ip = "192.0.2.1") => new HttpDnsAnswer(IPAddress.Parse(ip), 2);

    [Test]
    public async Task ClockFailureCompletesSharedWaitersAndAllowsRetry()
    {
        var response = new TaskCompletionSource<HttpDnsAnswer>();
        var provider = new Provider { Send = _ => response.Task };
        int ticks = 0;
        using var resolver = new HttpDnsResolver(provider, () =>
            ++ticks == 1 ? throw new InvalidOperationException("clock") : 10);
        var first = resolver.ResolveAsync("example.test");
        var second = resolver.ResolveAsync("EXAMPLE.test");
        response.SetResult(Record());
        Assert.AreSame(first, second);
        Assert.AreSame(first, await Task.WhenAny(first, Task.Delay(5000)));
        Assert.IsTrue(first.IsFaulted);
        Assert.IsInstanceOf<InvalidOperationException>(first.Exception.InnerException);
        Assert.IsNotNull((await resolver.ResolveAsync("example.test")).Answer);
        Assert.AreEqual(2, provider.Calls);
    }

    [Test]
    public void ClockDisposingResolverCancelsCurrentRequest()
    {
        var provider = new Provider { Send = _ => Task.FromResult(Record()) };
        HttpDnsResolver resolver = null;
        resolver = new HttpDnsResolver(provider, () => { resolver.Dispose(); return 0; });
        Assert.IsTrue(resolver.ResolveAsync("example.test").IsCanceled);
    }

    [Test]
    public async Task RefreshUsesExactTtlAndFailureKeepsOriginalRoute()
    {
        double now = 10;
        HttpDnsAnswer next = Record();
        var provider = new Provider { Send = _ => Task.FromResult(next) };
        using var resolver = new HttpDnsResolver(provider, () => now);
        var original = new Uri("http://example.test:8051/status?q=1");
        var first = await resolver.ResolveAsync("Example.Test.");
        var cached = await resolver.ResolveAsync("example.test");
        Assert.That(first.FromCache, Is.False);
        Assert.That(cached.FromCache, Is.True);
        Assert.That(cached.GetHttpRoute(original).AbsoluteUri, Is.EqualTo("http://192.0.2.1:8051/status?q=1"));
        var secure = new Uri("https://example.test/status");
        Assert.That(cached.GetHttpRoute(secure), Is.SameAs(secure));
        Assert.That(provider.Calls, Is.EqualTo(1));

        now = 12;
        next = Record("192.0.2.2");
        Assert.That(resolver.TryGetCached("example.test", out _), Is.False);
        Assert.That((await resolver.ResolveAsync("example.test")).Answer.Address.ToString(), Is.EqualTo("192.0.2.2"));
        now = 14;
        next = null;
        var failure = await resolver.ResolveAsync("example.test");
        Assert.That(failure.GetHttpRoute(original), Is.SameAs(original));
        Assert.That(resolver.TryGetCached("example.test", out _), Is.False);
        Assert.That(provider.Calls, Is.EqualTo(3));
    }

    [Test]
    public async Task SharedLookupSurvivesIndividualCallerCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var response = new TaskCompletionSource<HttpDnsAnswer>();
        var provider = new Provider { Send = _ => response.Task };
        using var resolver = new HttpDnsResolver(provider);
        var one = resolver.ResolveAsync("example.test", cancellation.Token);
        var two = resolver.ResolveAsync("Example.Test.");
        cancellation.Cancel();
        var completed = await Task.WhenAny(one, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.That(completed, Is.SameAs(one));
        Assert.That(one.IsCanceled, Is.True);
        Assert.That(two.IsCompleted, Is.False);
        response.SetResult(Record());
        Assert.That((await two).Answer, Is.Not.Null);
        Assert.That(provider.Calls, Is.EqualTo(1));
    }

    [Test]
    public void DisposedResolverCancelsWaitersAndDoesNotWriteLateAnswer()
    {
        var response = new TaskCompletionSource<HttpDnsAnswer>();
        int clockReads = 0;
        var provider = new Provider { Send = _ => response.Task };
        using var resolver = new HttpDnsResolver(provider, () => { clockReads++; return 0; });
        var wait = resolver.ResolveAsync("example.test");
        resolver.Dispose();
        Assert.That(wait.IsCanceled, Is.True);
        response.SetResult(Record());
        Assert.That(clockReads, Is.Zero);
        Assert.That(resolver.TryGetCached("example.test", out _), Is.False);
    }
}

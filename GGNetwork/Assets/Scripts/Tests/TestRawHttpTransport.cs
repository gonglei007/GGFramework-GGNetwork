using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GGFramework.GGNetwork;
using GGFramework.GGNetwork.Transport;
using NUnit.Framework;
using SimpleJson;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

public class TestRawHttpTransport
{
    [UnityTest]
    public IEnumerator LoopbackCancellationSnapshotsAndLegacyPolicy()
    {
        bool reloadOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
        var reloadOptions = EditorSettings.enterPlayModeOptions;
        try
        {
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload | EnterPlayModeOptions.DisableSceneReload;
            yield return new EnterPlayMode(false);

            using var server = new Loopback();
            yield return CancelsQueuedAndOwnedRequests(server);
            yield return CancelsActiveRequest(server);
            yield return RetainsProtocolErrorSnapshot(server);
            yield return CanDisableRedirects(server);
            yield return PreservesLegacyHeadersAndEnvelope(server);

            yield return new ExitPlayMode();
        }
        finally
        {
            EditorSettings.enterPlayModeOptions = reloadOptions;
            EditorSettings.enterPlayModeOptionsEnabled = reloadOptionsEnabled;
        }
    }

    private static IEnumerator CancelsQueuedAndOwnedRequests(Loopback server)
    {
        using var client = new RawHttpClient();
        using var token = new CancellationTokenSource();
        using var queued = client.Create(new RawHttpRequest(server.Url));
        Task.Run(() =>
        {
            _ = queued.SendAsync(token.Token);
            token.Cancel();
        }).GetAwaiter().GetResult();

        yield return Until(() => queued.Completion.IsCompleted);
        Assert.That(queued.Completion.IsCanceled, Is.True);
        Assert.That(queued.Response.Cancelled, Is.True);
        Assert.That(client.StartedCount, Is.Zero);
        Assert.That(client.ReleasedNativeCount, Is.Zero);

        using var unsent = client.Create(new RawHttpRequest(server.Url));
        client.Dispose();
        Assert.That(unsent.Completion.IsCanceled, Is.True);
        Assert.That(client.CancelledCount, Is.EqualTo(2));
        Assert.That(client.InFlightCount, Is.Zero);
        Assert.Throws<ObjectDisposedException>(() => client.Create(new RawHttpRequest(server.Url)));
    }

    private static IEnumerator CancelsActiveRequest(Loopback server)
    {
        var arrival = server.AcceptAsync();
        using var client = new RawHttpClient();
        using var token = new CancellationTokenSource();
        using var exchange = client.Create(new RawHttpRequest(server.Url));
        var pending = exchange.SendAsync(token.Token);
        yield return Until(() => arrival.IsCompleted);
        using var accepted = arrival.GetAwaiter().GetResult();

        token.Cancel();
        yield return Until(() => pending.IsCompleted);
        Assert.That(pending.IsCanceled, Is.True);
        Assert.That(client.StartedCount, Is.EqualTo(1));
        Assert.That(client.CancelledCount, Is.EqualTo(1));
        Assert.That(client.ReleasedNativeCount, Is.EqualTo(1));
        Assert.That(client.InFlightCount, Is.Zero);
    }

    private static IEnumerator RetainsProtocolErrorSnapshot(Loopback server)
    {
        const string body = "当前不可用";
        var sent = server.ReplyAsync("503 Service Unavailable", body);
        using var client = new RawHttpClient();
        using var exchange = client.Create(new RawHttpRequest(server.Url));
        int mainThread = Thread.CurrentThread.ManagedThreadId;
        var pending = exchange.SendAsync();
        Assert.That(exchange.SendAsync(), Is.SameAs(pending));
        yield return Until(() => pending.IsCompleted && sent.IsCompleted);
        sent.GetAwaiter().GetResult();

        var snapshot = pending.GetAwaiter().GetResult();
        exchange.Dispose();
        client.Dispose();
        Assert.That(snapshot.StatusCode, Is.EqualTo(503));
        Assert.That(snapshot.Succeeded, Is.False);
        Assert.That(snapshot.Text, Is.EqualTo(body));
        Assert.That(snapshot.Header("x-loopback"), Is.EqualTo("test"));
        var copy = snapshot.Bytes;
        copy[0] = 0;
        Assert.That(Encoding.UTF8.GetString(snapshot.Bytes), Is.EqualTo(body));
        Assert.That(snapshot.CompletionThreadId, Is.EqualTo(mainThread));
        Assert.That(client.ReleasedNativeCount, Is.EqualTo(1));
        Assert.That(client.CompletedCount, Is.EqualTo(1));
    }

    private static IEnumerator CanDisableRedirects(Loopback server)
    {
        var sent = server.ReplyAsync("307 Temporary Redirect", "{}", $"Location: {server.Url}another-route\r\n");
        using var client = new RawHttpClient();
        using var exchange = client.Create(new RawHttpRequest(server.Url, redirectLimit: 0));
        var pending = exchange.SendAsync();
        yield return Until(() => pending.IsCompleted && sent.IsCompleted);
        sent.GetAwaiter().GetResult();
        Assert.That(pending.Result.StatusCode, Is.EqualTo(307));
        Assert.That(pending.Result.Succeeded, Is.False);
    }

    private static IEnumerator PreservesLegacyHeadersAndEnvelope(Loopback server)
    {
        var system = HttpNetworkSystem.Instance;
        bool oldErrorPolicy = system.CheckLogicErrorCode;
        string oldToken = HttpNetworkSystem.Token;
        string oldDevice = NetworkConst.deviceUID;
        string oldChannel = NetworkConst.channel;
        string oldVersion = NetworkConst.clientVersion;
        try
        {
            system.CheckLogicErrorCode = true;
            HttpNetworkSystem.Token = "transport-test";
            NetworkConst.deviceUID = "loopback-device";
            NetworkConst.channel = "loopback-channel";
            NetworkConst.clientVersion = "test-version";
            var sent = server.ReplyAsync("200 OK", "{\"code\":409,\"msg\":\"business-error\"}");
            JsonObject callback = null;
            var uri = new Uri(server.Url);
            var request = system.HTTPFactory.CreateHTTPRequest(uri);
            request.CreateGetRequest(uri, HttpNetworkSystem.ExceptionAction.Ignore, value => callback = value);
            request.SendRequest();
            yield return Until(() => callback != null && sent.IsCompleted);

            string headers = sent.GetAwaiter().GetResult();
            Assert.That(headers, Does.Contain("Authorization: Bearer transport-test").IgnoreCase);
            Assert.That(headers, Does.Contain("x-deviceId: loopback-device").IgnoreCase);
            Assert.That(headers, Does.Contain("x-channel: loopback-channel").IgnoreCase);
            Assert.That(headers, Does.Contain("x-version: test-version").IgnoreCase);
            Assert.That(request.GetState(), Is.EqualTo(HTTPRequest.States.Finished));
            Assert.That(callback["message"], Is.EqualTo("business-error"));
        }
        finally
        {
            system.CheckLogicErrorCode = oldErrorPolicy;
            HttpNetworkSystem.Token = oldToken;
            NetworkConst.deviceUID = oldDevice;
            NetworkConst.channel = oldChannel;
            NetworkConst.clientVersion = oldVersion;
        }
    }

    private static IEnumerator Until(Func<bool> condition)
    {
        double deadline = Time.realtimeSinceStartupAsDouble + 10;
        while (!condition() && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
        Assert.That(condition(), Is.True, "Loopback request did not complete within 10 seconds.");
    }

    private sealed class Loopback : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        internal string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";

        internal Loopback() => listener.Start();

        internal Task<TcpClient> AcceptAsync() => listener.AcceptTcpClientAsync();

        internal async Task<string> ReplyAsync(string status, string body, string extraHeaders = "")
        {
            using var client = await AcceptAsync().ConfigureAwait(false);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
            var headers = new StringBuilder();
            string line;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync().ConfigureAwait(false)))
                headers.AppendLine(line);

            var bytes = Encoding.UTF8.GetBytes(body);
            var response = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nX-Loopback: test\r\n{extraHeaders}Connection: close\r\n\r\n");
            await stream.WriteAsync(response, 0, response.Length).ConfigureAwait(false);
            await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            return headers.ToString();
        }

        public void Dispose() => listener.Stop();
    }
}

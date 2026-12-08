using System;
using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GGFramework.GGNetwork;
using GGFramework.GGNetwork.Transport;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

public class TestDownloadSystem
{
    [UnityTest]
    public IEnumerator FileCommitCancellationAndPathOwnership()
    {
        bool optionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
        var options = EditorSettings.enterPlayModeOptions;
        string directory = Path.Combine(Path.GetTempPath(), "GGNetwork-download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload | EnterPlayModeOptions.DisableSceneReload;
            yield return new EnterPlayMode(false);

            bool wasQuitting = SingletonLifetime.IsQuitting;
            var host = new GameObject("GGNetwork download fixture");
            try
            {
                var downloads = host.AddComponent<DownloadSystem>();
                using var server = new DownloadServer();
                yield return CommitsAndRejectsSamePath(downloads, server, directory);
                yield return CancelsOnlyRequestedTask(downloads, server, directory);
                yield return RetriesWithoutTouchingDestination(downloads, server, directory);
                yield return PreservesExistingFileWhenCommitFails(downloads, server, directory);
                yield return CancelsPendingAndDisablesCleanly(downloads, server, directory);
                yield return DriverStopsFileTransfersAndRestarts(server, directory);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                SingletonLifetime.IsQuitting = wasQuitting;
            }

            yield return new ExitPlayMode();
        }
        finally
        {
            EditorSettings.enterPlayModeOptions = options;
            EditorSettings.enterPlayModeOptionsEnabled = optionsEnabled;
            Directory.Delete(directory, true);
        }
    }

    private static IEnumerator CommitsAndRejectsSamePath(DownloadSystem downloads, DownloadServer server, string directory)
    {
        var response = server.Add("held", "new-content", hold: true);
        var rejected = server.Add("rejected", "other-content");
        string path = Path.Combine(directory, "shared.bin");
        File.WriteAllText(path, "old-content");
        string result = null;
        string otherResult = "pending";
        bool committedAtFinalProgress = false;
        int total = 0;

        var task = downloads.RequestDownloadTask(server.Url("held"), path,
            progress => { if (progress == 1) committedAtFinalProgress = File.ReadAllText(path) == "new-content"; },
            length => total = length, value => result = value);
        string alias = Path.Combine(directory, "unused", "..", "shared.bin");
        downloads.RequestDownload(server.Url("rejected"), alias, null, null, value => otherResult = value);

        yield return Until(() => response.Started && Parts(directory).Length == 1 && otherResult == null);
        Assert.That(File.ReadAllText(path), Is.EqualTo("old-content"));
        Assert.That(rejected.Attempts, Is.Zero);

        response.Release();
        yield return Until(() => task.IsDone);
        Assert.That(result, Is.EqualTo(server.Url("held")));
        Assert.That(total, Is.EqualTo("new-content".Length));
        Assert.That(committedAtFinalProgress, Is.True);
        Assert.That(File.ReadAllText(path), Is.EqualTo("new-content"));
        Assert.That(Parts(directory), Is.Empty);
        Assert.That(task.Cancel(), Is.False);
    }

    private static IEnumerator CancelsOnlyRequestedTask(DownloadSystem downloads, DownloadServer server, string directory)
    {
        var cancelled = server.Add("cancel", "partial-file", hold: true);
        var independent = server.Add("independent", "independent-file", hold: true);
        server.Add("reuse", "replacement");
        string path = Path.Combine(directory, "cancel.bin");
        string independentPath = Path.Combine(directory, "independent.bin");
        File.WriteAllText(path, "keep");
        int cancelledCompletions = 0;
        string independentResult = null;

        var task = downloads.RequestDownloadTask(server.Url("cancel"), path, null, null, _ => cancelledCompletions++);
        downloads.RequestDownload(server.Url("independent"), independentPath, null, null, value => independentResult = value);
        yield return Until(() => cancelled.Started && independent.Started && Parts(directory).Length == 2);

        Task<bool> requestCancel = Task.Run(() => task.Cancel());
        yield return Until(() => requestCancel.IsCompleted && task.IsDone);
        Assert.That(requestCancel.Result, Is.True);
        Assert.That(task.Cancel(), Is.False);
        Assert.That(cancelledCompletions, Is.Zero);
        Assert.That(File.ReadAllText(path), Is.EqualTo("keep"));
        Assert.That(Parts(directory), Has.Length.EqualTo(1));
        Assert.That(independentResult, Is.Null);

        independent.Release();
        cancelled.Release();
        string reused = null;
        downloads.RequestDownload(server.Url("reuse"), path, null, null, value => reused = value);
        yield return Until(() => reused != null && independentResult != null);
        Assert.That(File.ReadAllText(path), Is.EqualTo("replacement"));
        Assert.That(File.ReadAllText(independentPath), Is.EqualTo("independent-file"));
        Assert.That(cancelledCompletions, Is.Zero);
        Assert.That(Parts(directory), Is.Empty);
    }

    private static IEnumerator RetriesWithoutTouchingDestination(DownloadSystem downloads, DownloadServer server, string directory)
    {
        var response = server.Add("retry", "retry-success", failFirst: true);
        string path = Path.Combine(directory, "retry.bin");
        File.WriteAllText(path, "last-good");
        string result = null;
        var task = downloads.RequestDownloadTask(server.Url("retry"), path, null, null, value => result = value);

        yield return Until(() => response.Started && Parts(directory).Length == 0);
        Assert.That(File.ReadAllText(path), Is.EqualTo("last-good"));
        Assert.That(task.IsDone, Is.False);
        string rejected = "pending";
        downloads.RequestDownload(server.Url("retry"), path, null, null, value => rejected = value);
        yield return Until(() => rejected == null);
        Assert.That(response.Attempts, Is.EqualTo(1));

        yield return Until(() => task.IsDone);
        Assert.That(response.Attempts, Is.EqualTo(2));
        Assert.That(result, Is.EqualTo(server.Url("retry")));
        Assert.That(File.ReadAllText(path), Is.EqualTo("retry-success"));
        Assert.That(Parts(directory), Is.Empty);
    }

    private static IEnumerator PreservesExistingFileWhenCommitFails(DownloadSystem downloads, DownloadServer server, string directory)
    {
        if (Application.platform != RuntimePlatform.WindowsEditor) yield break;

        server.Add("locked", "never-committed");
        string path = Path.Combine(directory, "locked.bin");
        File.WriteAllText(path, "last-good");
        string result = "pending";

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            LogAssert.Expect(LogType.Error, new Regex(@"\[Download\] Could not commit file:"));
            var task = downloads.RequestDownloadTask(server.Url("locked"), path, null, null, value => result = value);
            yield return Until(() => task.IsDone);
            Assert.That(result, Is.Null);
            Assert.That(File.ReadAllText(path), Is.EqualTo("last-good"));
            Assert.That(Parts(directory), Is.Empty);
        }
    }

    private static IEnumerator CancelsPendingAndDisablesCleanly(DownloadSystem downloads, DownloadServer server, string directory)
    {
        var pending = server.Add("pending", "unused");
        string path = Path.Combine(directory, "pending.bin");
        int completions = 0;
        var queued = downloads.RequestDownloadTask(server.Url("pending"), path, null, null, _ => completions++);
        downloads.ClearDownLoad();
        yield return Until(() => queued.IsDone);
        Assert.That(pending.Attempts, Is.Zero);
        Assert.That(File.Exists(path), Is.False);

        var active = server.Add("disable", "partial-file", hold: true);
        var running = downloads.RequestDownloadTask(server.Url("disable"), path, null, null, _ => completions++);
        yield return Until(() => active.Started && Parts(directory).Length == 1);
        downloads.enabled = false;
        Assert.That(running.IsDone, Is.True);
        Assert.That(File.Exists(path), Is.False);
        Assert.That(Parts(directory), Is.Empty);
        Assert.That(completions, Is.Zero);
        active.Release();
    }

    private static IEnumerator DriverStopsFileTransfersAndRestarts(DownloadServer server, string directory)
    {
        var response = server.Add("driver-stop", "partial-file", hold: true);
        server.Add("driver-reopen", "complete");
        string path = Path.Combine(directory, "driver.bin");
        int completions = 0;
        using var owner = new FileDownloadClient();
        var task = owner.Download(server.Url("driver-stop"), path, complete: _ => completions++);
        yield return Until(() => response.Started && Parts(directory).Length == 1);

        var driver = HttpRequestDriver.Instance;
        driver.enabled = false;
        try
        {
            Assert.That(task.IsCancellationRequested && task.IsDone, Is.True);
            Assert.That(completions, Is.Zero);
            Assert.That(Parts(directory), Is.Empty);
            Assert.That(File.Exists(path), Is.False);
        }
        finally
        {
            driver.enabled = true;
            response.Release();
        }

        using var reopened = new FileDownloadClient();
        var fresh = reopened.Download(server.Url("driver-reopen"), path, complete: _ => completions++);
        yield return Until(() => fresh.IsDone);
        Assert.That(completions, Is.EqualTo(1));
        Assert.That(File.ReadAllText(path), Is.EqualTo("complete"));
    }

    private static string[] Parts(string directory) => Directory.GetFiles(directory, ".ggdownload-*.part");

    private static IEnumerator Until(Func<bool> predicate, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        double deadline = Time.realtimeSinceStartupAsDouble + 12;
        while (!predicate() && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
        Assert.That(predicate(), Is.True, $"Timed out waiting for the download fixture at line {line}.");
    }

    private sealed class DownloadServer : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly ConcurrentDictionary<string, Response> responses = new();

        public DownloadServer()
        {
            listener.Start();
            _ = Accept();
        }

        public string Url(string name) => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/{name}";

        public Response Add(string name, string body, bool hold = false, bool failFirst = false)
        {
            var response = new Response(body, hold, failFirst);
            Assert.That(responses.TryAdd("/" + name, response), Is.True);
            return response;
        }

        private async Task Accept()
        {
            try
            {
                while (true) _ = Respond(await listener.AcceptTcpClientAsync().ConfigureAwait(false));
            }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }

        private async Task Respond(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                    string line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (line == null || !responses.TryGetValue(line.Split(' ')[1], out var response)) return;
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync().ConfigureAwait(false))) { }
                    await response.Send(stream).ConfigureAwait(false);
                }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }
        }

        public void Dispose()
        {
            listener.Stop();
            foreach (var response in responses.Values) response.Release();
        }

        internal sealed class Response
        {
            private readonly byte[] body;
            private readonly bool failFirst;
            private readonly TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private int attempts;
            private int started;

            public Response(string body, bool hold, bool failFirst)
            {
                this.body = Encoding.UTF8.GetBytes(body);
                this.failFirst = failFirst;
                if (!hold) Release();
            }

            public int Attempts => Volatile.Read(ref attempts);
            public bool Started => Volatile.Read(ref started) != 0;
            public void Release() => release.TrySetResult(true);

            public async Task Send(NetworkStream stream)
            {
                bool error = Interlocked.Increment(ref attempts) == 1 && failFirst;
                string status = error ? "503 Service Unavailable" : "200 OK";
                int length = error ? 0 : body.Length;
                byte[] headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(headers, 0, headers.Length).ConfigureAwait(false);
                int chunk = length / 2;
                if (chunk > 0) await stream.WriteAsync(body, 0, chunk).ConfigureAwait(false);
                Volatile.Write(ref started, 1);
                await release.Task.ConfigureAwait(false);
                if (length > chunk) await stream.WriteAsync(body, chunk, length - chunk).ConfigureAwait(false);
            }
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GGFramework.GGNetwork.Transport;
using UnityEngine;
using UnityEngine.Networking;

public sealed class TransportAcceptance : MonoBehaviour
{
    public string endpointSetting;
    public int requestTimeout;
    public GameObject legacyPrefab;
    readonly List<string> passed = new List<string>();
    string endpoint, report, data;
    int main;
    bool done;

    public static string Arg(string key)
    {
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, key);
        if(index < 0 || index + 1 == args.Length) throw new ArgumentException(key);
        return args[index + 1];
    }

    void Start()
    {
        report = Arg("--transport-report");
        endpoint = Arg("--transport-url");
        data = Arg("--transport-data");
        Directory.CreateDirectory(data);
        main = Thread.CurrentThread.ManagedThreadId;
        StartCoroutine(Run());
    }

    void Check(bool condition, string name)
    {
        if (!condition)
        {
            Finish(false, name);
            throw new InvalidOperationException(name);
        }
        passed.Add(name);
    }

    void Finish(bool success, string status)
    {
        if (done) return;
        done = true;
        File.WriteAllLines(report, new[] { "result=" + (success ? "PASS" : "FAIL"), "status=" + status,
            "checks=" + passed.Count, "unity=" + Application.unityVersion }.Concat(passed));
        Application.Quit(success ? 0 : 1);
    }

    IEnumerator Wait(Func<bool> ready, string name, double seconds = 15)
    {
        double end = Time.realtimeSinceStartupAsDouble + seconds;
        while (!ready() && Time.realtimeSinceStartupAsDouble < end) yield return null;
        if(!ready()) Check(false, "timeout " + name);
    }

    RawHttpExchange Get(RawHttpClient c, string path, int timeout = 8, int? redirects = null)
        => c.Create(new RawHttpRequest(endpoint + path, timeoutSeconds: timeout, redirectLimit: redirects));

    bool NoPart() => !Directory.EnumerateFiles(data, ".ggdownload-*.part").Any();

    // The worker samples only the monotonic clock and atomic counters, never Unity objects.
    sealed class Heartbeat : IDisposable
    {
        readonly System.Diagnostics.Stopwatch clock;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly Thread thread;
        long lastPoll, maxDelay, maxTick, ticks;
        public Heartbeat(System.Diagnostics.Stopwatch timer)
        {
            clock = timer;
            thread = new Thread(Sample) { IsBackground = true };
            thread.Start();
        }
        public void Poll(long now) => Interlocked.Exchange(ref lastPoll, now);
        void Sample()
        {
            long previous = 0;
            while (!stop.WaitOne(50))
            {
                long now = clock.ElapsedMilliseconds;
                maxDelay = Math.Max(maxDelay, now - Interlocked.Read(ref lastPoll));
                maxTick = Math.Max(maxTick, now - previous);
                previous = now;
                ticks++;
            }
        }
        public string Summary()
        {
            stop.Set();
            thread.Join();
            return $"worker ticks={ticks} maxPollAgeMs={maxDelay} maxTickMs={maxTick}";
        }
        public void Dispose()
        {
            stop.Set();
            thread.Join();
            stop.Dispose();
        }
    }

    // Test-only instrumentation for Mono. Observe the exact operation, not another GET.
    static UnityWebRequestAsyncOperation Observe(RawHttpExchange exchange, bool detach)
    {
        const System.Reflection.BindingFlags flags =
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var field = typeof(RawHttpExchange).GetField("operation", flags);
        var operation = (UnityWebRequestAsyncOperation)field.GetValue(exchange);
        if (detach)
        {
            var method = typeof(RawHttpExchange).GetMethod("OnCompleted", flags);
            operation.completed -= (Action<AsyncOperation>)method.CreateDelegate(typeof(Action<AsyncOperation>), exchange);
        }
        return operation;
    }


    // Time the actual public API. No certificate override, retry or second Transport send.
    IEnumerator CheckHttps(RawHttpClient client)
    {
        const int requestSeconds = 12;
        const int observeMs = 15000;
        string url = Arg("--transport-https");
        var target = new Uri(url);
        if (url != "https://example.com/" && url != "https://example.org/" &&
            url != $"https://127.0.0.1:{target.Port}/")
            throw new ArgumentException("Unexpected example endpoint");
        bool paired = Environment.GetCommandLineArgs().Contains("--paired");
        string scenario = Environment.GetCommandLineArgs().Contains("--observe") ? Arg("--observe") : "https";
        bool detach = scenario == "missed" || scenario == "cancel";
        if (scenario != "https")
        {
            if (paired || !new Uri(endpoint).IsLoopback ||
                !new[] { "normal", "pending", "freeze", "missed", "cancel" }.Contains(scenario))
                throw new ArgumentException("Invalid local observation case");
            url = endpoint + "/observe?case=" + scenario;
        }
        // Only the silent HTTP fixture must outlive the 15 s observer. Public HTTPS stays at 12 s.
        int timeout = scenario == "pending" ? 20 : requestSeconds;
        using var tls = client.Create(new RawHttpRequest(url, timeoutSeconds: timeout));
        using var control = paired ? UnityWebRequest.Get(url) : null;
        string trace = Path.Combine(data, "timing.txt");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Mark(string message) => File.AppendAllText(trace,
            $"{clock.ElapsedMilliseconds} {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()} {message}\n");
        int started = client.StartedCount, released = client.ReleasedNativeCount;
        using var pulse = new Heartbeat(clock);
        Mark($"begin scenario={scenario} timeout={timeout}");
        var task = tls.SendAsync();
        long sent = clock.ElapsedMilliseconds;
        var op = Observe(tls, detach);
        long witness = -1;
        if (op != null) op.completed += _ => Interlocked.Exchange(ref witness, clock.ElapsedMilliseconds);
        Mark($"sent count={client.StartedCount - started} returnedMs={sent} detached={detach}");
        if (paired)
        {
            control.timeout = requestSeconds;
            control.SendWebRequest();
            Mark("control-sent");
        }
        bool observed = false, compared = !paired, valid = false;
        long last = 0, gap = 0, nativeDone = -1, firstPending = -1;
        bool froze = false;
        int pendingFrames = 0;
        while (true)
        {
            long now = clock.ElapsedMilliseconds;
            gap = Math.Max(gap, now - last);
            last = now;
            pulse.Poll(now);
            if (scenario == "freeze" && !froze && now >= 100)
            {
                froze = true;
                Mark("freeze");
                Thread.Sleep(15500);
                yield return null;
                continue;
            }
            if (op != null && op.isDone && nativeDone < 0) nativeDone = now;
            if (!tls.IsDone && nativeDone >= 0)
            {
                if (firstPending < 0) firstPending = now;
                pendingFrames++;
                if (scenario == "cancel") tls.Abort();
            }
            if (!observed && tls.IsDone)
            {
                var response = tls.Response;
                observed = true;
                valid = task.IsCompletedSuccessfully && response.Succeeded && response.StatusCode == 200 &&
                    response.Text.Contains("Example Domain") && !response.Cancelled &&
                    response.CompletionThreadId == main && client.StartedCount == started + 1 &&
                    client.ReleasedNativeCount == released + 1 && client.InFlightCount == 0 && now < observeMs;
                Mark($"transport status={response.StatusCode} result={response.Result} bytes={response.DownloadedBytes} " +
                    $"main={response.CompletionThreadId == main} released={client.ReleasedNativeCount - released} " +
                    $"cancelled={response.Cancelled} valid={valid}");
            }
            if (!compared && control.isDone)
            {
                compared = true;
                Mark($"native status={control.responseCode} result={control.result} bytes={control.downloadedBytes} " +
                    $"marker={control.downloadHandler.text.Contains("Example Domain")}");
            }
            if ((observed && compared) || now >= observeMs) break;
            yield return null;
        }
        Mark(pulse.Summary());
        Mark($"operation doneMs={nativeDone} eventMs={Interlocked.Read(ref witness)} firstPendingMs={firstPending} " +
            $"pendingFrames={pendingFrames} task={task.Status} exchangeDone={tls.IsDone}");
        Mark($"end maxFrameGapMs={gap} inFlight={client.InFlightCount} observed={observed} controlDone={compared}");
        if (!observed)
        {
            tls.Abort();
            Mark($"watchdog released={client.ReleasedNativeCount - released} inFlight={client.InFlightCount} " +
                $"cancelled={task.IsCanceled}");
        }
        if (scenario != "https")
        {
            // Keep fixture results distinct from external acceptance, including the late 200 case.
            bool clean = client.StartedCount == started + 1 && client.ReleasedNativeCount == released + 1 &&
                client.InFlightCount == 0 && tls.Response.CompletionThreadId == main;
            bool success = observed && task.IsCompletedSuccessfully && tls.Response.StatusCode == 200 &&
                tls.Response.Text == "observed" && clock.ElapsedMilliseconds < observeMs;
            bool passedCase = clean && (scenario == "cancel" ? task.IsCanceled && observed : success);
            Finish(passedCase, "fixture-" + scenario);
            yield break;
        }
        Check(valid, observed ? "verified HTTPS using default certificate handler " +
            tls.Response.StatusCode + " " + tls.Response.Result : "timeout HTTPS");
    }


    IEnumerator Run()
    {
        Check(Application.platform == RuntimePlatform.WindowsPlayer && IntPtr.Size == 8 && Type.GetType("Mono.Runtime") != null,
            "Windows x64 Mono Player");
        Check(endpointSetting == "legacy-profile-catalog" && requestTimeout == 8 && legacyPrefab &&
            legacyPrefab.GetComponent<TransportAcceptance>(), "serialized scene and prefab loaded");
        using var client = new RawHttpClient();
        var ok = Get(client, "/ok?id=once");
        Task<RawHttpResponse> first = null, second = null;
        var worker = Task.Run(() => { first = ok.SendAsync(); second = ok.SendAsync(); });
        yield return Wait(() => worker.IsCompleted && ok.IsDone, "worker send");
        Check(!worker.IsFaulted && first == second && first.IsCompletedSuccessfully && client.StartedCount == 1,
            "worker dispatch, repeated SendAsync returns same task, sent once");
        var snapshot = first.Result;
        ok.Dispose();
        var bytes = snapshot.Bytes;
        bytes[0] = 0;
        Check(snapshot.StatusCode == 200 && snapshot.Succeeded && snapshot.Text == "ok" &&
            snapshot.Header("x-fixture") == "ok" && snapshot.Bytes[0] == (byte)'o' &&
            snapshot.DownloadedBytes == 2 && snapshot.CompletionThreadId == main, "response snapshot survives release and clones bytes");
        using (var seen = Get(client, "/count?key=once"))
        {
            yield return seen.Send();
            Check(seen.Response.Text == "1", "server saw a single request");
        }
        using(var missing = Get(client, "/missing"))
        {
            yield return missing.Send();
            Check(missing.Response.StatusCode == 404 && missing.Response.Result == UnityWebRequest.Result.ProtocolError &&
                missing.Response.Text == "missing" && missing.Response.Header("X-Fixture") == "missing", "HTTP 404 is readable");
        }
        var payload = System.Text.Encoding.UTF8.GetBytes("inventory");
        using(var echo = client.Create(new RawHttpRequest(endpoint + "/echo","POST",payload,timeoutSeconds:8)))
        {
            payload[0] = 0;
            yield return echo.Send();
            Check(echo.Response.StatusCode == 200 && echo.Response.Text == "inventory", "raw POST copies request body");
        }
        using(var follow = Get(client, "/redirect"))
        {
            yield return follow.Send();
            Check(follow.Response.StatusCode == 200 && follow.Response.Text == "ok", "default redirect follows");
        }
        using(var stay = Get(client, "/redirect", redirects: 0))
        {
            yield return stay.Send();
            Check(stay.Response.StatusCode != 200 && stay.Response.Text != "ok" && stay.Response.Url.EndsWith("/redirect"),
                "redirectLimit=0 stays on original route");
            passed.Add("redirectLimit=0 status " + stay.Response.StatusCode);
        }
        using(var slow = Get(client, "/stall", timeout: 1))
        {
            double start = Time.realtimeSinceStartupAsDouble;
            slow.SendAsync();
            yield return Wait(() => slow.IsDone, "raw timeout", 7);
            Check(slow.Completion.IsCompletedSuccessfully && !slow.Response.Succeeded &&
                slow.Response.Result == UnityWebRequest.Result.ConnectionError && !slow.Response.Cancelled &&
                Time.realtimeSinceStartupAsDouble - start < 7 && !string.IsNullOrEmpty(slow.Response.Error),
                "timeout produces connection-error snapshot distinct from cancellation");
        }
        using(var token = new CancellationTokenSource())
        {
            int started = client.StartedCount;
            using var never = Get(client, "/stall");
            token.Cancel();
            var task = never.SendAsync(token.Token);
            Check(task.IsCanceled && never.Response.Cancelled && client.StartedCount == started, "pre-cancelled token opens no native request");
        }
        using(var never = Get(client, "/stall"))
        {
            int started = client.StartedCount;
            never.Abort();
            Check(never.SendAsync().IsCanceled && never.IsDone && client.StartedCount == started, "unsent exchange abort");
        }
        using(var token = new CancellationTokenSource())
        using(var active = Get(client, "/stall"))
        {
            var task = active.SendAsync(token.Token);
            int released = client.ReleasedNativeCount;
            var cancel = Task.Run(() => token.Cancel());
            yield return Wait(() => cancel.IsCompleted && active.IsDone,"in-flight cancellation");
            Check(!cancel.IsFaulted && task.IsCanceled && active.Response.Cancelled &&
                client.ReleasedNativeCount == released + 1 && client.InFlightCount == 0 &&
                client.CreatedCount == client.CompletedCount + client.CancelledCount, "worker cancellation clears ownership and releases native once");
        }

        using var ownerA = new FileDownloadClient(maxRetries:0);
        using var ownerB = new FileDownloadClient(maxRetries:0);
        using var retry = new FileDownloadClient(maxRetries:2,retryDelaySeconds:5);
        int callbacks = 0, badThread = 0, progress = 0, total = 0;
        string committed = null;
        void ThreadCheck() { if (Thread.CurrentThread.ManagedThreadId != main) badThread++; }
        string file = Path.Combine(data,"catalog.dat");
        string other = Path.Combine(data,"other.dat");
        File.WriteAllText(file,"old catalog");
        var queued = ownerA.Download(endpoint+"/slow",file,complete:_ => callbacks++);
        Check(queued.Cancel() && !queued.Cancel(), "queued download accepts cancel only once");
        yield return Wait(() => queued.IsDone,"queued cleanup");
        Check(callbacks == 0 && NoPart() && File.ReadAllText(file)=="old catalog","queued cancellation cleanup");
        var stream = ownerA.Download(endpoint+"/slow",file,
            progress: v => { ThreadCheck(); if(v > 0 && v < 1) progress++; },
            complete:_ => callbacks++);
        yield return Wait(() => !NoPart() && progress > 0,"streaming bytes to sibling part");
        Check(File.ReadAllText(file) == "old catalog" && Directory.EnumerateFiles(data,".ggdownload-*.part").Single() != file,
            "streaming leaves old target intact until commit");
        int collisions = 0;
        var busy = ownerB.Download(endpoint+"/blob",Path.Combine(data,".", "CATALOG.DAT"),complete:value => {
            ThreadCheck(); if(value == null) collisions++;
        });
        yield return Wait(() => busy.IsDone,"normalized busy destination");
        Check(collisions == 1 && !stream.IsDone,"cross-client normalized-path conflict rejected once");
        var peer = ownerB.Download(endpoint+"/blob",other,complete:value => { ThreadCheck(); if(value != null) callbacks++; });
        Check(stream.Cancel(),"active stream cancellation accepted");
        yield return Wait(() => stream.IsDone && peer.IsDone,"independent concurrent download");
        Check(callbacks==1 && new FileInfo(other).Length==524288 && File.ReadAllText(file)=="old catalog" && NoPart(),
            "active cancel releases path, suppresses callback, peer finishes");
        var next = ownerB.Download(endpoint+"/blob",file,
            progress: v => {ThreadCheck(); if(v==1) progress++;},
            total: n => { ThreadCheck(); total = n; },
            complete: value => { ThreadCheck(); committed = value; callbacks++; });
        yield return Wait(() => next.IsDone,"replacement");
        Check(callbacks==2 && committed==endpoint+"/blob" && total==524288 && progress>=2 &&
            File.ReadAllBytes(file).SequenceEqual(Enumerable.Repeat((byte)97,524288)) && NoPart(),
            "released target can be reused and replaced with exactly one success callback");
        var failed = ownerA.Download(endpoint+"/fail",file,complete: value => {ThreadCheck(); if(value==null)callbacks++;});
        yield return Wait(() => failed.IsDone,"failure");
        Check(callbacks==3 && new FileInfo(file).Length==524288 && NoPart(),"HTTP 503 preserves old file and reports failure once");
        var delayed = retry.Download(endpoint+"/fail?id=retry",file,complete: _ => callbacks++);
        yield return Wait(() => delayed.IsWaitingToRetry,"retry delay");
        Check(NoPart() && delayed.Cancel(),"retry delay cancellation accepted and prior partial cleaned");
        yield return Wait(() => delayed.IsDone,"retry cleanup");
        yield return new WaitForSecondsRealtime(5.2f);
        using(var seen = Get(client,"/count?key=retry"))
        {
            yield return seen.Send();
            Check(seen.Response.Text=="1" && callbacks==3 && NoPart(),"no retry or completion after cancellation");
        }
        var retryRelease = ownerB.Download(endpoint+"/blob",file,complete: value => {ThreadCheck(); if(value != null)callbacks++;});
        yield return Wait(() => retryRelease.IsDone,"reuse retry destination");
        Check(callbacks == 4 && badThread==0,"retry cancellation releases target and callbacks stay on main thread");

        var rawOther = new RawHttpClient();
        var host = new GameObject("Independent scene consumer").AddComponent<TransportOwner>();
        host.raw = rawOther;
        host.downloads = new FileDownloadClient(maxRetries:0);
        var stranded = Get(rawOther,"/stall");
        stranded.SendAsync();
        string disposedFile = Path.Combine(data,"owner.dat");
        var abandoned = host.downloads.Download(endpoint+"/slow",disposedFile,complete:_=>callbacks++);
        yield return Wait(() => !NoPart(),"owner stream started");
        var surviving = ownerB.Download(endpoint+"/blob",other,complete: value => {ThreadCheck(); if(value != null)callbacks++;});
        Destroy(host.gameObject);
        yield return Wait(() => stranded.IsDone && abandoned.IsDone && surviving.IsDone,"owner destroyed");
        Check(stranded.Completion.IsCanceled && rawOther.InFlightCount==0 && rawOther.ReleasedNativeCount==1 &&
            !File.Exists(disposedFile) && NoPart() && callbacks==5 && badThread==0,
            "host OnDestroy cancels and cleans only its own operations");
        var driver = GameObject.Find("(singleton) HttpRequestDriver");
        Check(driver != null,"shared driver exists");
        var finalRaw = Get(client,"/stall");
        finalRaw.SendAsync();
        var finalDownload = ownerB.Download(endpoint+"/slow",disposedFile,complete:_=>callbacks++);
        yield return Wait(() => !NoPart(),"driver stream");
        Destroy(driver);
        yield return Wait(() => finalRaw.IsDone && finalDownload.IsDone,"shared driver destroyed");
        Check(finalRaw.Completion.IsCanceled && client.IsClosed && client.InFlightCount==0 &&
            callbacks==5 && NoPart() && !File.Exists(disposedFile),"driver destruction drains current transfers");
        using(var fresh = new RawHttpClient())
        using(var newRequest = Get(fresh,"/ok"))
        {
            yield return newRequest.Send();
            Check(newRequest.Response.Succeeded && fresh.InFlightCount==0,"new consumer reconnects after driver destruction");
        }
        // Always finish the deterministic loopback checks before the external dependency.
        File.WriteAllLines(Path.Combine(data, "loopback.txt"), passed);
        using var external = new RawHttpClient();
        yield return CheckHttps(external);
        if (!done) Finish(true,"complete");
    }
}

public sealed class TransportOwner : MonoBehaviour
{
    [NonSerialized] public RawHttpClient raw;
    [NonSerialized] public FileDownloadClient downloads;
    void OnDestroy() { raw.Dispose(); downloads.Dispose(); }
}

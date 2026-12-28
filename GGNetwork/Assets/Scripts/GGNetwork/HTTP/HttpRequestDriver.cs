using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using GGFramework.GGNetwork.Transport;

/// <summary>Shared Unity-main-thread HTTP driver. Keeps legacy queue APIs while owning raw exchanges.</summary>
#if GGNETWORK_STANDALONE_TRANSPORT
internal
#else
public
#endif
class HttpRequestDriver : MonoBehaviour
{
    static HttpRequestDriver _instance;
    static int mainThread;
    readonly ConcurrentQueue<Action> queue = new ConcurrentQueue<Action>();
    readonly object rawGate = new object();
    readonly HashSet<RawHttpExchange> raw = new HashSet<RawHttpExchange>();
    readonly HashSet<FileDownloadClient> downloads = new HashSet<FileDownloadClient>();
    readonly List<RawHttpExchange> rawUpdates = new List<RawHttpExchange>();
    readonly List<FileDownloadClient> downloadUpdates = new List<FileDownloadClient>();
    bool disabled, destroyed;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void RecordMainThread() { mainThread = Thread.CurrentThread.ManagedThreadId; }
    public bool OnMainThread => mainThread == Thread.CurrentThread.ManagedThreadId;
    public int ActiveRawCount { get { lock (rawGate) return raw.Count; } }
    public bool RawClosed { get { lock (rawGate) return disabled || destroyed; } }
    public static HttpRequestDriver Instance
    {
        get
        {
            if (mainThread == 0)
            {
                if (SynchronizationContext.Current?.GetType().Name != "UnitySynchronizationContext") throw new InvalidOperationException("Initialize HTTP on Unity's main thread.");
                mainThread = Thread.CurrentThread.ManagedThreadId;
            }
            if (mainThread != Thread.CurrentThread.ManagedThreadId) throw new InvalidOperationException("Create the HTTP driver on Unity's main thread.");
            if (!_instance)
            {
                _instance = UnityEngine.Object.FindFirstObjectByType<HttpRequestDriver>();
                if (!_instance) { var go = new GameObject("(singleton) HttpRequestDriver"); _instance = go.AddComponent<HttpRequestDriver>(); if (Application.isPlaying) DontDestroyOnLoad(go); }
            }
            return _instance;
        }
    }
    public static void EnsureInstance() { var ignored = Instance; }
    public static void Enqueue(Action action) { if (action != null && !ReferenceEquals(_instance, null)) _instance.queue.Enqueue(action); }
    public Coroutine StartCoroutineSafe(IEnumerator routine) => StartCoroutine(routine);
    internal bool TrackRaw(RawHttpExchange exchange)
    { lock (rawGate) { if (disabled || destroyed) return false; raw.Add(exchange); return true; } }
    internal void UntrackRaw(RawHttpExchange exchange) { lock (rawGate) raw.Remove(exchange); }
    internal bool TryPostRaw(Action action)
    { lock (rawGate) { if (disabled || destroyed) return false; queue.Enqueue(action); return true; } }
    internal bool TrackDownloads(FileDownloadClient client)
    { lock (rawGate) { if (disabled || destroyed) return false; downloads.Add(client); return true; } }
    internal void UntrackDownloads(FileDownloadClient client) { lock (rawGate) downloads.Remove(client); }

    void Awake() { mainThread = Thread.CurrentThread.ManagedThreadId; }
    void OnEnable() { lock (rawGate) disabled = false; }
    void StopTransfers(bool destroy)
    {
        RawHttpExchange[] pending;
        FileDownloadClient[] owners;
        lock (rawGate)
        {
            disabled = true;
            destroyed |= destroy;
            pending = raw.ToArray();
            raw.Clear();
            owners = downloads.ToArray();
            downloads.Clear();
        }
        foreach (var owner in owners) owner.Dispose();
        foreach (var exchange in pending) exchange.CancelOnMain();
    }
    void OnDisable() { StopTransfers(false); }
    void OnDestroy() { StopTransfers(true); if (ReferenceEquals(_instance, this)) _instance = null; }
    void Update()
    {
        while (queue.TryDequeue(out var action))
            try { action?.Invoke(); } catch (Exception error) { Debug.LogError("[HTTP] dispatch exception: " + error.Message); }

        // Completion removes entries from raw. Never dispatch while enumerating it or holding rawGate.
        lock (rawGate) rawUpdates.AddRange(raw);
        try { foreach (var exchange in rawUpdates) exchange.PollCompletion(); }
        finally { rawUpdates.Clear(); }

        lock (rawGate) downloadUpdates.AddRange(downloads);
        try { foreach (var owner in downloadUpdates) owner.AdvanceDownloads(); }
        finally { downloadUpdates.Clear(); }
    }
}

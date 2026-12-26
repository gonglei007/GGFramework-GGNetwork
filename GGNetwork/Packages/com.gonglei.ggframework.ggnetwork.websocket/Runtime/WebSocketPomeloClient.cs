using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SimpleJson;
using UnityEngine;

namespace GGFramework.GGNetwork.Socket
{
    /// <summary>
    /// 基于 WebSocket 传输 + Pomelo 协议的客户端（内部实现）。
    ///
    /// 等同于外部 PomeloClient 的能力：
    ///   - Connect(host, port, path, user, callback)：握手建立长连接
    ///   - Request(route, msg, callback)：请求/响应
    ///   - Notify(route, msg)：通知（无响应）
    ///   - On(route, action)：订阅服务端推送
    ///   - Disconnect(reason)：主动断开
    ///   - OnStateChanged：连接状态事件
    ///
    /// 协议栈：WebSocketClient（传输）→ PackageStream（切包）→
    ///   Protocol（状态机）→ MessageProtocol（消息编解码）→ EventManager（回调分发）
    ///   HandShakeService / HeartBeatService（握手 / 心跳）。
    ///
    /// 本类在线程安全设计：传输层事件在 .NET 线程池上触发，本类直接透传；
    /// 调用方负责把回调调度回 Unity 主线程。
    /// </summary>
    public class WebSocketPomeloClient : IDisposable, IProtocolSession
    {
        // ---- 状态事件 ----
        public event Action<WsNetWorkState> OnNetWorkStateChanged;

        private uint reqId = 1;
        private long generation;

        private readonly Func<IWebSocketTransport> createTransport;
        private IWebSocketTransport ws;
        private PackageStream stream;
        private HandShakeService handshake;
        private MessageProtocol messageProtocol;
        private EventManager eventManager;

        private WsNetWorkState state = WsNetWorkState.CLOSED;
        private readonly object stateLock = new object();

        public WsNetWorkState NetworkState { get { lock (stateLock) return state; } }

        public WebSocketPomeloClient() : this(() => new WebSocketClient()) { }

        internal WebSocketPomeloClient(Func<IWebSocketTransport> createTransport)
        {
            this.createTransport = createTransport;
            eventManager = new EventManager();
        }

        // A timer tick may already be queued when its handshake is stopped.
        private sealed class ConnectionSession : IProtocolSession
        {
            private readonly WebSocketPomeloClient owner;
            private readonly IWebSocketTransport transport;

            public ConnectionSession(WebSocketPomeloClient owner, IWebSocketTransport transport)
            {
                this.owner = owner;
                this.transport = transport;
            }

            public void Send(PackageType type, byte[] body) =>
                owner.WithTransport(transport, () => owner.Send(type, body));
            public void Send(PackageType type) =>
                owner.WithTransport(transport, () => owner.Send(type));
            public void OnStateChanged(WsNetWorkState state) =>
                owner.WithTransport(transport, () => owner.OnStateChanged(state));
        }

        // ---- 连接 ----

        /// <summary>Connects with a JSON object supplied by the caller's serializer.</summary>
        public void ConnectJson(string url, string userJson, Action<string> handshakeCallback)
        {
            Connect(url, ParsePayload(userJson, nameof(userJson)), ToJsonCallback(handshakeCallback));
        }

        /// <summary>
        /// 建立连接并握手。
        /// url 形如 ws://host:port[/path]，user 为握手附带用户信息。
        /// </summary>
        public void Connect(string url, JsonObject user, Action<JsonObject> handshakeCallback)
        {
            lock (stateLock)
            {
                if (eventManager == null) throw new ObjectDisposedException(nameof(WebSocketPomeloClient));
                DisposeInner();
                long attempt = generation;
                ChangeState(WsNetWorkState.CLOSED);
                if (generation != attempt) return;

                var transport = createTransport();
                var handshakeService = new HandShakeService(new ConnectionSession(this, transport));
                ws = transport;
                var inbox = new Inbox();
                stream = new PackageStream(inbox.Frames.Enqueue);
                handshake = handshakeService;
                transport.OnConnected += () => WithTransport(transport,
                    () => handshakeService.Request(user, handshakeCallback));
                transport.OnError += error => WithTransport(transport, () => OnWsError(error));
                transport.OnClosed += () => WithTransport(transport, OnWsClosed);
                transport.OnDataReceived += data => OnWsData(transport, inbox, data);
                ChangeState(WsNetWorkState.CONNECTING);
                if (generation != attempt) return;
                try { transport.Connect(url); }
                catch
                {
                    if (generation == attempt) Disconnect(WsNetWorkState.CLOSED, true);
                    throw;
                }
            }
        }

        private void WithTransport(IWebSocketTransport transport, Action callback)
        {
            lock (stateLock)
            {
                if (ReferenceEquals(ws, transport)) callback();
            }
        }

        // One drainer per connection keeps coalesced and reentrant frames in wire order.
        private sealed class Inbox
        {
            internal readonly Queue<Package> Frames = new();
            internal bool Draining;
        }

        private void OnWsData(IWebSocketTransport transport, Inbox inbox, byte[] data)
        {
            lock (stateLock)
            {
                if (ws != transport) return;
                stream.Feed(data);
                if (inbox.Draining) return;
                inbox.Draining = true;
            }
            try
            {
                while (true)
                {
                    Action push;
                    lock (stateLock)
                    {
                        if (ws != transport || inbox.Frames.Count == 0)
                        {
                            inbox.Frames.Clear();
                            inbox.Draining = false;
                            return;
                        }
                        OnPackage(inbox.Frames.Dequeue(), out push);
                    }
                    push?.Invoke();
                }
            }
            catch
            {
                lock (stateLock) inbox.Draining = false;
                throw;
            }
        }

        private void OnWsError(string msg)
        {
            DisposeInner();
            long closed = generation;
            Debug.LogError("[WS] error: " + msg);
            ChangeState(WsNetWorkState.ERROR);
            if (generation == closed) ChangeState(WsNetWorkState.DISCONNECTED);
        }

        private void OnWsClosed()
        {
            DisposeInner();
            ChangeState(WsNetWorkState.DISCONNECTED);
        }

        private void OnPackage(Package pkg, out Action push)
        {
            push = null;
            switch (pkg.type)
            {
                case PackageType.PKG_HANDSHAKE:
                    // 处理服务端握手响应
                    var currentHandshake = handshake;
                    if (currentHandshake != null)
                    {
                        string error = null;
                        var data = SimpleJson.SimpleJson.DeserializeObject(
                            System.Text.Encoding.UTF8.GetString(pkg.body)) as JsonObject;
                        if (data != null && currentHandshake.ProcessHandshakeData(data, out error))
                        {
                            if (!ReferenceEquals(handshake, currentHandshake)) return;
                            messageProtocol = currentHandshake.MessageProtocol;
                            ChangeState(WsNetWorkState.CONNECTED);
                        }
                        else
                        {
                            Debug.LogError("[WS] handshake fail: " + (error ?? "invalid data"));
                            Disconnect(WsNetWorkState.ERROR, true);
                        }
                    }
                    break;

                case PackageType.PKG_HEARTBEAT:
                    if (handshake != null && handshake.HeartBeatService != null)
                        handshake.HeartBeatService.ResetTimeout();
                    break;

                case PackageType.PKG_DATA:
                    if (handshake != null && handshake.HeartBeatService != null)
                        handshake.HeartBeatService.ResetTimeout();
                    ProcessMessageBody(pkg.body, out push);
                    break;

                case PackageType.PKG_KICK:
                    Debug.LogWarning("[WS] kicked by server.");
                    OnWsClosed();
                    break;
            }
        }

        private void ProcessMessageBody(byte[] body, out Action push)
        {
            push = null;
            if (messageProtocol == null) return;
            Message msg = messageProtocol.Decode(body);
            if (msg == null) return;

            if (msg.type == MessageType.MSG_RESPONSE)
            {
                if (pending.TryGetValue(msg.id, out var request))
                {
                    Retire(request);
                    if (request.Reply != null) request.Reply.TrySetResult(msg.data);
                    else if (request.Callback != null)
                        push = () =>
                        {
                            try { request.Callback(msg.data); }
                            catch (Exception error) { Debug.LogError(error); }
                        };
                }
            }
            else if (msg.type == MessageType.MSG_PUSH)
            {
                push = eventManager.PreparePush(msg.route, msg.data);
            }
        }

        // ---- 请求 / 通知 / 订阅 ----

        public void RequestJson(string route, string json, Action<string> callback) =>
            Request(route, ParsePayload(json, nameof(json)), ToJsonCallback(callback));

        public void NotifyJson(string route, string json) =>
            Notify(route, ParsePayload(json, nameof(json)));

        public void OnJson(string route, Action<string> callback) =>
            On(route, ToJsonCallback(callback));

        private static Action<JsonObject> ToJsonCallback(Action<string> callback) =>
            callback == null ? null : value => callback(value?.ToString());

        private static JsonObject ParsePayload(string json, string parameter)
        {
            if (json == null) return null;
            if (SimpleJson.SimpleJson.TryDeserializeObject(json, out var body) && body is JsonObject value)
                return value;
            throw new ArgumentException("Pomelo payload must be a JSON object.", parameter);
        }

        private sealed class Pending
        {
            internal uint Id;
            internal Timer Deadline;
            internal TaskCompletionSource<JsonObject> Reply;
            internal Action<JsonObject> Callback;
        }

        private readonly Dictionary<uint, Pending> pending = new();
        public int PendingRequestCount { get { lock (stateLock) return pending.Count; } }
        internal int PendingRouteCount { get { lock (stateLock) return messageProtocol?.PendingRouteCount ?? 0; } }

        // Called under stateLock. A timer queued before disposal cannot retire a reused id.
        private bool Retire(Pending request)
        {
            if (!pending.TryGetValue(request.Id, out var current) || current != request) return false;
            pending.Remove(request.Id);
            messageProtocol?.Forget(request.Id);
            request.Deadline.Dispose();
            return true;
        }

        private void Expire(object state)
        {
            var request = (Pending)state;
            lock (stateLock)
                if (Retire(request)) request.Reply?.TrySetException(new TimeoutException("Pomelo request timed out."));
        }

        private void Begin(string route, JsonObject msg, Pending request, int timeoutMs)
        {
            lock (stateLock)
            {
                if (eventManager == null) throw new ObjectDisposedException(nameof(WebSocketPomeloClient));
                if (state != WsNetWorkState.CONNECTED || messageProtocol == null || ws == null || !ws.IsOpen)
                    throw new InvalidOperationException("Pomelo is not connected.");
                if (string.IsNullOrEmpty(route)) throw new ArgumentException("Route required.", nameof(route));
                if (request == null)
                {
                    Send(PackageType.PKG_DATA, messageProtocol.Encode(route, 0, msg ?? new JsonObject()));
                    return;
                }
                do { request.Id = reqId++; if (reqId == 0) reqId = 1; }
                while (pending.ContainsKey(request.Id));
                request.Deadline = new Timer(Expire, request, Timeout.Infinite, Timeout.Infinite);
                pending.Add(request.Id, request);
                try
                {
                    var data = messageProtocol.Encode(route, request.Id, msg ?? new JsonObject());
                    request.Deadline.Change(timeoutMs, Timeout.Infinite);
                    ws.SendBinary(PackageProtocol.Encode(PackageType.PKG_DATA, data));
                }
                catch
                {
                    if (Retire(request)) throw;
                }
            }
        }

        public async Task<JsonObject> RequestAsync(string route, JsonObject msg, int timeoutMs,
            CancellationToken cancellationToken = default)
        {
            if (timeoutMs <= 0) throw new ArgumentOutOfRangeException(nameof(timeoutMs));
            cancellationToken.ThrowIfCancellationRequested();
            var request = new Pending { Reply = new TaskCompletionSource<JsonObject>(
                TaskCreationOptions.RunContinuationsAsynchronously) };
            Begin(route, msg, request, timeoutMs);
            using (cancellationToken.Register(() =>
            {
                lock (stateLock)
                    if (Retire(request)) request.Reply.TrySetCanceled(cancellationToken);
            }))
                return await request.Reply.Task.ConfigureAwait(false);
        }

        public async Task<string> RequestJsonAsync(string route, string json, int timeoutMs,
            CancellationToken cancellationToken = default)
        {
            var reply = await RequestAsync(route, ParsePayload(json, nameof(json)), timeoutMs,
                cancellationToken).ConfigureAwait(false);
            return reply?.ToString();
        }

        // Existing callback APIs remain success-only and now have a finite lifetime.
        public void Request(string route, JsonObject msg, Action<JsonObject> callback)
        {
            try { Begin(route, msg, new Pending { Callback = callback }, 30000); }
            catch (Exception error) { Debug.LogWarning("[WS] request: " + error.Message); }
        }

        public void Notify(string route, JsonObject msg)
        {
            try { Begin(route, msg, null, 0); }
            catch (Exception error) { Debug.LogWarning("[WS] notify: " + error.Message); }
        }

        public void On(string route, Action<JsonObject> action) => Subscribe(route, action);

        public IDisposable SubscribeJson(string route, Action<string> callback) =>
            Subscribe(route, ToJsonCallback(callback));

        public IDisposable Subscribe(string route, Action<JsonObject> action)
        {
            lock (stateLock)
            {
                if (eventManager == null) throw new ObjectDisposedException(nameof(WebSocketPomeloClient));
                return eventManager.Subscribe(route, action);
            }
        }

        public void Disconnect(WsNetWorkState finalState, bool reset)
        {
            lock (stateLock)
            {
                if (!reset && ws == null && stream == null) return;

                DisposeInner();

                ChangeState(finalState);
            }
        }

        // ---- IProtocolSession ----

        public void Send(PackageType type, byte[] body)
        {
            lock (stateLock)
                if (ws != null && ws.IsOpen) ws.SendBinary(PackageProtocol.Encode(type, body));
        }

        public void Send(PackageType type)
        {
            Send(type, null);
        }

        public void OnStateChanged(WsNetWorkState s)
        {
            if (s == WsNetWorkState.DISCONNECTED || s == WsNetWorkState.TIMEOUT || s == WsNetWorkState.ERROR)
                Disconnect(s, false);
            else
                ChangeState(s);
        }

        // ---- 内部 ----

        private void ChangeState(WsNetWorkState s)
        {
            lock (stateLock)
            {
                if (state == s) return;
                state = s;
                long notifying = generation;
                var listeners = OnNetWorkStateChanged;
                if (listeners == null) return;
                foreach (Action<WsNetWorkState> listener in listeners.GetInvocationList())
                {
                    // A previous listener can disconnect or start a replacement synchronously.
                    if (generation != notifying || state != s) break;
                    try { listener(s); }
                    catch (Exception e) { Debug.LogError(e); }
                }
            }
        }

        private void DisposeInner()
        {
            generation++;
            var transport = ws;
            ws = null;
            if (stream != null) { stream.Dispose(); stream = null; }
            if (handshake != null) { handshake.StopHeartBeat(); handshake = null; }
            foreach (var request in pending.Values)
            {
                request.Deadline.Dispose();
                request.Reply?.TrySetCanceled();
            }
            pending.Clear();
            messageProtocol = null;
            eventManager?.ClearCallbacks();
            transport?.Dispose();
        }

        public void Dispose()
        {
            lock (stateLock)
            {
                DisposeInner();
                if (eventManager != null) { eventManager.Dispose(); eventManager = null; }
                state = WsNetWorkState.CLOSED;
                OnNetWorkStateChanged = null;
            }
        }
    }
}

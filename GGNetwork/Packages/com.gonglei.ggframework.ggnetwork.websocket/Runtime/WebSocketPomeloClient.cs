using System;
using System.Collections.Generic;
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
                eventManager.InvokeCallBack(msg.id, msg.data);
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

        public void Request(string route, JsonObject msg, Action<JsonObject> callback)
        {
            SendMessage(route, msg, callback, true);
        }

        public void Notify(string route, JsonObject msg)
        {
            SendMessage(route, msg, null, false);
        }

        private void SendMessage(string route, JsonObject msg, Action<JsonObject> callback, bool request)
        {
            lock (stateLock)
            {
                if (state != WsNetWorkState.CONNECTED || messageProtocol == null || ws == null || !ws.IsOpen) return;
                uint id = request ? reqId++ : 0;
                if (reqId == 0) reqId = 1;
                byte[] data;
                try { data = messageProtocol.Encode(route, id, msg ?? new JsonObject()); }
                catch (Exception e)
                {
                    Debug.LogError("[WS] encode fail: " + e.Message);
                    return;
                }
                if (request) eventManager.AddCallBack(id, callback);
                Send(PackageType.PKG_DATA, data);
            }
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

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GGFramework.GGNetwork.Socket;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

public class TestWebSocketReconnect
{
    private sealed class Transport : IWebSocketTransport
    {
        public event Action OnConnected;
        public event Action<string> OnError;
        public event Action OnClosed;
        public event Action<byte[]> OnDataReceived;
        public bool IsOpen { get; private set; }
        public bool Disposed { get; private set; }
        public readonly List<byte[]> Sent = new List<byte[]>();

        public void Connect(string url) => IsOpen = true;
        public bool FailSend;
        public void SendBinary(byte[] data)
        {
            if (FailSend) throw new InvalidOperationException("send failed");
            Sent.Add(data);
        }
        public void Close() => OnClosed?.Invoke();
        public void Fail() => OnError?.Invoke("test failure");
        public void Receive(PackageType type, params byte[] body) =>
            OnDataReceived?.Invoke(PackageProtocol.Encode(type, body));

        public void Handshake(int code = 200)
        {
            OnConnected?.Invoke();
            Receive(PackageType.PKG_HANDSHAKE, Encoding.UTF8.GetBytes("{\"code\":" + code + ",\"sys\":{}}"));
        }

        public void Dispose()
        {
            IsOpen = false;
            Disposed = true;
        }
    }

    [TestCase("dispose")]
    [TestCase("disconnect")]
    [TestCase("reconnect")]
    [TestCase("unsubscribe")]
    public void RetiringConnectionOrSubscriptionInsidePushStopsStaleDelivery(string mode)
    {
        var old = new Transport();
        var next = new Transport();
        var transports = new Queue<Transport>(new[] { old, next });
        using var client = new WebSocketPomeloClient(transports.Dequeue);
        int first = 0, second = 0, third = 0;
        IDisposable handle = null;
        bool underLock = false;
        var gate = typeof(WebSocketPomeloClient).GetField("stateLock",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(client);
        client.OnJson("p", _ =>
        {
            underLock |= System.Threading.Monitor.IsEntered(gate);
            if (++first != 1) return;
            switch (mode)
            {
                case "dispose": client.Dispose(); break;
                case "disconnect": client.Disconnect(WsNetWorkState.DISCONNECTED, true); break;
                case "reconnect": client.Connect("next", null, null); break;
                default: handle.Dispose(); handle.Dispose(); break;
            }
        });
        handle = client.SubscribeJson("p", _ => second++);
        client.On("p", _ => third++);
        client.Connect("old", null, null);
        old.Handshake();
        old.Receive(PackageType.PKG_DATA, 6, 1, (byte)'p', 123, 125);
        Assert.IsFalse(underLock);
        Assert.AreEqual(1, first);
        Assert.AreEqual(0, second);
        Assert.AreEqual(mode == "unsubscribe" ? 1 : 0, third);
        if (mode == "reconnect")
        {
            next.Handshake();
            old.Receive(PackageType.PKG_DATA, 6, 1, (byte)'p', 123, 125);
            next.Receive(PackageType.PKG_DATA, 6, 1, (byte)'p', 123, 125);
            Assert.AreEqual(2, first);
            Assert.AreEqual(1, second);
            Assert.AreEqual(1, third);
        }
        handle.Dispose();
    }

    [Test]
    public void HundredTimeoutsRemoveCallbacksAndRoutesWhileSocketStaysOpen()
    {
        var transport = new Transport();
        using var client = new WebSocketPomeloClient(() => transport);
        client.Connect("test", null, null);
        transport.Handshake();
        var tasks = new Task<string>[100];
        for (int i = 0; i < tasks.Length; i++)
            tasks[i] = client.RequestJsonAsync("echo", "{}", 40);
        Assert.True(SpinWait.SpinUntil(() => Array.TrueForAll(tasks, t => t.IsCompleted), 10000));
        foreach (var t in tasks) Assert.IsInstanceOf<TimeoutException>(t.Exception?.InnerException);
        Assert.Zero(client.PendingRequestCount);
        Assert.Zero(client.PendingRouteCount);
        transport.Receive(PackageType.PKG_DATA, 4, 1, 123, 125);
        Assert.True(transport.IsOpen);
    }

    [Test]
    public void SingleCancelAndLateRepliesCannotCompleteAnotherRequest()
    {
        var transport = new Transport();
        using var client = new WebSocketPomeloClient(() => transport);
        client.Connect("test", null, null);
        transport.Handshake();
        using var cancel = new CancellationTokenSource();
        var first = client.RequestAsync("a", null, 5000, cancel.Token);
        var second = client.RequestJsonAsync("b", "{}", 5000);
        cancel.Cancel();
        Assert.Throws<TaskCanceledException>(() => first.GetAwaiter().GetResult());
        transport.Receive(PackageType.PKG_DATA, 4, 1, 123, 125);
        Assert.False(second.IsCompleted);
        Assert.AreEqual(1, client.PendingRequestCount);
        transport.Receive(PackageType.PKG_DATA, 4, 2, 123, 125);
        transport.Receive(PackageType.PKG_DATA, 4, 2, 123, 125);
        Assert.AreEqual("{}", second.GetAwaiter().GetResult());
        Assert.Zero(client.PendingRequestCount);
        Assert.Zero(client.PendingRouteCount);
        Assert.True(transport.IsOpen);
    }

    [Test]
    public void FailedStartAndDisconnectLeaveNoPendingRequests()
    {
        var transport = new Transport();
        using var client = new WebSocketPomeloClient(() => transport);
        Assert.Throws<InvalidOperationException>(() => client.RequestAsync("a", null, 5000).GetAwaiter().GetResult());
        client.Connect("test", null, null);
        transport.Handshake();
        Assert.Catch<Exception>(() => client.RequestAsync(new string('x', 256), null, 5000).GetAwaiter().GetResult());
        transport.FailSend = true;
        Assert.Throws<InvalidOperationException>(() => client.RequestAsync("a", null, 5000).GetAwaiter().GetResult());
        Assert.Zero(client.PendingRequestCount);
        Assert.Zero(client.PendingRouteCount);
        transport.FailSend = false;
        var pending = client.RequestAsync("a", null, 5000);
        transport.Close();
        Assert.Throws<TaskCanceledException>(() => pending.GetAwaiter().GetResult());
        Assert.Zero(client.PendingRequestCount);
    }

    [TestCase("close")]
    [TestCase("error")]
    [TestCase("kick")]
    [TestCase("handshake")]
    [TestCase("heartbeat")]
    public void ReconnectFromNotificationKeepsReplacementAlive(string reason)
    {
        var old = new Transport();
        var next = new Transport();
        var transports = new Queue<Transport>(new[] { old, next });
        using var client = new WebSocketPomeloClient(transports.Dequeue);
        var trigger = reason == "error" || reason == "handshake" ? WsNetWorkState.ERROR : WsNetWorkState.DISCONNECTED;
        bool releasedBeforeCallback = false;
        int pushes = 0;
        client.On("p", _ => pushes++);
        client.OnNetWorkStateChanged += state =>
        {
            if (state != trigger) return;
            releasedBeforeCallback = old.Disposed;
            client.Connect("next", null, null);
        };
        var observed = new List<WsNetWorkState>();
        client.OnNetWorkStateChanged += observed.Add;
        client.Connect("old", null, null);
        var handshake = typeof(WebSocketPomeloClient)
            .GetField("handshake", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .GetValue(client);
        var oldSession = (IProtocolSession)typeof(HandShakeService)
            .GetField("session", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .GetValue(handshake);
        if (reason != "handshake") old.Handshake();
        switch (reason)
        {
            case "error":
                LogAssert.Expect(LogType.Error, "[WS] error: test failure");
                old.Fail();
                break;
            case "handshake":
                LogAssert.Expect(LogType.Error, "[WS] handshake fail: Handshake error! Please check your handshake config.");
                old.Handshake(403);
                break;
            case "kick": old.Receive(PackageType.PKG_KICK); break;
            case "heartbeat": client.OnStateChanged(WsNetWorkState.DISCONNECTED); break;
            default: old.Close(); break;
        }

        Assert.That(releasedBeforeCallback, Is.True);
        Assert.That(next.Disposed, Is.False);
        Assert.That(client.NetworkState, Is.EqualTo(WsNetWorkState.CONNECTING));
        Assert.That(observed[observed.Count - 1], Is.EqualTo(WsNetWorkState.CONNECTING));
        next.Handshake();
        oldSession.Send(PackageType.PKG_HEARTBEAT);
        oldSession.OnStateChanged(WsNetWorkState.DISCONNECTED);
        old.Close();
        old.Fail();
        old.Handshake();
        old.Receive(PackageType.PKG_DATA, 6, 1, (byte)'p', 123, 125);
        Assert.That(client.NetworkState, Is.EqualTo(WsNetWorkState.CONNECTED));
        Assert.That(next.Sent.Count, Is.EqualTo(2), "Handshake and ACK only");
        next.Receive(PackageType.PKG_DATA, 6, 1, (byte)'p', 123, 125);
        Assert.That(pushes, Is.EqualTo(1));
        int replies = 0;
        client.Request("echo", null, _ => replies++);
        old.Receive(PackageType.PKG_DATA, 4, 1, 123, 125);
        Assert.That(replies, Is.Zero);
        next.Receive(PackageType.PKG_DATA, 4, 1, 123, 125);
        Assert.That(replies, Is.EqualTo(1));
    }

    [Test]
    public void DisconnectClearsPendingRepliesButPreservesPushSubscriptions()
    {
        var transport = new Transport();
        using var client = new WebSocketPomeloClient(() => transport);
        int replies = 0, pushes = 0;
        client.On("p", _ => pushes++);
        client.Connect("test", null, null);
        transport.Handshake();
        client.Request("echo", null, _ => replies++);
        var manager = (EventManager)typeof(WebSocketPomeloClient)
            .GetField("eventManager", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .GetValue(client);
        client.Disconnect(WsNetWorkState.CLOSED, false);
        Assert.That(manager.InvokeCallBack(1, null), Is.False);
        Assert.That(replies, Is.Zero);
        manager.InvokeOnEvent("p", null);
        Assert.That(pushes, Is.EqualTo(1));
    }

    [Test]
    public void DisconnectDuringConnectingPreventsOpeningTransport()
    {
        var transport = new Transport();
        using var client = new WebSocketPomeloClient(() => transport);
        client.OnNetWorkStateChanged += state =>
        {
            if (state == WsNetWorkState.CONNECTING) client.Disconnect(WsNetWorkState.CLOSED, false);
        };
        client.Connect("test", null, null);
        Assert.That(transport.IsOpen, Is.False);
        Assert.That(client.NetworkState, Is.EqualTo(WsNetWorkState.CLOSED));
    }
}

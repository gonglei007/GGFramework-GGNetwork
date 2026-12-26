using System;
using System.Collections.Generic;
using SimpleJson;

namespace GGFramework.GGNetwork.Socket
{
    /// <summary>
    /// 请求回调 + 推送事件订阅管理器（线程安全）。
    ///
    /// - callBackMap：按 reqId 记录请求回调（MSG_RESPONSE 时触发）。
    /// - eventMap：按 route 记录推送订阅（MSG_PUSH 时触发）。
    /// 内部所有字典操作用锁保护，可在收发工作线程安全调用。
    /// </summary>
    public class EventManager : IDisposable
    {
        private readonly Dictionary<uint, Action<JsonObject>> callBackMap = new Dictionary<uint, Action<JsonObject>>();
        private readonly Dictionary<string, List<Subscription>> eventMap = new();
        private long epoch;

        private sealed class Subscription : IDisposable
        {
            public Action<JsonObject> Callback;
            public Action Remove;
            public void Dispose() => System.Threading.Interlocked.Exchange(ref Remove, null)?.Invoke();
        }
        private readonly object lockObj = new object();

        public void AddCallBack(uint id, Action<JsonObject> callback)
        {
            if (id <= 0 || callback == null) return;
            lock (lockObj)
            {
                if (!callBackMap.ContainsKey(id)) callBackMap[id] = callback;
            }
        }

        /// <summary>触发请求响应回调。返回是否存在对应回调。</summary>
        public bool InvokeCallBack(uint id, JsonObject data)
        {
            Action<JsonObject> cb = null;
            lock (lockObj)
            {
                if (callBackMap.TryGetValue(id, out cb))
                {
                    callBackMap.Remove(id);
                }
            }
            if (cb != null)
            {
                try { cb.Invoke(data); } catch (Exception e) { UnityEngine.Debug.LogError(e); }
                return true;
            }
            return false;
        }

        public void AddOnEvent(string eventName, Action<JsonObject> callback) =>
            Subscribe(eventName, callback);

        internal IDisposable Subscribe(string route, Action<JsonObject> callback)
        {
            var sub = new Subscription();
            if (string.IsNullOrEmpty(route) || callback == null) return sub;
            lock (lockObj)
            {
                if (!eventMap.TryGetValue(route, out var list)) eventMap[route] = list = new();
                sub.Callback = callback;
                list.Add(sub);
                sub.Remove = () =>
                {
                    lock (lockObj)
                    {
                        sub.Callback = null;
                        list.Remove(sub);
                        if (list.Count == 0 && eventMap.TryGetValue(route, out var active) && active == list)
                            eventMap.Remove(route);
                    }
                };
                return sub;
            }
        }

        public bool InvokeOnEvent(string route, JsonObject data)
        {
            var dispatch = PreparePush(route, data);
            dispatch?.Invoke();
            return dispatch != null;
        }

        // Capture while decoding, validate again before each listener. Never invoke user code under lockObj.
        internal Action PreparePush(string route, JsonObject data)
        {
            Subscription[] snapshot;
            long captured;
            lock (lockObj)
            {
                if (!eventMap.TryGetValue(route, out var list)) return null;
                captured = epoch;
                snapshot = list.ToArray();
            }
            return () =>
            {
                foreach (var sub in snapshot)
                {
                    Action<JsonObject> callback;
                    lock (lockObj)
                    {
                        if (epoch != captured) return;
                        callback = sub.Callback;
                    }
                    try { callback?.Invoke(data); } catch (Exception e) { UnityEngine.Debug.LogError(e); }
                }
            };
        }

        internal void ClearCallbacks()
        {
            lock (lockObj)
            {
                epoch++;
                callBackMap.Clear();
            }
        }

        public void Dispose()
        {
            lock (lockObj)
            {
                callBackMap.Clear();
                epoch++;
                foreach (var list in eventMap.Values)
                    foreach (var sub in list) { sub.Callback = null; sub.Remove = null; }
                eventMap.Clear();
            }
        }
    }
}

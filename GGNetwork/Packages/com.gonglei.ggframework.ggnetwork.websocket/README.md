# GGNetwork WebSocket for Pomelo

在 Unity 6000.3 的 Package Manager 中选择 **Install package from git URL**，输入以下地址。

```text
https://github.com/gonglei007/GGFramework-GGNetwork.git?path=/GGNetwork/Packages/com.gonglei.ggframework.ggnetwork.websocket#websocket-v0.1.0-preview.4
```

自定义程序集需要引用 `GGFramework.GGNetwork.WebSocket`。包内提供 `SimpleJson.JsonObject`。从源码快照迁移时，移除原 WebSocket 源码及项目内同名的 SimpleJson 副本。

```csharp
using GGFramework.GGNetwork.Socket;
using SimpleJson;

var client = new WebSocketPomeloClient();
client.On("demo.event", data => { /* 把推送排入主线程队列 */ });
client.OnNetWorkStateChanged += state =>
{
    if (state == WsNetWorkState.CONNECTED)
        client.Request("demo.echo", new JsonObject { ["text"] = "hello" },
            data => { /* 把响应排入主线程队列 */ });
};
client.Connect("ws://127.0.0.1:8080", null,
    user => { /* 读取服务端握手附带的用户数据 */ });
```

客户端先交付握手数据，再发布 `CONNECTED`。从这个状态开始可使用 `Request` 和 `Notify`。回调可在后台线程执行，更新 Unity 对象前应切回主线程。宿主负责重连策略，并可用代次检查丢弃已排入主线程队列的旧结果。使用结束时调用 `client.Dispose()` 释放连接和心跳。

preview.2 还提供 `ConnectJson`、`RequestJson`、`NotifyJson` 和 `OnJson`。这些入口使用 JSON 字符串收发对象，调用方可以选择自己的序列化库。现有 `JsonObject` 重载仍可用于旧代码。

<a id="断开和重连main"></a>
<a id="断开和重连preview2"></a>

## 断开和重连

同一客户端可以在 `DISCONNECTED` 或 `ERROR` 通知中重新调用 `Connect`。通知前会清理旧连接、心跳和待响应请求。旧连接的迟到消息、关闭通知和心跳不会操作新连接。发生传输错误时，如果已在 `ERROR` 回调中重连，旧连接会跳过后续的 `DISCONNECTED` 通知。

- `On` 和 `OnJson` 的推送订阅保留到客户端释放，重连时无需重复注册。
- `Request` 和 `RequestJson` 的响应回调只属于发出请求的连接。断开后丢弃未完成的回调，不自动重发。宿主应在断线时结束等待，并在连接仍存活时自行设置业务超时。
- 在 `CONNECTING` 通知中主动调用 `Disconnect` 可以阻止该次连接继续打开。宿主负责取消自己安排的延时重连任务。调用 `Dispose` 后须创建新客户端。

旧版 `websocket-v0.1.0-preview.1` 可用于回退。重连隔离和待处理回调清理从 preview.2 起提供。

完整的服务端回环示例见 [GGFramework-Demo](https://github.com/gonglei007/GGFramework-Demo/blob/main/documents/websocket-showcase.md)。包和完整 GGNetwork 工程共用同一份实现。

preview.3 新增 Subscribe / SubscribeJson。释放返回的 IDisposable 仅撤销本次订阅。On / OnJson 保留到客户端销毁。断线或重连会中止旧推送中尚未分发的回调，仍有效的订阅可接收新连接的后续推送。

### preview.4 单次请求

`await client.RequestJsonAsync(route, json, 5000, token)` 和 `RequestAsync` 使用正整数毫秒。响应、超时、调用方取消、连接退出只允许一个结果。超时抛出 TimeoutException，断开和主动取消返回取消任务，未连接、编码及发送错误通过任务返回。取消只回收本地等待，不撤销已发往服务器的操作。重试和幂等性由业务决定。

`PendingRequestCount` 用于观察未完成请求。旧 Request / RequestJson 仍只在成功时回调，最多保留 30 秒。需要区分失败原因的调用方应迁移到任务接口。

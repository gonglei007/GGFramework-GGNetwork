# GGNetwork

为 Unity 游戏发送 HTTP 请求、下载文件或接收 Pomelo 推送。可以独立接入传输层，沿用自己的登录、协议和重试策略。

[发一个请求](#快速开始) · [长连接](#websocket--pomelo-独立包) · [完整工程](documents/project-guide.md) · [无需服务端的演示](https://github.com/gonglei007/GGFramework-Demo#网络与用户)

[![Unity 工程 6000.7.0f1](https://img.shields.io/badge/Unity_project-6000.7.0f1-222222?logo=unity)](https://github.com/gonglei007/GGFramework-GGNetwork/blob/main/GGNetwork/ProjectSettings/ProjectVersion.txt) [![Transport v0.1.0-preview.6](https://img.shields.io/badge/Transport-v0.1.0--preview.6-2563eb)](https://github.com/gonglei007/GGFramework-GGNetwork/tree/transport-v0.1.0-preview.6) [![HttpDNS v0.1.0-preview.3](https://img.shields.io/badge/HttpDNS-v0.1.0--preview.3-2563eb)](https://github.com/gonglei007/GGFramework-GGNetwork/tree/httpdns-v0.1.0-preview.3) [![WebSocket v0.1.0-preview.4](https://img.shields.io/badge/WebSocket-v0.1.0--preview.4-2563eb)](https://github.com/gonglei007/GGFramework-GGNetwork/tree/websocket-v0.1.0-preview.4)

## 按需求选择

| 需求 | 独立包 | 宿主负责 |
| --- | --- | --- |
| HTTP、文件下载、分段传输 | [Transport](Packaging/README-transport.md) | 认证、业务错误、重试与文件校验 |
| 域名解析与缓存 | [HttpDNS](Packaging/README-httpdns.md) | 提供解析配置，安装 Transport |
| 长连接、心跳、RPC 和推送 | [WebSocket / Pomelo](GGNetwork/Packages/com.gonglei.ggframework.ggnetwork.websocket/README.md) | 重连策略、主线程更新 UI |
| 网络恢复后补发上报 | [Outbox](GGNetwork/Packages/com.gonglei.ggframework.ggnetwork.outbox/README.md) | 持久化、幂等确认和满队策略 |

## 快速开始

**没有测试服务？** 打开 [集成 Demo](https://github.com/gonglei007/GGFramework-Demo#快速开始)，进入「全部模块 → HTTP 网络」。点「服务不可用 503」，手动重试后取消，再发正常请求。观察两次失败和后续成功，服务在本机运行。

### 在自己的工程中发送 GET

在 Unity 6000.3 或更高版本的 Package Manager 选择 **Install package from git URL**。只安装 Transport 即可，自定义程序集引用 `GGFramework.GGNetwork.Runtime`。

```text
https://github.com/gonglei007/GGFramework-GGNetwork.git?path=/Transport#transport-v0.1.0-preview.6
```

把 `HttpExample.cs` 挂到场景对象，在 Inspector 中填入自己的 HTTPS 测试地址，点击 Play。

```csharp
using GGFramework.GGNetwork.Transport;
using UnityEngine;

public sealed class HttpExample : MonoBehaviour
{
    [SerializeField] string url;

    async void Start()
    {
        using var client = new RawHttpClient();
        using var request = client.Create(new RawHttpRequest(url, timeoutSeconds: 10));
        try
        {
            var reply = await request.SendAsync(destroyCancellationToken);
            Debug.Log(reply.StatusCode);
        }
        catch (System.OperationCanceledException) { }
    }
}
```

Console 会输出服务返回的状态码。HTTP 404 或 503 也有响应，业务层决定是否重试。真实项目可在主线程为每个宿主创建一个客户端，多次复用，在宿主退出时释放。

## 原始 HTTP 传输预览

[请求、取消与文件下载](Packaging/README-transport.md) · [RangeTransport 分段写入](Packaging/README-transport.md#streaming-transfers-in-preview6) · [独立 Player 验收与 HTTPS 分段计时](Tests~/TransportAcceptance/README.md)

## WebSocket / Pomelo 独立包

使用 `websocket-v0.1.0-preview.4`，按[安装与 API 示例](GGNetwork/Packages/com.gonglei.ggframework.ggnetwork.websocket/README.md)建立连接。收到 `CONNECTED` 后可用 `RequestJsonAsync` 发出带超时和取消的单次请求。断线时旧请求结束，重连后已有推送订阅仍然有效。

[断开和重连约定](GGNetwork/Packages/com.gonglei.ggframework.ggnetwork.websocket/README.md#断开和重连) · [重连回归测试](GGNetwork/Assets/Scripts/Tests/TestWebSocketReconnect.cs) · [本机握手、推送与重连演示](https://github.com/gonglei007/GGFramework-Demo/blob/main/documents/websocket-showcase.md)

## HttpDNS 独立包

HttpDNS `0.1.0-preview.3` 通过 Transport `0.1.0-preview.6` 的 `RawHttpClient` 发送解析请求，提供实例缓存、TTL、同域并发合并和退出取消。完整工程的 `HTTPDNSSystem` 兼容入口复用同一份解析器源码。Demo 直接安装独立包，固定到 `httpdns-v0.1.0-preview.3`。 [发布包](https://github.com/gonglei007/GGFramework-GGNetwork/tree/httpdns-v0.1.0-preview.3/HttpDNS) · [安装与回退规则](Packaging/README-httpdns.md) · [Demo 回环体验](https://github.com/gonglei007/GGFramework-Demo/blob/main/documents/showcase-guide.md#httpdns-回环体验)

## 离线上报

[Outbox 可选包](GGNetwork/Packages/com.gonglei.ggframework.ggnetwork.outbox/README.md) 提供带持久化回调的有界上报队列，适用于支持幂等确认的消息。`outbox-v0.1.0-preview.2` 默认拒绝满队写入，旧 Enqueue 满队会抛错。仅可丢弃队列显式选择替换队首。宿主可用 GGData 做快照落盘。

## 模块关系

独立包与完整工程的安装范围不同。需要 `HttpNetworkSystem`、UI 适配器或旧版协议时，用 Unity 6000.7.0f1 打开 `GGNetwork` 工程，按[接入指南](documents/quickstart.md)配置测试服务。

[完整工程示例](documents/project-guide.md#最小接入代码) · [HTTP、长连接和下载时序](documents/project-guide.md#关键流程时序图) · [技术手册](documents/manual.md) · [发布状态](https://github.com/gonglei007/GGFramework-Docs/blob/main/roadmap/package-status.md#ggnetwork)

## 项目导航

[框架与版本](https://github.com/gonglei007/GGFramework-Docs#模块仓库索引) · [运行 Demo](https://github.com/gonglei007/GGFramework-Demo#快速开始) · [许可与再分发](https://github.com/gonglei007/GGFramework-Docs/blob/main/roadmap/license-audit.md) · [反馈问题](https://github.com/gonglei007/GGFramework-GGNetwork/issues)

<a id="实际-unity-验证"></a>
<a id="可选-besthttp-依赖"></a>
<a id="最小接入代码"></a>
<a id="简介"></a>
<a id="目标"></a>
<a id="功能与特性"></a>
<a id="工程内容"></a>
<a id="核心模块"></a>
<a id="架构"></a>
<a id="关键流程时序图"></a>
<a id="http-请求"></a>
<a id="websocket-长连接与请求"></a>
<a id="文件下载"></a>
<a id="文档"></a>
<a id="交流反馈"></a>
<a id="依赖"></a>
<a id="获取-best-http-pro"></a>
<a id="更多资料"></a>
<a id="自动化-unity-回归与-ci"></a>

[完整工程技术手册](documents/project-guide.md) · [请求时序](documents/project-guide.md#关键流程时序图) · [BestHTTP 接入](documents/project-guide.md#可选-besthttp-依赖) · [自动化回归](documents/project-guide.md#自动化-unity-回归与-ci)

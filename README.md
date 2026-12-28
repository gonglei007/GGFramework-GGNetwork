# GGNetwork

面向 Unity 游戏客户端的可插拔网络框架，支持 HTTP、WebSocket / Pomelo、HttpDNS、下载、异常重试与断线重连。

[![Unity 工程 6000.7.0f1](https://img.shields.io/badge/Unity_project-6000.7.0f1-222222?logo=unity)](https://github.com/gonglei007/GGFramework-GGNetwork/blob/main/GGNetwork/ProjectSettings/ProjectVersion.txt) [![Transport v0.1.0-preview.6](https://img.shields.io/badge/Transport-v0.1.0--preview.6-2563eb)](https://github.com/gonglei007/GGFramework-GGNetwork/tree/transport-v0.1.0-preview.6) [![HttpDNS v0.1.0-preview.3](https://img.shields.io/badge/HttpDNS-v0.1.0--preview.3-2563eb)](https://github.com/gonglei007/GGFramework-GGNetwork/tree/httpdns-v0.1.0-preview.3) [![WebSocket v0.1.0-preview.2](https://img.shields.io/badge/WebSocket-v0.1.0--preview.2-2563eb)](https://github.com/gonglei007/GGFramework-GGNetwork/tree/websocket-v0.1.0-preview.2)

**[发布状态](https://github.com/gonglei007/GGFramework-Docs/blob/main/roadmap/package-status.md#ggnetwork)**　Transport、HttpDNS 与 WebSocket 已提供公开预览。Transport `1.0.0` 候选待放行，Outbox 处于实验阶段。

## 项目导航

[Demo 体验](https://github.com/gonglei007/GGFramework-Demo) · [架构文档](https://github.com/gonglei007/GGFramework-Docs) · [Core](https://github.com/gonglei007/GGFramework-Core) · [GGResource](https://github.com/gonglei007/GGFramework-GGResource) · **GGNetwork** · [GGUI](https://github.com/gonglei007/GGFramework-GGUI) · [GGUser](https://github.com/gonglei007/GGFramework-GGUser)

> **先体验整体框架**：[打开独立 Demo](https://github.com/gonglei007/GGFramework-Demo#快速开始)，体验资源、HTTP、UI、用户 SDK 与 Lua 的集成流程。[操作指南](https://github.com/gonglei007/GGFramework-Demo/blob/main/documents/showcase-guide.md) · [验收记录](https://github.com/gonglei007/GGFramework-Demo/blob/main/documents/showcase-verification.md)。

## 模块关系

本工程通过 UPM 固定使用 **Core v0.4.0-preview.3**。HTTP / 长连接底层可替换，UI 和日志由 `UIAdaptor` / `LogAdaptor` 委托接入；宿主可组合 GGUI 或自己的界面系统。旧长连接在收到压缩文本响应时调用 Core 的 `GZipText`。普通诊断写入 Unity Console，业务上报仍可通过 `LogAdaptor` 接入。

完整依赖图、工程锁定版本和源码副本边界由[架构文档中心](https://github.com/gonglei007/GGFramework-Docs#模块关系)统一维护。 [框架迭代计划与当前任务](https://github.com/gonglei007/GGFramework-Docs/blob/main/roadmap/project-milestone-backlog.md)

[Outbox 可选包](GGNetwork/Packages/com.gonglei.ggframework.ggnetwork.outbox/README.md) 提供带持久化回调的有界上报队列，适用于支持幂等确认的消息。`outbox-v0.1.0-preview.2` 默认拒绝满队写入，旧 Enqueue 满队会抛错。仅可丢弃队列显式选择替换队首。宿主可用 GGData 做快照落盘。

## 原始 HTTP 传输预览

[独立 Player 验收与 HTTPS 分段计时](Tests~/TransportAcceptance/README.md)

宿主需要保留自身 HTTP 契约时，可使用同一规范源的 `GGFramework.GGNetwork.Transport`：`RawHttpClient` 负责请求归属，`RawHttpExchange` 负责单次发送、取消、响应快照与原生释放，`HttpRequestDriver` 统一在 Unity 主线程执行。旧 UnityWebRequest 后端也使用这条传输，原高层 JSON、头字段和错误策略仍由原接口处理。

在 Unity Package Manager 中选择 **Install package from git URL**，填写：

```text
https://github.com/gonglei007/GGFramework-GGNetwork.git?path=/Transport#transport-v0.1.0-preview.6
```

Transport [preview.6](https://github.com/gonglei007/GGFramework-GGNetwork/releases/tag/transport-v0.1.0-preview.6) 新增 [RangeTransport](Packaging/README-transport.md#streaming-transfers-in-preview6)，用于 GGHotUpdate preview.4 的分段请求和限量写盘。单次请求只负责传输，跨镜像重试、摘要校验和断点归属由热更新层负责。

包内包含 `RawHttpClient`、按实例管理的 `FileDownloadClient` 和共用的 Unity 主线程驱动。文件下载直接落盘，支持取消清理和成功后原子提交。BestHTTP 与旧协议包装由完整工程提供。HttpDNS 可单独安装并复用 Transport。[传输接入说明](Packaging/README-transport.md) · [独立导出脚本](Packaging/export-transport.mjs)

## HttpDNS 独立包

HttpDNS `0.1.0-preview.3` 通过 Transport `0.1.0-preview.6` 的 `RawHttpClient` 发送解析请求，提供实例缓存、TTL、同域并发合并和退出取消。完整工程的 `HTTPDNSSystem` 兼容入口复用同一份解析器源码。Demo 直接安装独立包，固定到 `httpdns-v0.1.0-preview.3`。 [发布包](https://github.com/gonglei007/GGFramework-GGNetwork/tree/httpdns-v0.1.0-preview.3/HttpDNS) · [安装与回退规则](Packaging/README-httpdns.md) · [Demo 回环体验](https://github.com/gonglei007/GGFramework-Demo/blob/main/documents/showcase-guide.md#httpdns-回环体验)

## WebSocket / Pomelo 独立包

`com.gonglei.ggframework.ggnetwork.websocket` 预览版提供 WebSocket 握手、心跳、Pomelo 请求与响应及服务端推送。完整工程也引用这份包源码。宿主负责重连间隔、上限和界面状态。 [安装与 API 示例](GGNetwork/Packages/com.gonglei.ggframework.ggnetwork.websocket/README.md) · [Demo 回环体验](https://github.com/gonglei007/GGFramework-Demo/blob/main/documents/websocket-showcase.md)

`main` 支持在断开通知中复用同一个客户端重连。旧请求回调随连接清理，推送订阅保留。[断开和重连约定](GGNetwork/Packages/com.gonglei.ggframework.ggnetwork.websocket/README.md#断开和重连main) · [重连回归测试](GGNetwork/Assets/Scripts/Tests/TestWebSocketReconnect.cs)

## 快速开始

在准备存放代码的目录运行：

```powershell
git clone https://github.com/gonglei007/GGFramework-GGNetwork.git
# 在 Unity Hub 中打开 GGFramework-GGNetwork/GGNetwork
```

1. 用 Unity **6000.7.0f1** 打开 `GGNetwork` 工程，等待 Core 和 Unity 包解析完成。
2. 查看模块场景 [Demo.unity](GGNetwork/Assets/Demo/Demo.unity) 与[演示脚本](GGNetwork/Assets/Demo/Scripts/Demo.cs)。联机前将 HTTP、Pomelo 地址 / 端口和 HttpDNS 配置替换为自己的测试服务。
3. 按场景按钮观察请求、异常反馈和重连。单独克隆集成 Demo 即可用本地服务体验 HTTP、WebSocket 握手、收发、推送和断线重连。[WebSocket 操作步骤](https://github.com/gonglei007/GGFramework-Demo/blob/main/documents/websocket-showcase.md)
4. 新项目先按[快速接入指南](documents/quickstart.md#选择接入方式)选择独立包或完整工程。完整工程接入还需要 WebSocket 包、Core 和对应程序集依赖。

### 实际 Unity 验证

Unity `6000.7.0f1` 的共享回归已在 `main` 提交 `3a52be4` 上完成，实际 Unity 作业通过。覆盖范围以该次作业及其验收产物为准。[GitHub Actions](https://github.com/gonglei007/GGFramework-GGNetwork/actions/runs/48784967494)

2026-11-20 在 Windows 11 / Unity 6000.3.13f1 实跑默认工程：EditMode **162 通过、0 失败、0 跳过**，退出码 0（含 2 项可选依赖回归）。[环境、时间、原始 XML 摘要及逐项结果](documents/unity-verification-2026-11-20.json)。首次原始检出因缺失 BestHTTP 无法编译，修复后重跑通过；这不是第三方后端或真实业务服务的联调结论。

### 可选 BestHTTP 依赖

默认检出只使用 UnityWebRequest，不需要 BestHTTP。安装兼容的 BestHTTP 插件并确保 `GGFramework.GGNetwork` 程序集能引用它后，才可添加 `GGNETWORK_BESTHTTP` 脚本宏并选择旧 BestHTTP 后端；EagleEye 也依赖该开关。未安装时显式选择 BestHTTP 会抛出 `NotSupportedException`，不会静默切换后端。本次 Unity 验证覆盖默认后端编译与模块测试，未验收第三方 BestHTTP 版本兼容性和真实 EagleEye 服务。

### 最小接入代码

按[导入步骤](documents/quickstart.md#1-导入)复制完整工程源码，并在 `Packages/manifest.json` 添加 **GGFramework.Core** 依赖（`#v0.4.0-preview.3`，基础类单一源）。将代码保存为 `NetworkHello.cs` 并挂到场景对象，把示例 URL 与参数替换为自己的测试服务：

```csharp
using UnityEngine;
using SimpleJson;
using GGFramework.GGNetwork;

public sealed class NetworkHello : MonoBehaviour
{
    private void Start()
    {
        GameNetworkSystem.Instance.Init();
        // Init() 会设置默认配置；自定义参数在其后写入。
        NetworkConst.InitEx(secretKey: "your-key", deviceUID: SystemInfo.deviceUniqueIdentifier,
            channel: "dev", clientVersion: Application.version);

        var param = new JsonObject();
        param["username"] = "player1";
        HttpNetworkSystem.Instance.PostWebRequest("http://api.example.com", "/user/login",
            param, HttpNetworkSystem.ExceptionAction.ConfirmRetry,
            response => Debug.Log(response.ToString()));
    }
}
```

> 完整接入流程见 [如何快速接入?](documents/quickstart.md) 与 [技术手册](documents/manual.md)

![GGNetwork](assets/images/GGNetwork_banner.png)

## 简介

> 它不是一个网络功能的底层实现，它封装了游戏客户端所需的一些网络特性，让游戏网络的稳定性和体验感更好。并且可以很方便地挂载第三方或者自定义的网络底层模块。

框架面向不同业务层级的功能划分：

* **游戏业务层** — 交给游戏业务开发环节处理
* **游戏网络层** — 框架提供异常检查与处理
* **网络通信层** — 框架提供异常检查与处理

### 目标

为游戏客户端提供：

* 更好的网络稳定性
* 更好的网络交互体验

## 功能与特性

**网络交互体验**

- 支持 UI 反馈回调挂载，接入简单，当网络连接、请求发生异常或等待时，获得更好的交互体验
- 支持多线程请求，避免网络卡顿对 UI 产生影响
- 支持请求异常响应，例如失败后自动重试、手动重试、忽略等
- 支持断线重连，包括自动重连、手动重连

**网络质量保障**

- 支持 HttpDNS，避免玩家端的 DNS 劫持
- 支持网络异常上报，让开发者了解分布各地的玩家的网络状况

**第三方支持**

- 支持 **HTTP/HTTPS 连接**（已实现）：默认使用 **Unity 原生 `UnityWebRequest`** 作为 HTTP 底层（内部实现，具备超时/Header 注入/状态映射/异常上报，`HttpNetworkSystem.UseUnityWebRequest` 可回退）；也可挂载自定义或其它第三方 HTTP 模块
- 支持 **Socket / 长连接**（已实现）：**内置**基于 WebSocket + Pomelo 协议的客户端（`GGFramework.GGNetwork.Socket`，传输层用 `ClientWebSocket`，应用层内化握手/心跳/请求-响应/推送路由）；可通过 `BaseNetworkClient` 挂载其它第三方长连接模块，并保留 TCP 版 `PomeloClient` 作为可切换回退（`NetworkSystem.UseWebSocket=false`）
- 支持 **HttpDNS Provider 插拔**：预置橙域实现，工厂预留腾讯、阿里

> **可插拔设计**：框架通过 `IHTTPFactory`（HTTP 底层）、`BaseNetworkClient`（长连接底层）、`UIAdaptor`/`LogAdaptor`（UI 与上报解耦）、`HTTPDNSFactory`（域名解析）等抽象接口，将各类底层实现与业务解耦，可自由替换或挂载第三方实现。

## 工程内容

<table>
    <tr><th>目录</th><th>内容</th><th>说明</th></tr>
    <tr>
        <td>GGNetwork/Assets/Scripts/GGNetwork</td>
        <td>框架代码</td>
        <td>可以直接复制到目标工程中使用。</td>
    </tr>
    <tr>
        <td>GGNetwork/Assets/Demo</td>
        <td>演示工程</td>
        <td>可以作为框架使用的参考。</td>
    </tr>
</table>

## 核心模块

| 模块 | 说明 |
| ---- | ---- |
| `GameNetworkSystem` | 系统总入口，按固定顺序完成整体初始化编排 |
| `HttpNetworkSystem` | HTTP 层总入口：`Post/Get` 请求、异常处理策略、参数签名、多线程、结果统一分发 |
| `NetworkSystem` | 长连接总入口：客户端连接管理（默认 game / notify 两条）、请求发送、轮询刷新 |
| `DownloadSystem` | 文件下载管理：Unity 原生 `DownloadHandlerFile` 边下边写、进度/总大小回调、失败自动重试 |
| `HTTPDNSSystem` | 域名解析：本地缓存、TTL 定时刷新、按 IP 替换 host |
| `ServiceCenter` | 网络服务中心：连接/请求超时参数、服务域名动态刷新 |

## 架构

完整工程的业务包装与独立包共用传输实现。独立 Transport 提供原始 HTTP 和文件下载，独立 WebSocket 提供 Pomelo 客户端，界面反馈与重连策略由宿主负责。

![GGNetwork 完整工程与独立包的依赖关系](documents/exports/GGNetwork_Architecture.png)

完整工程通过虚线所示的可选入口，在发送前查询 `HTTPDNSSystem` 的缓存。该功能默认关闭，启用后只对命中缓存的明文 HTTP 路径替换域名。另一条虚线表示旧入口与独立包共享解析器源码。独立包依赖 Transport，Demo 直接固定发布包，解析失败时由宿主沿用原域名。[HttpDNS 配置](documents/quickstart.md#7-httpdns-配置) · [draw.io 源图](documents/TDD/GGNetwork_Architecture.drawio)

### 关键流程时序图

以下三张时序图按源码核实绘制，涵盖框架三条核心链路：HTTP 请求（多线程 + 主线程调度）、WebSocket 长连接与请求-响应、文件下载（边下边写 + 失败重试）。图以 **mermaid** 内嵌维护（GitHub 原生渲染），格式约定见 GGFramework-Docs `architecture/architecture-diagram.md` §5。

#### HTTP 请求

`HttpNetworkSystem` 在子线程（`TaskSystem`）发起，但 `UnityWebRequest` 必须主线程创建与发送，因此经 `HttpRequestDriver` 把发送协程投递回主线程，完成后统一由 `OnRequestFinished` 分发成功/错误/超时。

```mermaid
sequenceDiagram
    participant Biz as 游戏业务
    participant HNS as HttpNetworkSystem
    participant Fac as HTTPFactory
    participant Req as UnityWebRequestRequest
    participant TS as TaskSystem 子线程
    participant Drv as HttpRequestDriver 主线程
    participant UWR as UnityWebRequest

    Biz->>HNS: PostWebRequest 地址/命令/参数/回调
    HNS->>HNS: PreProcessParam 签名, 可选 HTTPDNS 换 IP
    HNS->>Fac: CreateHTTPRequest
    Fac-->>HNS: HTTPRequest 实例
    HNS->>Req: CreatePostRequest 配置 Header/Body
    HNS->>HNS: DoSendRequest, ShowWaiting true
    HNS->>TS: QueueJob
    TS->>Req: SendRequest
    Req->>Drv: Enqueue 投递主线程
    Drv->>UWR: StartCoroutine, SendWebRequest
    UWR-->>Req: Result Success/Error/Timeout
    Req->>HNS: OnRequestFinished
    HNS->>HNS: ShowWaiting false, 校验 code, HandleServerData
    HNS-->>Biz: callback responseObject
    Note over HNS,Biz: 失败走 OnExceptionHandler<br/>UIAdaptor 弹窗重试 / LogAdaptor 上报
```

#### WebSocket 长连接与请求

`NetworkSystem` 管理多条 `BaseNetworkClient`（默认 `game` / `notify`）。连接与请求均在子线程发起，事件经内部队列在主线程 `Update` 出队回调；断线时按 `AutoReconnectTimes` / `ReconnectionDelay` 自动重连。

```mermaid
sequenceDiagram
    participant Biz as 游戏业务
    participant NS as NetworkSystem
    participant Cli as WebSocketNetworkClient
    participant TS as TaskSystem 子线程
    participant Ws as WebSocketPomeloClient
    participant Srv as 服务器

    Note over Biz,Cli: 连接阶段
    Biz->>NS: ConnectNetworkClient name/host/port
    NS->>Cli: Open, ShowWaiting true
    Cli->>TS: QueueJob, client.Connect ws 地址
    TS->>Ws: Connect 并握手
    Ws->>Srv: WebSocket 握手
    Srv-->>Ws: 握手成功
    Ws-->>Cli: OnNetWorkStateChanged CONNECTED
    Cli->>Cli: InnerEventTrigger, 主线程 Update 出队
    Cli-->>NS: onConnected
    NS-->>Biz: callback code OK

    Note over Biz,Srv: 请求-响应阶段
    Biz->>NS: SendRequest name/route/msg
    NS->>Cli: Request 入 requestList
    Cli->>Cli: Update Initial 到 DoSendRequest
    Cli->>TS: QueueJob, InnerRequest
    TS->>Ws: Request 编码 Pomelo 包
    Ws->>Srv: 发送
    Srv-->>Ws: 响应
    Ws-->>Cli: callback response, 置 Finished
    Cli->>Cli: InnerDoResponse 入 responseQueue
    Cli->>Cli: Update OnRequestFinish 解包校验
    Cli-->>Biz: request.DoCallback
    Note over Cli: 断线自动重连<br/>AutoReconnectTimes / ReconnectionDelay
```

#### 文件下载

`DownloadSystem` 在 Unity 主线程通过 `DownloadHandlerFile` 流式写入目标目录中的独立临时文件，响应成功后再移动或替换正式文件。失败和取消会清理临时文件，旧文件在提交成功前仍可读取。

`RequestDownload` 保留原签名。需要单独取消时，可以改用参数相同的 `RequestDownloadTask`，并调用返回句柄的 `Cancel()`。取消后可通过 `IsDone` 判断清理何时完成。`ClearDownLoad()` 可取消所有已提交任务。同一规范化路径已有任务时，后来的请求会收到一次 `complete(null)`。主动取消会抑制完成回调。

```mermaid
sequenceDiagram
    participant Biz as 游戏业务
    participant DS as DownloadSystem
    participant UWR as UnityWebRequest DownloadHandlerFile
    participant Disk as 本地文件

    Biz->>DS: 请求下载
    alt 目标路径已被占用
        DS-->>Biz: complete null
    else 预留目标路径
        DS->>UWR: Unity 主线程发送 GET
        UWR->>Disk: 流式写入同目录临时文件
        alt 下载成功
            DS->>Disk: 关闭写入并移动或替换目标
            DS-->>Biz: 提交成功返回 URL，失败返回 null
        else 传输失败
            DS->>Disk: 删除临时文件
            DS->>DS: 等待 3 秒重试，最多 3 次
        else 取消
            DS->>UWR: Abort 并释放请求
            DS->>Disk: 删除临时文件
        end
    end
```

## 文档

* [如何快速接入?](documents/quickstart.md)
* [技术手册](documents/manual.md)

## 交流反馈

使用过程中遇到问题、有改进建议，或是想聊聊游戏客户端网络方面的经验，欢迎加入我们：

| 渠道 | 说明 |
| ---- | ---- |
| **QQ 群** `242500383` | [加入交流群](https://qm.qq.com/cgi-bin/qm/qr?k=fy4Z65nE-5Jd1ay8FkJpDc9iPJyW3d38&jump_from=webapi) 点击加入游戏研发与技术交流群，群内可即时反馈问题 |
| **GitHub Issues** | 提交 bug / 功能建议，点右上角 [New Issue](https://github.com/gonglei007/GGFramework-GGNetwork/issues) |

> 反馈问题时请附上包版本或提交号、Unity 版本、运行平台和复现步骤。

## 依赖

| 依赖 | 性质 | 说明 / 获取方式 |
| ---- | ---- | ---- |
| **Unity Web Request** | 内置（默认） | HTTP 底层**默认内置** Unity 原生实现（传输层用 `UnityEngine.Networking.UnityWebRequest`，见 `Scripts/GGNetwork/HTTP`），不依赖第三方 HTTP 库 |
| **Best HTTP (Pro)** | 可选（第三方适配） | 原 HTTP 底层，已迁移；如需回退可选购导入后经 `HttpNetworkSystem.UseUnityWebRequest=false` 启用，见下方"获取 Best HTTP (Pro)" |
| **PomeloClient / UnityWebSocket** | 内置（回退） | 长连接**默认已内置内部 WebSocket 实现**（`GGNetwork/Packages/com.gonglei.ggframework.ggnetwork.websocket/Runtime`）；外部 TCP 版 `PomeloClient` 仅作可选回退底层（`Assets/LocalPackages`，`NetworkSystem.UseWebSocket=false` 时启用） |
| **GGFramework.Core** | UPM（必需） | `Singleton` / `CoroutineUtil` / `TaskSystem`（`GTask`）及旧网络文本 `GZipText` 的单一源，经 UPM git URL 引用 `#v0.4.0-preview.3`；工程内本地副本已删除 |

### 获取 Best HTTP (Pro)

Best HTTP (Pro) 是付费商业插件，出于许可协议考虑**不随仓库分发**。使用前需：

1. 从 [Asset Store - Best HTTP (Pro)](https://assetstore.unity.com/packages/tools/network/best-http-2-187279) 或 [官方商店](https://besthttp.net/) 购买并下载
2. 将插件导入到 `GGNetwork/Assets/LocalPackages/Best HTTP (Pro)/`
3. 确认与框架引用的版本匹配（框架已适配其公开 API）

> **说明**：框架 HTTP 层与下载系统均已默认使用 **Unity 原生实现**，无需 Best HTTP (Pro) 即可运行。Best HTTP (Pro) 现为**可选回退**（`HttpNetworkSystem.UseUnityWebRequest=false` 时启用）；也可通过 `IHTTPFactory` 挂载其它第三方 HTTP 实现。

## 更多资料

* [游戏开发图谱](https://github.com/gonglei007/GameDevMind)
  * [客户端网络系统](https://github.com/gonglei007/GameDevMind/blob/main/mds/3.1.4.%E5%AE%A2%E6%88%B7%E7%AB%AF%E7%BD%91%E7%BB%9C%E7%B3%BB%E7%BB%9F.md)

## 自动化 Unity 回归与 CI

本仓契约：[ci/unity-regression.json](ci/unity-regression.json)。EditMode 门槛为 167 项，覆盖 HttpDNS 缓存和 TTL、下载生命周期及可选 BestHTTP 缺失时的错误反馈。

- 从已审查的 Demo 仓库根目录，按[一次性 Windows runner 使用说明](https://github.com/gonglei007/GGFramework-Demo/blob/main/tools/ci/README.md#ci-触发与-runner-启动)运行 [Start-OneShotRunner.ps1](https://github.com/gonglei007/GGFramework-Demo/blob/main/tools/ci/Start-OneShotRunner.ps1)。先用 `-ShowPaths` 预览 SSD 工作目录和 UPM 缓存，再指定 `-Repository gonglei007/GGFramework-GGNetwork` 和 `-Commit`（本次运行在目标仓库的完整提交 SHA）。每轮结束后自动注销 runner，不安装服务或上传 Unity 许可证。
- **CI 执行器**固定使用 [Demo `285e4c5`](https://github.com/gonglei007/GGFramework-Demo/tree/285e4c50eb0d8df8690527396999ea7cc7ee8d45/tools/ci)。[本地复现与报告说明](https://github.com/gonglei007/GGFramework-Demo/blob/285e4c50eb0d8df8690527396999ea7cc7ee8d45/tools/ci/README.md)与该版本对应。契约检查通过后，仍需核对目标提交的 Unity 作业及报告。

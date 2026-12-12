# GGNetwork 快速接入指南

此框架提供灵活的使用方式。可以选择完全使用框架附带的第三方接入能力；也可以选择自定义接入网络底层的实现。

## 选择接入方式

| 需求 | 接入路径 |
| --- | --- |
| 发送原始 HTTP、保留宿主自己的协议，或流式下载文件 | [Transport UPM 接入](../Packaging/README-transport.md) |
| 建立 WebSocket/Pomelo 长连接 | [WebSocket UPM 接入](../GGNetwork/Packages/com.gonglei.ggframework.ggnetwork.websocket/README.md) |
| 为宿主提供域名解析、TTL 缓存、并发合并和失败回退 | [HttpDNS UPM 接入](../Packaging/README-httpdns.md) |
| 接入原有 HTTP 业务包装、`HTTPDNSSystem` 或 UI 适配 | 使用下文的完整工程接入 |

## 1. 导入

- 复制 `GGNetwork/Assets/Scripts/GGNetwork/` 目录到你的工程
- 完整源码中的 `WebSocketNetworkClient` 依赖 `WebSocketPomeloClient`。按 [WebSocket 包说明](../GGNetwork/Packages/com.gonglei.ggframework.ggnetwork.websocket/README.md) 安装发布包，或从本仓复制该内嵌包到目标工程的 `Packages/`，选择其中一种。
- 完整源码已包含 Raw HTTP、文件下载和共享驱动。完整工程沿用自己的实现；仅使用独立传输时，直接安装 Transport UPM 包即可。
- 从本仓库的 `GGNetwork/Assets/LocalPackages` 安装或复制 SimpleJson，确保目标程序集能引用它。
- 在 `Packages/manifest.json` 添加 **GGFramework.Core** 依赖（基础类单一源，经 UPM 引用）：`"com.gonglei.ggframework.core": "https://github.com/gonglei007/GGFramework-Core.git#v0.4.0-preview.3"`
- 不要复制 `.asmdef` 文件到你的工程，或者根据需要修改引用（若保留 asmdef，需保持对 `GGFramework.Core.Runtime`、WebSocket 包程序集以及所选第三方依赖的引用）

### 工程依赖

默认 HTTP 后端使用 Unity 原生 `UnityWebRequest`，长连接使用 WebSocket UPM 包中的 Pomelo 客户端。底层也可通过 `IHTTPFactory` 或 `BaseNetworkClient` 替换。想先观察本机连接、收发和重连，可按 [Demo WebSocket 指南](https://github.com/gonglei007/GGFramework-Demo/blob/main/documents/websocket-showcase.md)运行回环示例。

| 依赖 | 说明 | 必选 |
|----------|------|------|
| GGFramework.Core | 基础类与旧长连接 GZip 文本（`Singleton` / `CoroutineUtil` / `TaskSystem` / `GZipText`），UPM git URL 引用 `#v0.4.0-preview.3` | 是 |
| SimpleJson | 一个简单轻便的 Json 库 | 是 |
| Best HTTP (Pro) | 一个优秀的 Http 网络库（现为可选回退，默认用内置 `UnityWebRequest`） | 否，可替换 |
| Unity WebSocket (Pomelo) | Pomelo 网络框架的客户端网络库（现为可选回退，默认用内置 WebSocket） | 否，可替换 |

## 2. 初始化代码

在合适的地方（如游戏启动时）初始化网络系统：

```mermaid
flowchart LR
    Init["GameNetworkSystem.Init()<br/>启动子系统并设置默认参数"]
    Init --> Settings["NetworkConst.InitEx(...)<br/>写入项目参数"]
    Settings --> Request["发送第一个请求"]
```

```csharp
using GGFramework.GGNetwork;

void Start()
{
    GameNetworkSystem.Instance.Init();

    // Init() 会设置默认参数，因此自定义值在初始化后写入。
    NetworkConst.InitEx(
        secretKey: "your-secret-key",
        deviceUID: SystemInfo.deviceUniqueIdentifier,
        channel: "google-play",
        clientVersion: Application.version
    );

    // 绑定 UI 回调（可选）
    HttpNetworkSystem.Instance.UIAdaptor.onWaiting = (bool show) => {
        // 显示/隐藏网络加载遮罩
    };
}
```

## 3. 调用网络接口

### HTTP GET 请求

```csharp
HttpNetworkSystem.Instance.GetWebRequest(
    "http://api.example.com",      // 服务器地址
    "/user/info?uid=12345",        // 请求路径和参数
    HttpNetworkSystem.ExceptionAction.ConfirmRetry,  // 异常处理方式
    (JsonObject response) => {
        // 处理返回的 JSON 响应
        Debug.Log(response.ToString());
    }
);
```

### HTTP POST 请求

```csharp
JsonObject param = new JsonObject();
param["username"] = "player1";
param["password"] = "123456";

HttpNetworkSystem.Instance.PostWebRequest(
    "http://api.example.com",      // 服务器地址
    "/user/login",                 // 请求路径
    param,                         // JSON 参数
    HttpNetworkSystem.ExceptionAction.ConfirmRetry,  // 异常处理方式
    (JsonObject response) => {
        // 处理登录响应
        if (response.ContainsKey("token")) {
            HttpNetworkSystem.Token = response["token"].ToString();
        }
    }
);
```

### 参数说明

| 参数 | 类型 | 说明 |
|------|------|------|
| `httpAddress` | `string` | 服务器基础 URL，如 `http://api.example.com` |
| `command` | `string` | 请求路径，如 `/user/login` |
| `paramObject` | `JsonObject` | JSON 格式的请求参数 |
| `exceptionAction` | `ExceptionAction` | 异常处理策略，默认为 `ConfirmRetry` |
| `callback` | `Action<JsonObject>` | 请求成功的回调函数 |

## 4. 关联 UI

绑定 UI 回调后，网络发生各种反馈时可以通过 UI 表现出来，获得更好的体验。

如果不设置，网络的各种情况就不会通过 UI 表现出来，但不影响网络系统的使用。

### 绑定本地化文本

```csharp
HttpNetworkSystem.Instance.UIAdaptor.onGetText = (string text) => {
    // 返回对应语言的本地化文本
    return Localization.GetText(text);
};
```

### 绑定对话框

```csharp
HttpNetworkSystem.Instance.UIAdaptor.onDialog = (string title, string msg, bool retry, Action<bool> callback) => {
    // 弹出对话框
    UIManager.ShowConfirmDialog(title, msg, () => {
        callback(true);   // 重试
    }, () => {
        callback(false);  // 取消
    });
};
```

### 绑定网络等待遮罩

```csharp
HttpNetworkSystem.Instance.UIAdaptor.onWaiting = (bool waiting) => {
    // 根据 waiting 的值，显示或者隐藏网络等待遮罩
    if (waiting) {
        LoadingMask.Show();
    } else {
        LoadingMask.Hide();
    }
};
```

## 5. WebSocket 长连接使用

可先查看 [Demo 的收发与重连时序](https://github.com/gonglei007/GGFramework-Demo/blob/main/documents/websocket-showcase.md#收发与重连时序)，了解本机示例中的握手、回显和重连接线。

```csharp
// 连接服务器
NetworkSystem.Instance.ConnectNetworkClient(
    "game",
    "127.0.0.1",
    3014,
    (JsonObject result) => {
        if (result["code"].ToString() == "200") {
            Debug.Log("连接成功!");
        }
    }
);

// 发送消息
JsonObject msg = new JsonObject();
msg["action"] = "chat";
msg["content"] = "Hello!";
NetworkSystem.Instance.SendRequest(
    "game",
    "chat.chatHandler.send",
    msg,
    (JsonObject response) => {
        Debug.Log("收到回复: " + response.ToString());
    }
);

// 断开连接
NetworkSystem.Instance.CloseClient("game");
```

完整工程旧 `IClient` 的压缩响应仍是 Base64 包裹的 UTF-8 GZip 文本。响应送入 [Core GZipText](https://github.com/gonglei007/GGFramework-Core#040-preview3gzip-文本编解码) 解码，再交给原业务回调。诊断日志可在 Unity Console 查看。

## 6. 下载系统使用

```csharp
DownloadSystem.Instance.RequestDownload(
    "http://cdn.example.com/bundle.zip",           // 下载 URL
    Application.persistentDataPath + "/bundle.zip", // 保存路径
    (float progress) => {
        // 下载进度回调 (0.0 ~ 1.0)
        Debug.LogFormat("进度: {0:P}", progress);
    },
    (int totalSize) => {
        // 文件总大小回调
        Debug.LogFormat("总大小: {0} bytes", totalSize);
    },
    (string completedUrl) => {
        // 下载完成回调
        Debug.Log("下载完成: " + completedUrl);
    }
);
```

## 7. HTTPDNS 配置

```csharp
// 启用 HTTPDNS
HttpNetworkSystem.Instance.EnableHttpDNS = true;

// 设置 HTTPDNS API 地址
HTTPDNSSystem.Instance.SetAPIHost("dns-api.example.com:40021");

// 预解析关键域名
string[] domains = { "api.example.com", "cdn.example.com" };
HTTPDNSSystem.Instance.ParseHosts(domains, (caches, status, message) => {
    Debug.LogFormat("预解析完成: {0} 个域名, 状态: {1}", caches.Count, status);
});
```

## 8. 日志上报配置

```csharp
// 绑定网络异常上报
HttpNetworkSystem.Instance.LogAdaptor.onPostNetworkError = (string host, JsonObject param) => {
    string reportJson = SimpleJson.SimpleJson.SerializeObject(param);
    // 将错误信息上报到日志服务器
    LogServer.ReportError(host, reportJson);
};
```


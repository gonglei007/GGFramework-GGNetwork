# GGNetwork HTTP transport

Install the preview in Unity 6000.3 through Package Manager with this Git URL.

```text
https://github.com/gonglei007/GGFramework-GGNetwork.git?path=/Transport#transport-v0.1.0-preview.6
```

Create one client per owner on the Unity main thread and dispose it when that
owner exits. The following method can run from that owner or a worker.

```csharp
using System.Threading;
using System.Threading.Tasks;
using GGFramework.GGNetwork.Transport;

static async Task<RawHttpResponse> GetAsync(RawHttpClient client, string url, CancellationToken token)
{
    using var exchange = client.Create(new RawHttpRequest(url, timeoutSeconds: 10));
    return await exchange.SendAsync(token);
}
```

Read `StatusCode` and `Text` from the returned snapshot, including HTTP 4xx/5xx
responses. Cancellation cancels the returned task; disposing the client also
cancels its pending exchanges.

RawHttpClient owns each RawHttpExchange. Construct the client on Unity's main
thread; immutable descriptors may be created and sent from workers afterwards.
The shared HttpRequestDriver dispatches every Unity operation, cancellation and
native disposal to the main thread. The legacy UnityWebRequestRequest backend
uses the same transport while keeping its existing headers and envelope policy.

Each exchange sends once, owns its native handlers and snapshots response bytes,
text, headers, status and errors before disposal. The snapshot survives disposal.
HTTP errors are readable responses; CancellationToken, Abort, client disposal
and driver disable/destroy cancel the operation. Dispose clients/scopes and
exchanges that the host no longer needs. Queued/unsent exchanges are also owned.

The raw layer does not inject legacy device/version/Bearer fields, parse business
JSON, show UI, sign, persist cookies or retry. Callers retain those rules.
ExplicitCookiesOnly matches the host's existing policy of clearing Unity's cached
cookies for the URI immediately before sending explicit headers; it is not a
separate browser-cookie implementation. Pass `redirectLimit: 0` for requests
that must stay on their original route. Omit it to keep Unity's default.

## Streaming file downloads

Create a `FileDownloadClient` on Unity's main thread for each owner. It uses the same
driver as `RawHttpClient`. Submit a download with an HTTP(S) URL and a destination path.

```csharp
var downloads = new FileDownloadClient(maxRetries: 2, retryDelaySeconds: 1);
var transfer = downloads.Download(url, destination,
    progress: value => ShowProgress(value),
    complete: committedUrl => HandleDownloadResult(committedUrl));
```

The download streams into a sibling temporary file, reserves the normalized
destination while queued, active or waiting to retry, and replaces the destination
only after success. The completion callback receives the URL after commit or null
on failure. Progress and completion callbacks run on Unity's main thread. A successful
`Cancel()` suppresses completion. `IsDone` becomes true after cleanup releases the
destination, and `IsWaitingToRetry` reports the retry-delay state. Dispose the owner
when leaving its screen or scene. It cancels only its own downloads, and disposal
on the main thread finishes cleanup before it returns.

The legacy `DownloadSystem` component forwards to the same implementation.

Exported packages contain the shared driver, raw API and streaming file downloads. Legacy policy, BestHTTP,
sockets and third-party libraries stay in the full project or their own package. HttpDNS has a separate package that depends on Transport.
Maintainers can run `node Packaging/export-transport.mjs <new-output-directory>`
to generate the package and source receipt. The published tag points to a
commit that adds the generated package under `Transport/`; its parent is the
source revision used to generate the package.

## Streaming transfers in preview.6

Transport preview.6 adds `RangeTransport` for Windows and Android. Create one per update session and dispose it after all workers finish. Each `ReceiveAsync` call makes one request. Use HTTPS or loopback HTTP, a private scratch file, an explicit byte cap and a deadline. Cookies, redirects and automatic decompression are off. A 206 must cover the requested suffix exactly. A 200 replaces the prefix. A 416 or invalid range marks the prefix for removal. TransferFailure exposes status, RetryAfter and DiscardPartial. The caller owns retries, cancellation, whole-file verification and promotion. See GGHotUpdate preview.4 for the complete policy. This API does not change RawHttpClient or FileDownloadClient.

## Upgrade and rollback

Keep `GGFramework.GGNetwork.Runtime` and pin the package in the host manifest.
Raw HTTP and FileDownloadClient use UnityWebRequest. RangeTransport uses HttpClient.
The host owns verified promotion and cleanup of range scratch files. Check both
paths before rollout. To roll back, restore the previous consumer code and lock
together. A host using RangeTransport needs at least preview.6.

The standalone archive excludes HttpDNS, WebSocket, BestHTTP and application
adapters. Release licensing and supported platforms await confirmation.

# GGNetwork raw HTTP transport

Install the preview in Unity 6000.3 through Package Manager with this Git URL.

```text
https://github.com/gonglei007/GGFramework-GGNetwork.git?path=/Transport#transport-v0.1.0-preview.3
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

Exported packages contain the shared driver and raw API. Legacy policy, BestHTTP,
sockets, HttpDNS and third-party libraries stay in the GGNetwork project.
Maintainers can run `node Packaging/export-transport.mjs <new-output-directory>`
to generate the package and source receipt. The published tag points to a
commit that adds the generated package under `Transport/`; its parent is the
source revision used to generate the package.

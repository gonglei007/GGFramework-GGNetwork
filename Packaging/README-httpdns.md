# GGNetwork HttpDNS

If a host-supplied clock throws while caching a response, the shared task faults and a later lookup can retry. Disposing the resolver from that callback cancels the lookup.

Use Unity 6000.3 Package Manager to install both Git URLs:

```text
https://github.com/gonglei007/GGFramework-GGNetwork.git?path=/Transport#transport-v0.1.0-preview.6
https://github.com/gonglei007/GGFramework-GGNetwork.git?path=/HttpDNS#httpdns-v0.1.0-preview.3
```

Add the Transport Git URL as a direct dependency. The HttpDNS package declares its compatible
Transport version, and Unity resolves the direct Git dependency to that release.

```csharp
using var provider = new RawHttpDnsProvider(new Uri("https://dns.example.org/v1/dns/query"));
using var resolver = new HttpDnsResolver(provider);
var lookup = await resolver.ResolveAsync(original.IdnHost, cancellationToken);
Uri route = lookup.GetHttpRoute(original);
```

The example uses types from GGFramework.GGNetwork.HttpDns. Construct the provider on the
Unity main thread and dispose the resolver before its provider. The provider sends a GET
with an escaped domain query and expects ipv4 and positive ttl fields, for example
{"ipv4":["192.0.2.1"],"ttl":60}. Invalid responses, no records and transport errors yield
an empty answer. The provider accepts HTTPS and loopback HTTP, and disables redirects.

TTL starts when a valid answer arrives and uses a monotonic clock. A cache hit makes no
request. At expiry the next lookup refreshes the record. Same-host lookups share one
provider request. Cancelling a caller stops its wait. Disposing the resolver cancels all
waiters, clears its cache and discards late provider results.

GetHttpRoute keeps the original route on failure and also keeps the HTTPS authority.
For plain HTTP with a matching host it replaces the host component while preserving
the URI path, query and port. The resolver does not send or retry business requests.
HTTPS IP routing requires a transport that can preserve the TLS server name and
original HTTP authority while dialing a separate address.

The full GGNetwork project retains HTTPDNSSystem, the Chengyu host configuration and
its callbacks. The legacy host-only configuration retains its original HTTP scheme.
ParseHosts uses shared single-host lookups and returns the usable results. The old
periodic timer is replaced by lookup-driven expiry. Existing GET/POST wrappers consume
cached routes. Use ParseHost, ParseHosts or TranslateURL to resolve a missing or expired record.

The package shares its runtime source with the full project. Use the exported package
in consumers that do not already compile the full GGNetwork source.

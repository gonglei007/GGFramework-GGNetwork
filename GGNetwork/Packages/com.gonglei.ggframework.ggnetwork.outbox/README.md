# GGNetwork Outbox

Optional, transport-independent FIFO for idempotent reports. Create one instance per account
and service. Supply immutable records with stable IDs, a clock unit shared by timestamp and
maxAge, and a synchronous durable snapshot writer that throws on conflict or I/O failure.

Install with `https://github.com/gonglei007/GGFramework-GGNetwork.git?path=/GGNetwork/Packages/com.gonglei.ggframework.ggnetwork.outbox#outbox-v0.1.0-preview.2`.

## Migrating from preview.1

- `TryEnqueue` returns `Added`, `Duplicate` or `Full`. Apply backpressure and retain the incoming item on Full.
  The existing `Enqueue` still returns false for duplicates and now throws InvalidOperationException on overflow.
  Opening an oversized snapshot throws ArgumentException after ID deduplication. Migrate it or increase capacity.
- Only call `EnqueueDroppingOldest(item, out evicted)` on a separate, disposable telemetry queue.
  False means duplicate. A successful insertion reports the displaced record or null. Record any loss.
- A failed save leaves the head and RetryAt unchanged. Replacing or expiring the head resets the delay.
  Removing only the tail preserves it. Never re-enter the queue from a persistence callback.
- GGData can implement the snapshot callback in the host. There is no package dependency.
  The host owns acknowledgement, retention policy and idempotency. Do not mix orders or rewards
  with disposable telemetry. Do not prune unacknowledged critical operations by age.

Prune expires old items. Resolve accepts the exact sent head object, never a later replacement. Terminal
responses remove the head only after a successful durable write. For other responses the
caller supplies an absolute retry time, checks RetryAt and controls cancellation. Responses
must be classified by the host. This is not an automatic payment retry mechanism.

Use one writer and one in-flight request. A crash before acknowledgement can resend the same
ID. Deduplicate at the server. The Edit Mode suite covers failed writes, retries, stale
acknowledgements, duplicate enqueue, expiry and capacity.

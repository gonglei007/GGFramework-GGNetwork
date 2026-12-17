# GGNetwork Outbox

Optional, transport-independent FIFO for idempotent reports. Create one instance per account
and service. Supply immutable records with stable IDs, a clock unit shared by timestamp and
maxAge, and a synchronous durable snapshot writer that throws on conflict or I/O failure.

Enqueue deduplicates pending IDs and drops the oldest on capacity overflow. Prune expires
old items. Resolve accepts the exact sent head object, never a later replacement. Terminal
responses remove the head only after a successful durable write. For other responses the
caller supplies an absolute retry time, checks RetryAt and controls cancellation. Responses
must be classified by the host. This is not an automatic payment retry mechanism.

Use one writer and one in-flight request. A crash before acknowledgement can resend the same
ID. Deduplicate at the server. The Edit Mode suite covers failed writes, retries, stale
acknowledgements, duplicate enqueue, expiry and capacity.

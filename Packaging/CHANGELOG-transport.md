# GGNetwork Transport changelog

## Unreleased

- Recover completed raw requests on the Unity main thread if completion notification is missed. No resend or timeout change.

- Document the standalone package boundary and migration from preview.5.
- Keep the existing assembly and script identifiers. Distribution terms and the release support matrix are pending.

## 0.1.0-preview.6

- Add `RangeTransport.ReceiveAsync` and `TransferFailure` for bounded, cancellable transfers with explicit range handling.
- Preserve the raw HTTP and whole-file download entry points from preview.5.
- Before reverting to preview.5, also revert any consumer that references the new types, including GGHotUpdate.

# Local audit inbox

Start the stack with `./development/aspire-prototype/run`, then open **audit-inbox** in Aspire or visit <http://localhost:5088>.

The inbox consumes the selected target's `audit-queue` in Floci. It saves messages and decoded audit records to SQLite before deleting messages from SQS. It does not call the production audit service. The application's existing History screens still use that service; use this page to inspect local publishing.

## Inspect a change

1. Create or edit a record in the local frontend.
2. Open the inbox and narrow the list. For coordinates, pick entity `Location` and field `Latitude` or `Longitude`. The entity, action, and field pickers list the values that have been captured, with counts.
3. Read the **Change** column: the part of the value that changed is highlighted. Click a row to open the side panel with the full details, decoded JSON, exact SQS body, message ID, receipt time, and transport attributes. **Show history** filters to every captured change for that record.

Filters apply as you type, and the URL keeps the filters and sort order, so reloading or sharing the link restores the view. Click an entity, ID, action, field, or user in a row to filter by it. Click a column header to sort by it. Sorting runs on the server, so "Load older records" continues in the same order. You can drag headers to reorder columns and drag their edges to resize them (double-click an edge to reset). **Columns** shows or hides columns. Layout and density are saved in the browser. **Export CSV** downloads the rows currently loaded.

Keyboard: `/` focuses search, `j`/`k` or the arrow keys move between records, `p` pauses updates, and `Esc` closes the panel.

The page refreshes every three seconds, and new rows are briefly highlighted. Pause updates to keep rows still. Loading older records pauses updates automatically; resuming returns to the newest captures. By default rows are ordered by capture ID, so late-arriving events remain visible. Time filters use the event timestamp. The custom range accepts local time.

Entity, ID, action, and field filters match exactly, ignoring case. User and search filters match substrings. Values are extracted from the shared audit formatter's text only when the delimiter is unambiguous. `null` is a published value; `—` means a before/after value could not be extracted. Details and JSON remain available in either case.

The consumer accepts single `AuditLogMessage` payloads, `BatchedAuditLogMessages`, and gzip/base64 `CompressedAuditLogBatch` payloads. Undecodable messages are saved with an error row and acknowledged after persistence, so one bad message cannot block the inbox. Use **Decode errors only** to find them.

## Local publishing

EMSmartCommon normally skips audit publishing in `Development`. In Floci mode the AppHost sets both `LocalDevelopment:Enabled` and `LocalDevelopment:PublishAuditLogs`. The E2 audit-service registration supplies a dedicated environment object to that service to bypass its Development-only suppression. The real host environment stays `Development`; the shared audit generation and queue publishing code still run.

This opt-in applies to the API and workers that use `AddAuditLogServices`. Ordinary Development runs keep their existing behavior. Real AWS mode does not register the inbox or enable this opt-in. The inbox itself only accepts HTTP loopback queue URLs on Floci's port 4566.

## Storage and lifecycle

SQLite files live in `~/.cache/emsmart-local/audit-inbox/`. The SHA-256 hash of the full queue URL names each database, separating selected targets and retaining history when switching worktrees. Override `AuditInbox:DataDirectory` for an isolated manual run. Files are outside the checkout and application database.

SQS message IDs deduplicate redelivery within a queue. A transaction stores the raw message and all decoded rows together; a storage failure leaves the message unacknowledged. A delete failure retries without adding duplicate rows. Unknown payloads retain their original body and attributes.

**Listening** means the last poll succeeded. **Retrying** includes the current consumer failure. The HTTP health endpoint reports that the viewer is available; check the consumer status separately for queue connectivity.

The inbox is the local consumer, not a passive queue browser. Only run one consumer for a selected audit queue. Retention is manual for now: stop the inbox before removing that queue's `.sqlite`, `.sqlite-wal`, and `.sqlite-shm` files. Removing captured history does not restore acknowledged SQS messages.

## Checks

The inbox uses the same .NET 10 SDK as the AppHost. From `development/audit-inbox`:

```sh
dotnet build
dotnet test ../audit-inbox.tests/AuditInbox.Tests.csproj
```

From the `EMSmart2.0` backend checkout root, verify the local publishing opt-in:

```sh
dotnet test tests/Infrastructure.UnitTests/Infrastructure.UnitTests.csproj --filter FullyQualifiedName~LocalAuditPublishingTests
```

# Order notifications (transactional outbox)

When a checkout payment is confirmed, the API publishes an `order.checkout-succeeded.v1`
message to the Azure Service Bus queue `order-notifications`. A separate app consumes it
and sends the confirmation email.

## How it works

1. `StripeWebhookProcessor` marks the order Paid and, **in the same database transaction**,
   inserts a row into `OutboxMessages` (`OutboxWriter`). Either both commit or neither does,
   so a paid order can't lose its notification. Nothing in the webhook calls Service Bus.
2. `OutboxDispatcher` (a background service, only registered when `Messaging:Enabled` is true)
   polls every few seconds. `OutboxProcessor` claims due rows with a single
   `UPDATE … OUTPUT` (`READPAST`), so several App Service instances never claim the same row.
   The claim pushes `NextAttemptAtUtc` forward as a lease and increments `AttemptCount`.
3. Sent → `ProcessedAtUtc` is set. Failed → `LastError` is recorded and the row is retried
   with exponential backoff (10s, 20s, 40s… capped at 10 min).
4. After `MaxAttempts` (default 15, about 1.5 h of retries) the row stays unprocessed and
   an error is logged. See "Replaying stuck messages" below.
5. Processed rows are deleted after `RetentionDays` (default 7), because the payload
   contains customer personal data.

`DeduplicationKey` is unique (`order-checkout-succeeded:{orderId}`), so an order can never
record two checkout-succeeded messages, even if the webhook is delivered many times.

## Consumer contract

- **Delivery is at-least-once.** A message can be sent and the API can then fail before
  recording it, so it gets sent again. The namespace is on the Basic tier, which has no
  broker-side duplicate detection. **The consumer must dedupe on `MessageId`** (stable across
  resends) before sending an email, e.g. with a unique `ProcessedMessages(MessageId)` row
  written in the same transaction as its own "email queued" record.
- Ordering is not guaranteed. Today that doesn't matter (one message type per order).
- `Subject` and the `MessageType` application property carry the message type. Body is JSON
  (camelCase); see `src/ProductsApi/Messaging/Contracts/OrderCheckoutSucceeded.cs`.
- `orderId` is the order's public id, the same one the API exposes.
- Breaking changes ship as a new type (`…v2`), published next to v1 until the consumer
  has moved over.

## Configuration

| Setting | Default | Notes |
|---|---|---|
| `Messaging:Enabled` | `false` | When false, rows are still recorded and are sent once enabled. |
| `Messaging:FullyQualifiedNamespace` | | `<ns>.servicebus.windows.net`. Uses `DefaultAzureCredential`; give the App Service managed identity the **Azure Service Bus Data Sender** role on the queue. |
| `Messaging:ConnectionString` | | Local development only; takes precedence over the namespace. |
| `Messaging:QueueName` | `order-notifications` | |
| `Messaging:PollingIntervalSeconds` | `5` | |
| `Messaging:BatchSize` | `20` | |
| `Messaging:MaxAttempts` | `15` | |
| `Messaging:LeaseSeconds` | `120` | Must exceed a full send including SDK retries (about 1 min). |
| `Messaging:RetentionDays` | `7` | |

## Operations

Pending backlog and its age:

```sql
SELECT COUNT(*) AS Pending, MIN(CreatedAtUtc) AS Oldest
FROM OutboxMessages WHERE ProcessedAtUtc IS NULL;
```

Stuck messages (gave up retrying):

```sql
SELECT MessageId, Type, AttemptCount, LastError, CreatedAtUtc
FROM OutboxMessages
WHERE ProcessedAtUtc IS NULL AND AttemptCount >= 15;  -- Messaging:MaxAttempts
```

Replaying stuck messages after fixing the cause:

```sql
UPDATE OutboxMessages
SET AttemptCount = 0, NextAttemptAtUtc = SYSUTCDATETIME()
WHERE ProcessedAtUtc IS NULL AND AttemptCount >= 15;
```

# External Worker Pattern

Flowable orchestrates the process. The BFF stays in full control of its own data.

```mermaid
sequenceDiagram
    participant FL as Flowable Work
    participant EW as Fruit API\n(External Worker)
    participant DB as BFF Database

    FL->>EW: job ready on topic "attempt-claim"
    EW->>DB: check stock, deduct ingredients
    EW->>FL: done — claimSucceeded=true
    FL->>FL: advance case to next step
```

For these topics, Flowable never calls the BFF directly — there are no inbound webhooks, no
firewall rules, no credentials stored in Flowable. The BFF fetches work when it is ready, runs
its own logic against its own database, and reports back. Flowable handles retries if anything
goes wrong.

(The one deliberate exception is `notify-order-ready`, which was moved to a synchronous
**Service Registry** task instead — Flowable calls the BFF directly for that one step, precisely
to contrast the two integration patterns. See [testability.md](testability.md) and
[DEMO-TRACE.md](../DEMO-TRACE.md) step 6.)

## Topics

| Topic | What the BFF does |
|---|---|
| `attempt-claim` | Atomically checks and deducts stock; returns success or missing ingredients |
| `notify-ingredient-ready` | Replenishes stock after a refill is fulfilled |
| `send-order-confirmation` | Sends confirmation email to customer |

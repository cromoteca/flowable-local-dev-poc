# Demo Trace

A step-by-step script for walking someone through the Juice Bar POC live. Each step says what
to click/type, and what to point out while you do it. Deeper background lives in the linked
docs — this file is the trace, not the explanation.

## Before you start

```bash
./start.sh
```

Brings up Docker Compose (Keycloak, Postgres ×2, Elasticsearch, Flowable Work, Flowable Design,
Fruit API) and the Angular dev server. See [README.md](../README.md) for URLs and the full user
table. Passwords are all `test`.

Open four browser profiles/windows ahead of time (or use separate private windows) so you can
switch users without logging out each time:

| Window | User | Purpose |
|---|---|---|
| A | `customer1` | Customer app (Angular `/menu`, `/checkout`, `/my-orders`) |
| B | `barista1` | Staff app (Angular `/barista`) |
| C | `stockroom1` | Staff app (Angular `/stockroom`) |
| D | `admin` | Flowable Work (`localhost:8080`) — narrate the engine's-eye view |

Optional pre-step: as manager (via the BFF, or `PUT /api/stock/{fruitId}`), set **Mango** stock
to `0` before the demo if you want the ingredient-refill branch to trigger on the first order
(Tropical Sunshine needs 2 Mango). Leave it stocked if you want the happy path only.

---

## 1. Customer places an order

**Window A** (`customer1`) → `/menu` → add "Tropical Sunshine" → checkout → place order.

**Point out:**
- The customer never touches Flowable directly — only the Fruit API, which acts as a BFF for
  the customer views (`POST /api/orders`). This is the deliberate architecture split:
  [docs/diagrams/architecture.md](diagrams/architecture.md).
- The order confirmation notification fires immediately, via an **External Worker** — a C#
  method the Fruit API process itself is running, polling Flowable's external-task queue.
  No custom Flowable-side code involved.

## 2. Show the case running (engine's-eye view)

**Window D** (`admin`, Flowable Work) → find the new `juiceBarOrder` case instance.

**Point out:**
- The case instance's **name** is already meaningful — `Order #123 - Chris Customer` — not a
  raw UUID. This is `flowable:caseInstanceName` evaluated at case start.
- Milestones so far: *Order Placed*. Nothing else has happened yet.

## 3. Barista sees the order — before claiming anything

**Window B** (`barista1`) → `/barista`.

**Point out:**
- The pending "Accept Order" card shows a plain **"New order — accept to see details"** label,
  not the customer name or items yet. That's deliberate, not a bug: Flowable only grants
  case-variable reads to users already *involved* in a case, and a mere task *candidate* isn't
  involved until they claim something. Good moment to mention the one avenue tried and reverted:
  declaring `barista` a case-level participant group *does* unlock that read, but Flowable's
  default security policy also hands participants claim and variable-write rights well beyond
  read-only — silently breaking the cross-role boundaries the test suite checks. Fixing that
  properly needs a custom security policy, judged not worth it for this POC. See
  [auth.md](diagrams/auth.md) for the full detail.

Click **Accept Order**.

**Point out:**
- Under the hood: claim the CMMN task first, *then* write the `assignedBarista` case variable,
  *then* complete the task. That ordering matters — Flowable rejects a case-variable write from
  someone not yet involved in the case, which is exactly what "claim first" establishes. This was
  the original "baristas get 403 accepting orders" bug.

## 4. Ingredient claim — automatic

Nothing to click — the `attempt-claim` external worker picks up the subprocess task within a
few seconds and deducts stock automatically.

**Point out:**
- If stock is sufficient: the order moves straight to "My In-Preparation Orders" in Window B.
- If Mango was pre-emptied: the order lands in "Waiting for Stock" instead — go to step 5.
  Otherwise skip to step 6.

## 5. Ingredient refill branch (optional)

**Window B**: click **Request Refills** on the "Waiting for Stock" card.

**Window C** (`stockroom1`) → `/stockroom` → the refill request appears (fruit name, order,
requested-by) → click **Ingredient Delivered ✓**.

**Point out:**
- Stockroom claiming this task is a **BPMN** human task (`humanTask_provideIngredient`, in
  `ingredientRefill.bpmn`), not CMMN — different engine, same Angular pattern.
- The `notify-ingredient-ready` external worker replenishes stock by a full crate (+10) once
  stockroom completes the task.

**Window B**: click **Retry ↺** on the same card. The claim re-runs and (with stock replenished)
the order moves to "My In-Preparation Orders".

## 6. Mark the order ready

**Window B**: click **Mark as Ready ✓**.

**Point out:**
- This single click completes `humanTask_prepareOrder`, which is *itself* the entry sentry for
  the `Ready` milestone — no separate "mark ready" trigger needed.
- Immediately after, the **Notify Order Ready** step fires — a synchronous **Service Registry**
  REST call from the BPMN process straight to the Fruit API (`POST /orders/{id}/ready-notification`),
  not an external worker. Good moment to contrast the two integration patterns:
  - External Worker = async, pull-based, business logic lives in .NET.
  - Service Registry task = sync, in-line REST call, config lives in the model.

## 7. Customer collects the order

**Window A** → `/my-orders` (reload if needed) → status shows **"Ready for pickup! 🎉"** →
click **I collected my order ✓**.

**Point out:**
- This is the one case-completion action a customer *does* trigger, and it goes through the BFF
  (`POST /api/orders/{id}/complete`), which in turn completes the `uel_collected` User Event
  Listener in Flowable — the one remaining UEL in the model, deliberately kept because it's
  customer-initiated, unlike the two that got redesigned into human tasks (see below).
- Status flips to **Completed**; `milestone_completed` closes the case.

## 8. Manager oversight (optional, quick)

**Window D**, or a fifth window as `manager1` at `localhost:8080` directly (not through Angular —
managers have no custom Angular view; they use Flowable Work itself).

**Point out:**
- Managers see cases the same way `admin` does in this demo — Flowable Work's own admin-facing
  views, not a role-scoped "oversight" identity link. CMMN does have a real `watcher-groups`
  concept for exactly this (read-only, no claim/complete rights) — it was tried here and
  deliberately reverted alongside `participant-groups` (see [auth.md](diagrams/auth.md)), since
  Flowable's default security policy doesn't actually keep watchers/participants scoped to
  read-only. Worth mentioning as a "this exists in the spec, wasn't worth the extra
  configuration for a POC" aside if asked.

---

## Testability — run both suites live

### xUnit (`fruit-api.Tests`) — engine-level, real per-role tokens

```bash
cd fruit-api.Tests && dotnet test
```

**Point out while it runs:**
- No admin bypass anywhere — every test authenticates as a real Keycloak user in the relevant
  role (`barista1`, `stockroom1`, etc.) via the resource-owner password grant, same as the
  Angular app would.
- `AuthorizationTests.cs` is the one to open: it asserts actual 403s for cross-role actions
  (stockroom trying to claim a barista task), and documents one still-open upstream gap
  (`ClaimProvideIngredientTask_AsBarista_UnexpectedlySucceeds_KnownGap`) rather than hiding it.
- See [docs/diagrams/testability.md](diagrams/testability.md) for why this is possible at all —
  the External Worker pattern means business logic lives in the test project itself, with
  Flowable as a dependency rather than an environment you have to fight.

### Playwright (`ui-tests`) — real browser, real login, all three roles

```bash
cd angular-app && ng serve &
cd ui-tests && npx playwright test
```

**Point out:**
- `helpers.ts`'s `loginAs()` drives the actual Keycloak login page — no mocked auth.
- One test, three separate browser contexts (customer / barista / stockroom), one order,
  forced through the refill branch, start to finish.
- This suite is what caught a real regression live — a good story if asked "did this actually
  find anything real": yes. A `participant-groups` fix (see [auth.md](diagrams/auth.md)) solved
  a read-access gap but silently reopened two cross-role authorization boundaries; the full
  suite going red on the very next run is what caught it, and it was reverted as a result.

---

## Reference appendix

### Architecture

- [docs/diagrams/architecture.md](diagrams/architecture.md) — the customer/staff split, and why
  it's the whole point of the demo.
- [README.md](../README.md) — data-ownership table (BFF owns domain facts, Flowable owns
  lifecycle state), user/group table, service URLs.

### Auth

- Single Keycloak realm (`keycloak/realm.json`), one token validated by both the Fruit API/BFF
  (ASP.NET JWT middleware) and Flowable (OAuth2 resource server) — see the README's auth column.
- Customers are Keycloak users but never Flowable principals — they never get a Flowable
  identity, only the BFF mediates for them via a least-privilege service account.
- Staff are both Keycloak *and* Flowable principals — they hit Flowable Work directly with
  their own token.
- `admin` is a separate, Flowable-native backdoor account (not from Keycloak) with full rights
  everywhere — useful for the engine's-eye-view narration in step 2/8, but never used by any
  test or by real staff/customer flows.

### Known upstream Flowable quirks (worth having ready if asked "is this all clean?")

- `process-api`'s claim endpoint doesn't enforce `candidateGroups` for BPMN tasks the way
  `cmmn-api` does for CMMN tasks — documented as a known gap in `AuthorizationTests.cs`, not
  worked around.
- A user-event-listener's REST trigger endpoint is hard-gated to `flowableAdministrator`, with
  no candidate-group carve-out — this is *why* two UELs (order-ready, ingredient-needed) were
  redesigned into human tasks / a service-registry task instead of worked around.

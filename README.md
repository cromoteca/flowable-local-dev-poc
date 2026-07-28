# Juice Bar — Flowable Integration POC

A Spring Boot + Docker Compose project demonstrating how a .NET backend-for-frontend
(BFF) and an Angular SPA can integrate with Flowable Work using multiple distinct
patterns in a single application.

## What it demonstrates

The **Juice Bar** scenario gives us real entities and human workflows:
customers place smoothie orders, baristas accept and prepare them, stockroom staff
fulfil ingredient refills when something runs out.

The architecture deliberately splits the integration in two. The Fruit API is a BFF for
the customer-facing Angular views specifically — not a general-purpose public API — which
is why it mediates for customers but is never used by staff:

| Who | Frontend calls | Auth |
|---|---|---|
| **Customer** | Fruit API/BFF (`/api/orders`, `/api/recipes`) | Keycloak token validated by ASP.NET Core JWT middleware |
| **Staff** (barista, stockroom) | Flowable REST API directly | Keycloak token validated by Flowable |
| **Manager** | Flowable Work UI + Fruit API/BFF | Same Keycloak token accepted by both |

### Data ownership

Each system owns a distinct category of data, with no overlap:

| Data | Owner | Examples |
|---|---|---|
| Domain facts | BFF database | Fruit catalog, recipes, order identity, refill identity |
| Lifecycle state | Flowable | Order status, task assignments, milestone progression |

The BFF's database holds only immutable records created at the moment something happens
(`Order` rows, `OrderItem` rows, `RefillRequest` rows). It has no status columns.
Flowable holds only operational state — who must act next, what has happened in the
case, what stage the order is at. Neither system duplicates the other's data.

The rule of thumb: if the data describes *what happened in a case*, it belongs in
Flowable. If it describes *what exists in the business domain*, it belongs in the BFF.

Integration techniques used: BFF → Flowable REST (start case), External Worker (pull),
User Event Listener (angular-triggered sentry), Angular → Flowable direct (staff tasks).

## Services

Build the Flowable JARs, start Docker Compose, and launch the Angular dev server:

```bash
./start.sh
```

Every app authenticates through Keycloak (single sign-on across Work, Design, and the
Fruit API).

| Service | URL | Login |
|---|---|---|
| Flowable Work | http://localhost:8080/ | Keycloak: admin / test |
| Flowable Design | http://localhost:8888/ | Keycloak: admin / test |
| Keycloak admin | http://localhost:8180/ | admin / test |
| Fruit API (Swagger) | http://localhost:8090/swagger | Bearer token required |
| Angular app | http://localhost:4200/ | Keycloak login |

## Users

All users authenticate via Keycloak. Two per group for easy manual switching. All passwords `test`.

| Username | Group | Role |
|---|---|---|
| `customer1`, `customer2` | `customer` | Places orders, tracks own orders via Fruit API |
| `barista1`, `barista2` | `barista` | Accepts and prepares orders, requests ingredient refills |
| `stockroom1`, `stockroom2` | `stockroom` | Fulfils ingredient refill requests |
| `manager1`, `manager2` | `manager` | Back-office oversight via Flowable Work; manages stock levels via Fruit API |

Users and groups are loaded from [`keycloak/realm.json`](keycloak/realm.json) at first Keycloak start.

## Build

Fruit API (must re-run after source changes):

```bash
dotnet publish fruit-api/FruitApi.csproj -c Release -o fruit-api/publish
```

## Integration tests

Live xUnit tests that drive the full order lifecycle against a running stack.

```bash
# Stack must be up first (see above)
cd fruit-api.Tests
dotnet test
```

The `FlowableDeploymentFixture` deploys the latest `juiceBarOrder.cmmn` and
`ingredientRefill.bpmn` to Flowable Work DEV before the suite runs.

Tests simulate the split architecture: customer actions go through the Fruit API
with a Keycloak token; staff actions are performed directly against Flowable via
`FlowableTestClient` (as admin, same as Angular would do with a staff token).

## UI tests

Playwright tests that drive the real Angular app in a browser — customer, barista and
stockroom each sign in through the real Keycloak login page and complete their part of
one order's lifecycle (including a forced ingredient shortage, to exercise the refill UI).

```bash
# Stack must be up first (see above), plus the Angular dev server:
cd angular-app && ng serve &
cd ui-tests
npm install && npx playwright install chromium
npm test
```

## To do

- [ ] **Manager dashboards** — use Flowable Work's built-in dashboard feature (Enterprise)
  rather than a custom Angular view. Out-of-the-box components cover order counts by
  milestone, task completion times, and barista workload. SLA tracking on the acceptance
  and preparation tasks (Flowable 3.15+) is particularly useful. Custom components can be
  authored in Flowable Design with Elasticsearch query models for anything beyond the
  defaults. See [docs/dashboard-enrichment.md](docs/dashboard-enrichment.md) for how to
  make Fruit API data (recipe names, etc.) available to dashboards.
- [ ] **Receipt PDF generation** — customers must be able to download a receipt. Generate
  server-side in the Fruit API using [QuestPDF](https://www.questpdf.com/) (fluent C# API,
  no binary templates) rather than Flowable's Aspose/Word template approach. Attach the
  result to the Flowable case via the Content REST API — the external worker variable
  protocol is JSON-only and cannot carry binary data. An HTML + `@page` CSS approach would
  be more designer-friendly but QuestPDF is sufficient for the demo.
- [ ] **`flowable-external-enricher-starter`** — see [docs/dashboard-enrichment.md](docs/dashboard-enrichment.md).

# Dashboard enrichment — indexing external data into Flowable

This document describes how to make Fruit API catalog data (recipe names, categories,
etc.) available in Flowable Work dashboards without duplicating it in Flowable's
relational database.

> **Prerequisite:** dashboards are only visible to users whose user definition includes
> the `dashboards` feature. Managers also need the `tenantDataInQueries` authority to see
> all orders rather than only cases they personally started. Both are set in
> `flowable-work/src/main/resources/com/flowable/users/custom/admin.user.json` and wired
> to the `manager` Keycloak group via a `USER_DEFINITION_KEY_manager` realm role.

## The problem

Flowable Work dashboards query Flowable's own Elasticsearch index. That index contains
case variables, task data, milestones, and identity links — but nothing from the Fruit
API's (BFF's) database. A manager dashboard showing "orders per recipe" has no way to
display recipe names unless those names appear somewhere in the case index.

## Option A — `ctx_` case variables (simpler)

When a case starts, the Fruit API passes a read-only snapshot of relevant business
context as case variables. These become part of the case document in Elasticsearch and
are queryable in dashboards.

```csharp
// In OrdersController.PostAsync, when starting the case:
var caseVariables = new Dictionary<string, object>
{
    ["orderId"]        = order.Id,          // operational
    ["customerEmail"]  = customerEmail,     // operational (used by BFF logic)
    ["ctx_recipeName"] = recipe.Name,       // context snapshot — dashboard only
};
```

**Naming convention:**

| Prefix | Purpose | Example |
|---|---|---|
| *(none)* | Operational — read by the engine, task expressions, or workers | `orderId`, `assignedBarista` |
| `ctx_` | Context snapshot — set at case start, never modified, queryable in dashboards | `ctx_recipeName`, `ctx_customerEmail` |

`ctx_` variables are visible in Flowable Inspect alongside operational ones, but their
naming signals they are read-only context. The CMMN model never references them in
expressions.

**Snapshot semantics.** This is not duplication — it is an intentional snapshot, the
same principle as storing the price on an order line rather than a foreign key to the
current price. A recipe rename does not affect historical cases, and should not. If you
need the current recipe name for a `GET /api/orders` response, read it from the BFF's DB.
Flowable holds only what was true at the moment the case started.

**Limitation.** The snapshot is only as fresh as the moment the case started. A reindex
(e.g. after a Flowable upgrade) does not re-query the BFF — it re-reads from Flowable's
relational DB, which contains the original values. So the snapshot is durable but frozen.

## Option B — `IndexedDataEnhancer` (cleaner, no relational DB footprint)

Flowable provides a Java hook (`IndexedDataEnhancerAdapter`) that fires every time a
case document is written to Elasticsearch. Inside this hook, an implementation can call
any external REST API, inject extra top-level fields into the ES document, and those
fields become queryable in dashboards — without any data stored in Flowable's relational
database and without the Fruit API pushing context variables at case start.

```
case indexed → IndexedDataEnhancerAdapter.enhanceHistoricCaseInstanceReindexData()
  → HTTP call to Fruit API: GET /api/orders/{orderId}/recipe-summary
  → data.put("ext_recipeName", recipe.getName())     // ES top-level field only
  → data.put("ext_recipeCategory", recipe.getCategory())
  → dashboard queries can now aggregate on ext_recipeName
```

Fields use the `ext_` prefix ("external enrichment") to distinguish them from both
operational case variables and `ctx_` snapshots. They have no relational DB counterpart.

**Compared to `ctx_` variables:**

| | `ctx_` variables | `IndexedDataEnhancer` (`ext_` fields) |
|---|---|---|
| In Flowable relational DB | Yes (ACT_HI_VARINST rows) | No |
| Set by Fruit API at case start | Yes | No |
| In Elasticsearch | Yes (as variable entries) | Yes (as top-level fields) |
| Queryable in dashboards | Yes | Yes |
| Updated on reindex | No (frozen at case start) | Yes (re-queries the BFF) |
| Requires Java in Flowable Work | No | Yes |

**Implementation sketch:**

1. Add a mapping extension JSON to Flowable Work's classpath
   (`com/flowable/indexing/mapping-extension/custom/juicebar-extension.json`):

   ```json
   {
     "key": "juicebar-case-extension",
     "extends": "case-instances",
     "version": 1,
     "properties": {
       "ext_recipeName":     { "type": "keyword" },
       "ext_recipeCategory": { "type": "keyword" }
     }
   }
   ```

2. Implement an `IndexedDataEnhancerAdapter` Spring bean:

   ```java
   @Component
   public class JuiceBarCaseEnhancer extends IndexedDataEnhancerAdapter {

       private final FruitApiClient fruitApi;

       @Override
       public void enhanceHistoricCaseInstanceReindexData(
               HistoricCaseInstance instance, ObjectNode data,
               IndexingManagerHelper helper) {

           if (!"juiceBarOrder".equals(instance.getCaseDefinitionKey())) return;
           String orderId = extractVariable(data, "orderId");
           if (orderId == null) return;

           Recipe recipe = fruitApi.getRecipeForOrder(orderId);
           if (recipe != null) {
               data.put("ext_recipeName", recipe.getName());
               data.put("ext_recipeCategory", recipe.getCategory());
           }
       }
   }
   ```

3. Dashboard components built in Flowable Design use a query model that aggregates
   on `ext_recipeName` — no other changes needed.

**Reusability.** This can be packaged as a `flowable-external-enricher-spring-boot-starter`
with configurable case definition keys, lookup variable names, REST endpoints, and field
mappings. Any Flowable Work deployment drops the jar on the classpath and adds
`application.properties` entries — no Java code in the consuming project.

**Production consideration.** The enhancer is called synchronously at index time. HTTP
calls to the Fruit API add latency to every case indexing operation. In production,
add a short-lived in-process cache (e.g. Caffeine with a 60-second TTL) keyed on
`orderId` to avoid per-reindex fan-out.

## Which to use

Neither option is currently implemented. Both are alternative future enhancements,
applicable once manager dashboards need catalog data from the Fruit API.

Option A (`ctx_` variables) requires no Java and is the simpler starting point.
Option B (`IndexedDataEnhancer`) produces a cleaner data model — no catalog data in
Flowable's relational DB at all — at the cost of a small Java component, which pays
off if packaged as a reusable starter.

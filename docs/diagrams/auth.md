# Authentication & Authorization

One identity provider, two resource servers, no bypass anywhere except one deliberate backdoor.

```mermaid
graph TD
    KC([Keycloak\nrealm: juice-bar])

    CU([Customer]) -->|login| ANGC[Angular\ncustomer views]
    ST([Staff]) -->|login| ANGS[Angular\nstaff views]

    ANGC -->|Bearer token| API[Fruit API — BFF\nASP.NET JWT middleware]
    ANGS -->|Bearer token| FW[Flowable Work\nSpring OAuth2 resource server]
    API -.->|service account\nstart case / read status| FW

    ANGC -.->|validates against| KC
    ANGS -.->|validates against| KC
    API -.->|validates against| KC
    FW -.->|validates against| KC
```

Same token, same realm, two independent resource servers each validating it against Keycloak's
JWKS on their own — no shared session, no gateway doing translation in the middle.

## Identity boundaries

| Who | Keycloak identity? | Flowable identity? | Reaches Flowable via |
|---|---|---|---|
| Customer | Yes | **No** | Never directly — only the BFF's service account acts on their behalf |
| Staff (barista, stockroom) | Yes | Yes | Their own token, direct to Flowable Work |
| Manager | Yes | Yes | Same as staff, plus Flowable Work UI directly |
| `admin` | **No** — Flowable-native only | Yes | N/A — not an external-IdP account at all |

Customers deliberately never become Flowable principals. This keeps the attack surface small (a
compromised customer token can only ever reach the BFF's least-privilege service account) and
keeps the demo's core point intact: customers are a BFF-mediated audience, staff are a
Flowable-native one. See [architecture.md](architecture.md) for why that split exists at all.

`admin` is a separate case: a Flowable-native account (not issued by Keycloak) used for tooling
and demo narration, honored by Basic auth on Work/Control and Design's own local IDM. It's a
standing bypass of every authorization rule discussed below — real staff/customer traffic and
every automated test avoid it entirely.

## Two separate authorization layers inside Flowable

These are easy to conflate — they look similar and use the same vocabulary, but they gate
completely different things.

| Layer | Question it answers | Configured via | Failure mode if missing |
|---|---|---|---|
| **Task candidacy** | Can this user *claim* this specific task? | `flowable:candidateGroups` on the task itself | Wrong person can claim a task meant for another role |
| **Case/process involvement** | Can this user *read* this case/process instance at all (variables, name, history)? | `participant-groups` / `watcher-groups` on the case plan model or process | 403 on variable reads, or a task card that can never show order details before it's claimed |

A user can satisfy the first without the second: being a *candidate* for a task (visible in
your task list) does not automatically make you *involved* in the case it belongs to. Flowable
enforces case-variable reads strictly by involvement — candidacy alone isn't enough. That's why
the barista task list's pending "Accept Order" card can't show the customer/order details before
it's claimed: it would need to read case variables, and the barista isn't involved yet.

**Tried and deliberately reverted:** adding `participant-groups="barista,stockroom"` to the case
plan model does grant that read access from case creation — but Flowable's *default* security
policy gives participants far more than read-only visibility. With it in place, a stockroom
member could claim a barista-only task, and a barista could write case variables before claiming
anything — both silently reopening authorization boundaries this project specifically tests for
(`AuthorizationTests.cs`). Fixing that properly would mean authoring a custom Flowable security
policy restricting participants to read-only — deliberately judged not worth the added complexity
for this POC. The task list's order-preview stays unavailable before claiming as a result; that's
the accepted trade-off, not an oversight.

Not everything is fixable by group configuration regardless. `process-api`'s claim endpoint does
not enforce a BPMN task's own `candidateGroups` at all (confirmed live: a barista can claim a
stockroom-only task) — that's a REST-layer validation gap in Flowable itself, unrelated to how
groups are wired. See `AuthorizationTests.cs` and [DEMO-TRACE.md](../DEMO-TRACE.md) for the
live-verified detail.

## Path to Entra ID

The architecture survives the swap unchanged — nothing above is Keycloak-specific. What changes
is entirely configuration, concentrated in a few places:

| Area | Keycloak (now) | Entra ID (target) | Nature of the change |
|---|---|---|---|
| Group/role claim | `groups` claim (protocol mapper), plain string names | **App Roles**, surfaced as a `roles` claim | Deliberate substitution — Entra's raw `groups` claim is GUIDs, not names, and would silently match nothing in `candidateGroups` if used as-is |
| Token validation | `Authority`/`ValidIssuer` pointing at the realm | Entra v2 issuer (`login.microsoftonline.com/{tenant}/v2.0`) | Config only, both fruit-api's JWT middleware and Flowable's OAuth2 resource server |
| Automated test login | `grant_type=password` (ROPC) against Keycloak directly | **Not available** — Entra blocks/discourages ROPC | Real design change: drive the actual Microsoft login page in Playwright (test accounts exempted from Conditional Access/MFA), or restructure C# tests around `client_credentials` where a specific human identity isn't the point |
| OBO / on-behalf-of | `token_exchange_obo` (RFC 8693) | `jwt_bearer_obo` (Azure AD's proprietary OBO, `requested_token_use=on_behalf_of`) | Flowable's client-registration model already supports both grant types — this is a config switch, not new capability |
| Realm bootstrap | `keycloak/realm.json`, declarative import at container start | No local equivalent — Bicep/Terraform/`az cli` against a real tenant | Different tooling, same intent (users, groups/app-roles, clients as code) |
| Admin backdoor | Flowable-native, decoupled from Keycloak already | Unchanged | Not affected by the IdP at all |

The two changes worth taking seriously rather than assuming will "just work": the ROPC removal
(it invalidates the literal mechanism every automated test in this project uses to get a
real per-role token), and making sure whoever provisions the real Entra tenant configures App
Roles deliberately rather than defaulting to raw group GUIDs. Everything else in this table is
routine reconfiguration, not a redesign.

No local tool faithfully emulates Entra for validating either of those two — its restrictions
are policy enforcement in the real service, not something a mock would reproduce. A free
Microsoft 365 Developer Program tenant is the only way to actually confirm both before relying
on them.

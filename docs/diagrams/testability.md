# Testability

Testing a Flowable process in isolation is not just difficult — it is practically impossible.
Flowable has no test runner. To drive a process from a test you need to build a C# application
first, and even then the process will call APIs, send emails, and assign tasks with real side
effects you cannot easily control.

This architecture turns that around. Business logic lives in the External Worker — a C# hosted
service in the same project as the tests. There is no bootstrapping problem: the tests already
have a natural home, and Flowable is just a dependency they interact with, not a wall they have
to climb over.

## xUnit — integration tests

The test holds both levers: it drives Flowable tasks directly via REST,
and it controls the External Worker through standard .NET dependency injection.
Side effects only happen if the test allows them.

```mermaid
graph TD
    TEST[xUnit Test]

    subgraph CTRL["Both levers under test control"]
        FL[Flowable\norchestration only]
        EW[External Worker\nbusiness logic in .NET]
    end

    SE["Side effects\nemail · notifications · stock updates"]

    TEST -->|"① complete tasks\nvia Flowable REST"| FL
    FL -->|delegate job| EW
    TEST -->|"② inject stubs\nvia .NET DI"| EW
    EW -.->|only if test allows| SE
```

## Playwright — browser tests

The same split architecture lends itself naturally to full browser-driven tests.
Playwright drives a real Angular SPA in a real browser — forms, validation, and UI
interactions are tested as users experience them.

The full application stack runs for real, including the External Worker.
Side effects are handled at the environment level: a test launch profile can swap
implementations, or lightweight fakes can be used (e.g. Mailpit for email).

```mermaid
graph TD
    PW[Playwright Test]

    subgraph ANG[Angular SPA — real browser]
        AC[customer views]
        AS[staff views]
    end

    API[Fruit API — BFF]
    FL[Flowable]
    EW[External Worker]

    PW -->|drive UI as customer| AC
    PW -->|drive UI as staff| AS
    AC -->|REST| API
    AS -->|Flowable REST API| FL
    API <-->|start case · read status| FL
    FL -->|delegate job| EW
```

## Planning the same tests on top of Entra ID

Both suites currently get a real per-role token the easy way: `grant_type=password` straight
against Keycloak (`KeycloakTokenClient`, `ui-tests/tests/helpers.ts`). Entra ID blocks that grant
by default for most accounts, so the *mechanism* for acquiring a token has to change — the tests
themselves (what they assert, which role does what) don't. See [auth.md](auth.md) for why the
architecture survives the swap otherwise.

```mermaid
graph TD
    subgraph XU["xUnit — no browser"]
        SP["Service principal per role\n(client_credentials, App Role assigned)"]
    end

    subgraph PW["Playwright — real browser"]
        SMOKE["One real-login smoke test\n(drives login.microsoftonline.com,\nCA-exempt test account)"]
        INJECT["Rest of the suite:\ntoken acquired headlessly,\ninjected into MSAL's cache\nbefore navigation"]
    end

    SP -->|Bearer token| ASSERT1[Same assertions as today]
    SMOKE -->|proves SSO redirect works end to end| PROOF[Trust]
    INJECT -->|Bearer token, still real, still validated\nby fruit-api / Flowable for real| ASSERT2[Same assertions as today]
```

**xUnit**: swap the human-user password grant for a **service principal per role** —
`test-barista-sp`, `test-stockroom-sp`, etc., each an app registration with only the matching
App Role assigned, fetching tokens via `client_credentials`. No interactive login involved, and
it exercises the exact same downstream checks (`candidateGroups`, ASP.NET `RequireRole`) since
those only look at the role claim's value, not at whether a human or a service principal was
behind it.

**Playwright**: don't try to make every test drive the interactive Microsoft login page — it's
slower and more brittle than Keycloak's simple form (multi-step, a "Stay signed in?" interstitial,
and MFA/Conditional Access unless test accounts are explicitly exempted). Keep **one** true
end-to-end test that does drive the real login UI, to prove the SSO redirect actually works.
For the rest, acquire a token headlessly (ROPC on a CA-exempt test account, or an
on-behalf-of/device-code flow) and inject it directly into MSAL's browser cache
(`sessionStorage`/`localStorage`, depending on `cacheLocation`) before navigating — the token is
still completely real and still validated for real by fruit-api and Flowable, only the login
UI is skipped.

If ROPC turns out to be unavailable even for exempted test accounts in the target tenant, the
service-principal approach above covers the API-level suite regardless — only the Playwright
smoke test strictly needs a real interactive login path.

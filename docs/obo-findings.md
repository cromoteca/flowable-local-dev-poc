# On-Behalf-Of (OBO) Token Exchange — Findings

## Verdict

**Not usable in this project's architecture, confirmed empirically.** Not a configuration gap —
a structural mismatch between how Flowable's OBO resolver finds "the current user" and how this
project's staff Angular app authenticates against Flowable. No feature in this POC depends on it.

## What OBO actually is in Flowable 2026.1.0

A REST or MCP service task's Bearer authorization can reference an OAuth2 **client registration**
(`{"type": "oauth2Client", "value": "<registrationKey>"}`) instead of a static token. That
registration carries a grant type: `client_credentials` (a plain service account, already used
for the `ordersNotify` service task in this project), or one of two On-Behalf-Of variants:

- `token_exchange_obo` — RFC 8693 token exchange (`grant_type=urn:ietf:params:oauth:grant-type:token-exchange`,
  `subject_token=<current user's token>`). What Keycloak supports.
- `jwt_bearer_obo` — Azure AD's proprietary on-behalf-of flow (`requested_token_use=on_behalf_of`).
  What Entra ID supports instead.

Either way, the idea is the same: instead of a service task calling a downstream API as a generic
service account, it calls on behalf of whichever human is currently driving the process — the
downstream API then sees the real user's identity, not a service account's.

This was confirmed genuine and correctly understood by decompiling the actual 2026.1.0 platform
jars (`GetClientRegistrationInfoTokenCmd`, `RestServiceInvoker.resolveOAuth2ClientToken`,
`CreateClientRegistrationInfoRequest`) — the wire protocol, config schema, and grant-type
semantics described above are all read directly from bytecode, not documentation (which, at time
of writing, only shows `oauth2Client` in the MCP service example section despite the 2026.1
release notes describing it as a general service-registry capability).

## Why it doesn't fit here

"The current user" has to come from *somewhere*. Flowable's only implementation of that lookup —
`OAuth2CurrentUserAccessTokenResolver` (in `flowable-platform-autoconfigure`, wired by
`FlowableOnBehalfOfAutoConfiguration`) — resolves it from Spring Security's
`OAuth2AuthorizedClientService`, which only has an entry when the *current request* was
authenticated via Flowable Work's own browser-based OAuth2 **client** login (`authorization_code`
flow, session-backed). No second implementation exists anywhere in the platform jars for a
Bearer-token/resource-server-authenticated request.

This project's staff Angular app never uses that login flow. Staff sign in against Keycloak with
the `angular-app` client and send the resulting Bearer token straight to Flowable's REST API —
authenticated by Flowable Work's **resource server** filter chain (`JwtAuthenticationToken`), a
completely different Spring Security object from the one the resolver looks for. That's a
deliberate architectural choice (see [architecture.md](diagrams/architecture.md)), not an oversight
— but it means Flowable has no session-backed "authorized client" to hand back a token for.

## The empirical test

Rather than stop at that reasoning, it was verified live: a throwaway BPMN process (start → user
task, `candidateGroups="barista"` → service task using a `token_exchange_obo` client registration
→ end) was deployed directly to the engine, alongside a disposable client registration. `barista1`
claimed and completed the user task with a real Bearer token — exactly how the real staff app
would trigger this. Result:

```
HTTP 500
{"message":"Internal server error","exception":"No authenticated user context available for
On-Behalf-Of token exchange with registration test-obo"}
```

This confirms `resolveAssertion()` hits its null-check path (it throws a
`FlowableUnrecoverableJobException` immediately if the resolver returns null — before ever
contacting Keycloak) rather than any problem with the Keycloak-side token-exchange configuration,
which was intentionally left minimal/dummy for this test since it was never going to be reached.
Everything was torn down (test process, test service definition, test client registration) after
the result was captured — nothing left behind in the running system or the model repository.

## What would make it work

OBO would function correctly if the *triggering* request came through Flowable Work's own
browser-based login (its built-in UI, or a custom UI that authenticates the same way Flowable
Work itself does) rather than a Bearer token minted by a separate client. That's a different
architecture from this project's "staff talks to Flowable via Bearer token from a purpose-built
Angular app" — not a small tweak.

## Could Flowable extend OBO to cover this scenario?

Plausibly yes, and likely as a small, well-scoped addition rather than a redesign — worth raising
with Flowable directly, framed precisely.

Flowable already ships the right abstraction point: `CurrentUserAccessTokenResolver` (in
`flowable-platform-engine`) is a one-method interface — `resolveAccessToken(): String` — and
`FlowableOnBehalfOfAutoConfiguration` wires exactly **one** implementation behind it,
`OAuth2CurrentUserAccessTokenResolver`, which only knows how to pull a token out of
`OAuth2AuthorizedClientService` (the session-backed, client-login case). The seam for a second
strategy already exists; it's just never been filled in.

That second strategy is arguably *simpler* than the one already shipped. When a request is
authenticated via Spring Security's resource-server filter (this project's case — Bearer JWT,
`JwtAuthenticationToken`), the raw token string is already sitting in the `Authentication` object
as its credentials — no session lookup, no `OAuth2AuthorizedClientService`, no extra round-trip:
`((JwtAuthenticationToken) authentication).getToken().getTokenValue()`. Combining `oauth2Login()`
(client) and `oauth2ResourceServer()` (bearer) in one Spring Security app, and branching on which
`Authentication` subtype is present, is a well-documented, common Spring Security pattern —
Flowable wouldn't be inventing anything novel, just handling a case Spring itself already
anticipates.

Concretely, the fix would be: make the resolver check the `Authentication` type at resolution
time — `OAuth2AuthenticationToken` → existing behavior; `JwtAuthenticationToken` (or
`BearerTokenAuthentication`, for opaque tokens) → return the token value directly. Nothing about
the downstream token-exchange call changes — Keycloak/Entra don't care how Flowable obtained the
`subject_token` string, only that it's valid.

The sharpest way to raise this with Flowable: not "make OBO work for Bearer tokens" in the
abstract, but "`CurrentUserAccessTokenResolver` already supports exactly this pattern — can you
ship a resource-server-aware implementation alongside the existing OAuth2-client one?" That's a
concrete, scoped ask tied to an interface they already designed for pluggability, not a request
to rearchitect anything.

## Corroborating evidence: Flowable's own 2025.x tactical workaround

Before 2026.1.0 added native OBO support, Flowable support gave us a Groovy script to use as a
service task request handler, for the Entra/Azure OBO flow specifically:

```groovy
import jakarta.servlet.http.HttpServletRequest
import jakarta.servlet.http.HttpServletResponse
import org.springframework.http.MediaType
import org.springframework.security.core.context.SecurityContextHolder
import org.springframework.security.oauth2.client.OAuth2AuthorizeRequest
import org.springframework.web.context.request.RequestContextHolder
import org.springframework.web.context.request.ServletRequestAttributes

// This is using non-public Spring APIs and is not officially supported by the Flowable Product. This script is only
// meant as a tactical workaround until the Flowable Platform supports the Azure Entra Id OBO Flow out-of-the-box.
// This only works for calls to external systems that are executed within an HTTP request, it will fail otherwise because we
// do not have the authentication of the user.

def authorizedClientManager = authorizedClientManagerRegistrar.getAuthorizedClientManager()

def authorizeRequest = OAuth2AuthorizeRequest
        .withClientRegistrationId("azure")
        .principal(SecurityContextHolder.context.authentication)
        .build()

def authorizedClient = authorizedClientManager.authorize(authorizeRequest);

def clientReg = clientRegistrationRepository.findByRegistrationId('azure') 

flw.setOutput("accessToken0", authorizedClient.accessToken.tokenValue) //Flowable Access token

def restClient = restClientBuilder.baseUrl(clientReg.providerDetails.tokenUri).build()
def targetScope = java.lang.System.getenv("EXTERNALAPI_DELEGATED_API_SCOPE"); //'api://560afd19-008c-4884-bd45-5b2dd58274eb/api'

def formParams = [
        grant_type         : 'urn:ietf:params:oauth:grant-type:jwt-bearer',
        requested_token_use: 'on_behalf_of',
        client_id          : clientReg.clientId,
        client_secret      : clientReg.clientSecret,
        assertion          : authorizedClient.accessToken.tokenValue,
        scope              : targetScope
]

def bodyEncoded = formParams.collect { k, v ->
    "${k}=${URLEncoder.encode(v.toString(), 'UTF-8')}"
}.join('&')

def response = restClient.post()
        .contentType(MediaType.APPLICATION_FORM_URLENCODED)
        .body(bodyEncoded)
        .retrieve()
        .body(Map)

def oboToken = response?.access_token as String

flw.setOutput("accessToken", oboToken) //API User Access Token
```

This doesn't cover our scenario either — it hits the identical wall, which is useful confirmation
that the gap isn't specific to the 2026.1.0 implementation we decompiled, but inherent to how
Spring Security's `OAuth2AuthorizedClientManager` works in general.

The whole script hinges on:

```groovy
def authorizeRequest = OAuth2AuthorizeRequest
        .withClientRegistrationId("azure")
        .principal(SecurityContextHolder.context.authentication)
        .build()
def authorizedClient = authorizedClientManager.authorize(authorizeRequest)
```

`authorizedClientManager.authorize()` can only resolve an `OAuth2AuthorizedClient` for
(registration `azure`, this principal) if `SecurityContextHolder.context.authentication` is an
`OAuth2AuthenticationToken` — i.e. the request came in through Flowable Work's *own* OAuth2-client
browser login for that registration. Structurally identical to `OAuth2CurrentUserAccessTokenResolver`
in 2026.1.0 — this script does the same lookup by hand, then hand-rolls the `jwt-bearer`/
`on_behalf_of` exchange itself in the second half, because 2025.x had no built-in grant-type
support for it at all yet.

For a Bearer-JWT-authenticated request from a separate client (our staff Angular app,
`JwtAuthenticationToken` — exactly our case), `SecurityContextHolder.context.authentication` is
the wrong type, there's no cached authorized client for it, and `authorizedClient` comes back
null. Same failure as the native 2026.1.0 test above, just surfacing as a script-level NPE
instead of a clean Flowable exception.

Flowable's own comment on the script — *"This only works for calls to external systems that are
executed within an HTTP request, it will fail otherwise because we do not have the authentication
of the user"* — is describing this exact constraint, in their own words, independently of
anything found by decompiling 2026.1.0. That's good corroboration the limitation is real and
general, not a misunderstanding of one specific release's implementation — and it reinforces that
the proposed fix above (branch on `Authentication` subtype, read the token directly for the
Bearer/resource-server case) is a genuinely missing capability rather than something this script
already solves and we're just misusing.

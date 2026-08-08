# On-Behalf-Of (OBO) Token Exchange — Findings

## Verdict

**Not usable out of the box in this project's architecture — but fixable with a small custom
Spring bean, not yet implemented.** Flowable's shipped resolver only recognizes session-backed
OAuth2-client logins; this project's staff Angular app authenticates with a Bearer JWT instead,
which the shipped resolver doesn't handle. Flowable exposes a documented, `@Bean`-overridable
extension point for exactly this case, so the fix is a ~10-line class, not a redesign or a
feature request to Flowable.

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

## Why it fails out of the box

"The current user's token" has to come from somewhere. Flowable resolves it through a one-method
SPI, `CurrentUserAccessTokenResolver` (`flowable-platform-engine`):

```java
@FunctionalInterface
public interface CurrentUserAccessTokenResolver {
    String resolveAccessToken();
}
```

`FlowableOnBehalfOfAutoConfiguration` (`flowable-platform-autoconfigure`) auto-registers exactly
one implementation, `OAuth2CurrentUserAccessTokenResolver`. Decompiling its `resolveAccessToken()`
shows what it actually does:

```java
Authentication auth = SecurityContextHolder.getContext().getAuthentication();
if (!(auth instanceof OAuth2AuthenticationToken oauth2Auth)) {
    log.debug("Current authentication is {} (not OAuth2AuthenticationToken), cannot resolve current user's access token");
    return null;
}
OAuth2AuthorizedClient client = authorizedClientService.loadAuthorizedClient(
    oauth2Auth.getAuthorizedClientRegistrationId(), oauth2Auth.getName());
return client == null ? null : client.getAccessToken().getTokenValue();
```

It only recognizes `OAuth2AuthenticationToken` — the principal type Spring Security creates when
a request is authenticated via Flowable Work's own browser-based OAuth2 **client** login
(`oauth2Login()`, `authorization_code` flow, session-backed). It never inspects the raw
`Authorization` header.

This project's staff Angular app never uses that login flow. Staff sign in against Keycloak with
the `angular-app` client and send the resulting Bearer token straight to Flowable's REST API,
authenticated by Flowable Work's **resource server** filter chain — which produces a
`JwtAuthenticationToken`, a different Spring Security type entirely. That's a deliberate
architectural choice (see [architecture.md](diagrams/architecture.md)), not an oversight — but it
means the shipped resolver's `instanceof` check fails on every request from this app, every time,
and returns `null`.

Downstream, `GetClientRegistrationInfoTokenCmd.resolveAssertion()` treats a `null` resolver
result as fatal:

```java
CurrentUserAccessTokenResolver resolver = engineConfig.getCurrentUserAccessTokenResolver();
if (resolver == null) throw new FlowableUnrecoverableJobException(...);
String token = resolver.resolveAccessToken();
if (token == null) throw new FlowableUnrecoverableJobException(...);
```

This method is shared by both `jwt_bearer_obo` and `token_exchange_obo` grant-type handling — the
grant-type code itself is otherwise resolver-agnostic. There's no SSO check, no session check, no
inspection of *how* the token was obtained anywhere past this point; whatever string the resolver
returns is sent straight through as `assertion`/`subject_token`. (The Flowable docs' phrase "the
current **SSO** user's access token" describes what the *default* resolver happens to produce,
since SSO/`OAuth2AuthorizedClientService` is the only resolver shipped — it isn't a constraint the
grant type enforces.)

## The empirical test

A throwaway BPMN process (start → user task, `candidateGroups="barista"` → service task using a
`token_exchange_obo` client registration → end) was deployed directly to the engine, alongside a
disposable client registration. `barista1` claimed and completed the user task with a real Bearer
token — exactly how the real staff app would trigger this. Result:

```
HTTP 500
{"message":"Internal server error","exception":"No authenticated user context available for
On-Behalf-Of token exchange with registration test-obo"}
```

This is `resolveAssertion()` hitting its null-check path — confirming the reasoning above against
a live engine, not just decompiled code. The Keycloak-side token-exchange configuration was
intentionally left minimal/dummy for this test since it was never going to be reached. Everything
was torn down (test process, test service definition, test client registration) after the result
was captured — nothing left behind in the running system or the model repository.

## The fix: a custom resolver bean

`FlowableOnBehalfOfAutoConfiguration`'s bean is conditional:

```java
@Bean
@ConditionalOnMissingBean(CurrentUserAccessTokenResolver.class)
OAuth2CurrentUserAccessTokenResolver oauth2CurrentUserAccessTokenResolver(...)
```

Defining a `CurrentUserAccessTokenResolver` bean in `flowable-work`'s own Spring config suppresses
the default and takes over resolution entirely — confirmed both by this annotation (found by
decompiling `flowable-platform-autoconfigure-2026.1.0.jar`) and by the [Flowable
docs](https://documentation.flowable.com/latest/user/control/platform/oauth-clients/index.html#grant-types-and-on-behalf-of-obo-token-exchange),
which say outright: *"Developers can plug in a custom resolver"* (see also the [Service Registry
developer guide](https://documentation.flowable.com/latest/develop/be/service-registry#grant-types-and-on-behalf-of-obo-token-exchange),
*"To override it, define your own `CurrentUserAccessTokenResolver` bean."*). Since a Bearer JWT's
raw token string is already sitting in the `Authentication` object, no `OAuth2AuthorizedClientService`
lookup or session is needed:

```java
@Bean
CurrentUserAccessTokenResolver currentUserAccessTokenResolver() {
    return () -> {
        Authentication auth = SecurityContextHolder.getContext().getAuthentication();
        if (auth instanceof JwtAuthenticationToken jwtAuth) {
            return jwtAuth.getToken().getTokenValue();
        }
        return null; // falls through to the same unrecoverable-job path as today
    };
}
```

Nothing about the downstream token-exchange call changes — Keycloak/Entra don't care how Flowable
obtained the `subject_token`/`assertion` string, only that it's valid, and
`GetClientRegistrationInfoTokenCmd` is already resolver-agnostic as shown above.

**Not yet implemented or empirically re-tested with this bean in place.**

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

This script hits the identical wall, hand-rolled: `authorizedClientManager.authorize()` can only
resolve an `OAuth2AuthorizedClient` if `SecurityContextHolder.context.authentication` is an
`OAuth2AuthenticationToken` — i.e. the request came in through Flowable Work's own OAuth2-client
browser login. For a Bearer-JWT-authenticated request from a separate client (our staff Angular
app), that lookup returns null, same failure as the native 2026.1.0 case above, just surfacing as
a script-level NPE instead of a clean Flowable exception.

Flowable's own comment on the script — *"This only works for calls to external systems that are
executed within an HTTP request, it will fail otherwise because we do not have the authentication
of the user"* — describes this exact constraint in their own words, independently of anything
found by decompiling 2026.1.0. Good confirmation the limitation is real and general, not specific
to one release's implementation — and that Spring's own `OAuth2AuthorizedClientManager` has never
supported resource-server-authenticated principals; a custom resolver bean sidesteps it entirely
rather than working around it.

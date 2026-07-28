# Main Architecture

Each system does what it is best at. No duplication, no overlap.

```mermaid
graph TD
    CU([Customer])
    ST([Staff\nbarista · stockroom])
    MG([Manager])

    subgraph ANG[Angular SPA]
        AC[customer views]
        AS[staff views]
    end

    subgraph API[Fruit API — BFF for the customer views]
        APIC[orders · recipes · stock]
        DB[(database)]
    end

    FW[Flowable Work\ntasks · milestones · history]
    KC([Keycloak\nsingle auth])

    CU --> AC
    ST --> AS
    MG --> AS
    MG -->|dashboards & oversight| FW

    AC -->|place order\ntrack status| API
    AS -->|Flowable REST API| FW

    API <-->|start case\nread status| FW
    API -.->|validates token| KC
    FW -.->|validates token| KC
```

**Customer** views talk only to the Fruit API — a BFF built specifically for them, not a
general-purpose public API.
**Staff** views talk only to Flowable Work.
**Managers** use the staff views and can also access Flowable Work directly.
**Auth** is shared: the same Keycloak token works for both systems.

## Compared to the current approach

The current architecture already calls external REST APIs from Flowable — the direction of travel
is right. But wiring up a single endpoint requires touching every layer of Flowable's configuration
manually, with no type or name checking at any step.

```mermaid
graph LR
    subgraph NOW["Current: Flowable calls your API"]
        FW1[Flowable\nservice task]
        SR[service registry\nendpoints · operations · fields]
        DD[data dictionary\n+ data model]
        SF[task input/output\nfields]
        API1[REST API\nCRUD endpoints]
        FW1 --> SR --> DD --> SF --> API1
    end

    subgraph NEW["New: your API calls Flowable"]
        FW2[Flowable\nprocess task / topic]
        EW[External Worker\nC# method]
        FW2 --> EW
    end
```

Each step in the current chain is a manual, untyped configuration. A renamed field or a changed
response shape silently breaks the integration — Flowable will only complain at runtime.
Scripting is still needed to cover what the configuration cannot express.

The External Worker collapses that entire chain into a single C# method. The contract between
Flowable and the worker is a topic name and a set of typed variables — nothing to configure,
nothing to keep in sync.

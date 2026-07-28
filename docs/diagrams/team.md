# Team Perspective

How developer roles and responsibilities are distributed.

```mermaid
graph LR
    subgraph OLD["Old"]
        CS1["C# dev\n────────────\nCRUD endpoints"]
        FL1["Flowable dev\n────────────\nUI · process\nbusiness logic\nservice config"]

        CS1 -->|"Flowable dev blocked\nuntil API is ready"| FL1
    end

    subgraph NEW["New"]
        CS2["C# dev\n────────────\nbusiness logic\nworker methods\nREST API"]
        FL2["Flowable dev\n────────────\nprocess · orchestration\ngraphical models"]
        ANG2["Angular dev\n────────────\ncustomer UI\nstaff UI"]

        CS2 <-.->|"topic contract\n(parallel)"| FL2
        ANG2 -->|REST| CS2
        ANG2 -.->|"Flowable Work REST"| FL2
    end
```

**Old:** Flowable owns the full stack above the database — UI, process, and most business logic.
The C# developer is largely a support role, building endpoints on demand. Work is serialized:
Flowable cannot wire up a service task until the endpoint exists.

**New:** responsibilities separate cleanly. Flowable focuses on pure orchestration. Business logic
moves to C# workers. UI moves to Angular. The C# ↔ Flowable handoff shrinks to a topic name and
a variable schema — both sides can develop against the contract before either is finished.

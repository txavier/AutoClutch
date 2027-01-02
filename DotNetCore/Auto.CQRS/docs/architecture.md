# AutoClutch.CQRS architecture

Only writes made through `PostgresSaveWriter` generate events for these read models. The relational write, domain event, and save marker commit together in the same PostgreSQL database. Marten’s async daemon processes committed events; it does not watch arbitrary tables or consume the PostgreSQL WAL.

```mermaid
flowchart TD
    classDef ui fill:#e3f2fd,stroke:#1565c0,stroke-width:2px,color:#0d47a1
    classDef api fill:#f3e5f5,stroke:#6a1b9a,stroke-width:2px,color:#4a148c
    classDef core fill:#e8f5e9,stroke:#2e7d32,stroke-width:2px,color:#1b5e20
    classDef infra fill:#fff3e0,stroke:#ef6c00,stroke-width:2px,color:#e65100
    classDef db fill:#eceff1,stroke:#37474f,stroke-width:2px,color:#263238
    classDef alert fill:#ffebee,stroke:#c62828,stroke-width:2px,color:#b71c1c

    subgraph WriteSide ["1. Write Flow (Command)"]
        UI_Save["UI: Submit save DTO<br/>Include an operation ID"]:::ui
        Ctrl_Cmd["API Controller<br/>Host validates and authorizes"]:::api
        Med_Cmd["Mediator.SourceGenerator<br/>Generated command dispatch"]:::core
        Core_Cmd["Application Command Handler"]:::core
        Infra_Write["PostgresSaveWriter<br/>Run SQL and append Marten events<br/>using one Npgsql transaction"]:::infra
        PG_Write[("PostgreSQL: relational write tables")]:::db
        PG_Events[("PostgreSQL: Marten mt_events<br/>Domain event and save marker")]:::db

        UI_Save -->|"HTTP save request"| Ctrl_Cmd
        Ctrl_Cmd -->|"DispatchSaveAsync"| Med_Cmd
        Med_Cmd -->|"Route command"| Core_Cmd
        Core_Cmd -->|"Supply SQL callback and domain event"| Infra_Write
        Infra_Write -->|"Same commit"| PG_Write
        Infra_Write -->|"Same commit"| PG_Events
        Infra_Write -.->|"Commit confirmed or save error"| Ctrl_Cmd
        Ctrl_Cmd -.->|"HTTP receipt or error"| UI_Save
    end

    subgraph AsyncSide ["2. Marten Async Daemon"]
        Daemon["Async Daemon<br/>Tracks event sequence and reads committed batches"]:::infra
        Infra_Proj["Application Async Projection<br/>Builds or updates JSON read documents"]:::infra
        Success_Sub["SaveOutcomeSubscription<br/>Handles committed save markers"]:::infra
        PG_Docs[("PostgreSQL: Marten mt_doc_*<br/>JSONB read documents")]:::db

        PG_Events --> Daemon
        Daemon -->|"Domain events"| Infra_Proj
        Daemon -->|"Save markers"| Success_Sub
        Infra_Proj -->|"Persist projected documents"| PG_Docs
    end

    subgraph Observability ["3. Save Notifications and Logging"]
        Publisher["SaveOutcomePublisher"]:::alert
        SignalR["Authenticated SignalR Hub<br/>Targets the user's group"]:::alert
        Logger["Application logging through ILogger"]:::alert
        UI_Outcome["UI: Match outcome by operation ID"]:::ui

        Success_Sub -->|"Saved"| Publisher
        Infra_Write -.->|"NotSaved or Unknown"| Publisher
        Infra_Write -.->|"Log failed or unconfirmed save"| Logger
        Publisher -->|"SaveCompleted"| SignalR
        Publisher -->|"Log commit or notification delivery error"| Logger
        SignalR -->|"Best-effort delivery"| UI_Outcome
    end

    subgraph ReadSide ["4. Read Flow (Query)"]
        UI_Read["UI: Request read data"]:::ui
        Ctrl_Query["API Controller"]:::api
        Med_Query["Mediator.SourceGenerator<br/>Generated query dispatch"]:::core
        Infra_Read["Application Query Handler<br/>Marten IQuerySession"]:::infra

        UI_Read -->|"HTTP GET"| Ctrl_Query
        Ctrl_Query -->|"DispatchAsync"| Med_Query
        Med_Query -->|"Route query"| Infra_Read
        Infra_Read -->|"Read authorized documents"| PG_Docs
        PG_Docs -.->|"Projected document"| Infra_Read
        Infra_Read -.->|"Return DisplayView"| Ctrl_Query
        Ctrl_Query -.->|"HTTP JSON response"| UI_Read
    end
```

- **Identity:** The write path and SignalR hub resolve the recipient from the authenticated principal’s name identifier claim, not from a client-supplied user ID or connection ID.
- **Save vs. projection:** `Saved` confirms the write committed. The projection and the notification subscription run independently, so a fresh read may still return stale data. Projection failures are not reported as failed saves.
- **Error paths:** Validation and authorization errors before dispatch remain HTTP errors. The write path—not the event stream—reports rejected or unconfirmed saves. `Unknown` means the write may have committed; it is not a rollback confirmation.
- **Host choices:** The library does not prescribe SignalR transport, IIS, logging sinks, or read-model indexes.

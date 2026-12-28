# RapidoLog roadmap

Written December 2026. It plans work after [pull request 4](https://github.com/skyp3crack/RapidoLog/pull/4) and covers both this repository and [rapidolog-mobile](https://github.com/skyp3crack/rapidolog-mobile).

**Goal:** a small delivery product that is honest about what it does, where each phase can be shown on a phone. It is a portfolio project with simulated payments, not a courier business.

## Where it stands

| Area | Today |
|---|---|
| Flow | Create shipment, pay (simulated), status changes to ready for dispatch or cancelled |
| Backend | .NET 10, MediatR, EF Core, SQL Server, SignalR, Python address parser |
| Mobile | Flutter app with an in-memory fake backend, not yet connected |
| Accounts | None. `TenantId` is sent by the client, so there is no tenant isolation |
| History | None. No timestamps and no record of status changes |
| Access | Anyone holding a payment reference can read that shipment. The payment buttons' endpoint exists only in Development |
| Delivery | Nothing after "ready for dispatch". `Dispatched` cannot be reached |

## The order of work

```mermaid
flowchart LR
    P0[0. Fix what is broken] --> M4[M4. Web demo and app CI]
    M4 --> M3[M3. Connect the app]
    M3 --> P1[1. History and timeline]
    P1 --> P2[2. Address check]
    P1 --> P3[3. Payment lifecycle]
    P3 --> P4[4. Accounts and tenants]
    P4 --> P5[5. Public demo API]
    P4 --> P6[6. Delivery and driver]
    P6 --> P7[7. Reliability, optional]
```

Sizes are relative: **S** small, **M** medium, **L** large. Every phase that changes the app also updates its fake backend, so the web demo does not fall behind.

| Phase | Size | What gets built | Done when |
|---|---|---|---|
| **0. Fix what is broken** | S | Record a success that arrives after cancellation as "refund due"; when two callbacks collide, reload and judge the second again instead of dropping it; guard state transitions; add `.dockerignore` for the AI service and stop publishing its port; make the Gemini model a setting and keep the raw address if parsing fails; check the MediatR licence; make the README match the code (see below) | A test covers each code fix; the AI image contains no `.env`; no README claim lacks code behind it |
| **M4. Web demo and app CI** | S | GitHub Actions for the app (analyze, test, build); deploy the fake-backend web build; link it from the portfolio | The link works on a phone and CI is green |
| **M3. Connect the app** | M | Real `ShipmentRepository` over HTTP and SignalR; saved references on the device; CORS; cleartext HTTP in Android debug builds only; `INTERNET` permission in the main manifest; demo tenant in config | Create, pay and track work on an Android emulator against Docker Compose, including after a reconnect |
| **1. History and timeline** | S | Foreign key, unique index on the payment reference, length limits, timestamps, `ShipmentStatusHistory`; the SignalR hub sends the shipment status on every change, not only the payment result; a timeline in the app; migration tests on real SQL Server (Testcontainers) | Every status change is recorded with time and cause, and the app shows it |
| **2. Address check** | S | A parse endpoint; create accepts the raw text plus the confirmed address and no longer parses it again | A messy Malay or English address can be corrected before paying, and the correction is what gets saved |
| **3. Payment lifecycle** | M | Webhook carries an event ID and amount; `Payments` and `PaymentEvents`; a failed attempt no longer cancels; payments expire | Tests cover retry, expiry, duplicate, late, wrong amount, unknown reference and conflicting callbacks |
| **4. Accounts and tenants** | L | ASP.NET Core Identity API endpoints, `Tenants`, ownership checks on reads and on the SignalR hub, idempotency key on create, "my shipments" list, cancel endpoint and button, login in the app | One account cannot read, track or cancel another account's shipment, proven by tests |
| **5. Public demo API** | M | Hosted API and database, forwarded headers, migration bundle, a protected way to complete a payment, a "Try the demo" button with seeded accounts and a periodic reset. No public registration, so no real email addresses are collected | A visitor can sign in as a demo user, create, pay and track from a public link |
| **6. Delivery and driver** | L | Driver role, open job list where a driver claims a job (this query deliberately skips the tenant filter), pickup, delivery, failed attempt and return, delivery code first and photo later | A driver account can take a paid shipment to delivered and the sender sees each step |
| **7. Reliability, optional** | M | Outbox with a background sender, then push notifications and OpenTelemetry | A restart between saving and sending loses no update |

**Stopping after phase 4 or 5 still leaves a complete project.** Treat 6 and 7 as extras.

**README claims to remove or correct in phase 0:** event sourcing, Service Bus, API gateway and post-quantum entries; "Architecture-Ready" rows for Key Vault and post-quantum; the RMiT alignment table; and "unique `PayNetReference`", which is not enforced until phase 1.

**Existing data:** phases 1, 3 and 4 add constraints that old rows would break, such as arbitrary `TenantId` values. The data is only made up, so reset the database in those migrations instead of converting it.

### Why this order

- **History comes early** because every later phase adds states, and the timeline is the cheapest thing a visitor can see.
- **Accounts come before drivers and lists.** Without them, a "my shipments" or job list would expose everyone's data.
- **The web demo comes before connecting the app**, because it uses the fake backend and can ship now.
- **The outbox comes late.** With only SignalR, a client can simply reload. It matters once push notifications exist.

## Data model

### Current

The line is dashed because **the database has no foreign key**. `PayNetReference` is `nvarchar(max)` with no index.

```mermaid
erDiagram
    Shipments {
        uniqueidentifier Id PK
        nvarchar_50 TrackingNumber
        nvarchar_max Origin
        nvarchar_max Destination
        uniqueidentifier TenantId "from the client, no table"
        int Status
    }
    PaymentTransactions {
        uniqueidentifier Id PK
        uniqueidentifier ShipmentId "not enforced"
        decimal Amount
        nvarchar_max PayNetReference "no index"
        int Status
    }
    Shipments ||..o{ PaymentTransactions : "by convention only"
```

### Target

The label in each table's title is the phase that adds it. `Payments` replaces `PaymentTransactions`.

```mermaid
erDiagram
    Tenants["Tenants (phase 4)"] {
        uniqueidentifier Id PK
        nvarchar_100 Name
        datetimeoffset CreatedAt
    }
    Users["Users (phase 4, Identity)"] {
        nvarchar_450 Id PK
        uniqueidentifier TenantId FK "empty for drivers"
        nvarchar_256 Email UK
        nvarchar_20 Role "sender or driver"
    }
    Shipments["Shipments (exists)"] {
        uniqueidentifier Id PK
        uniqueidentifier TenantId FK "phase 4"
        nvarchar_450 CreatedByUserId FK "phase 4"
        nvarchar_450 DriverId FK "phase 6, optional"
        nvarchar_6 DeliveryCode "phase 6, sender only"
        nvarchar_50 TrackingNumber UK "phase 1"
        nvarchar_200 Origin
        nvarchar_500 RawDestination "phase 2"
        nvarchar_500 Destination
        int Status
        datetimeoffset CreatedAt "phase 1"
    }
    ShipmentStatusHistory["ShipmentStatusHistory (phase 1)"] {
        bigint Id PK
        uniqueidentifier ShipmentId FK
        int FromStatus
        int ToStatus
        nvarchar_40 Cause
        datetimeoffset OccurredAt
    }
    Payments["Payments (phase 3)"] {
        uniqueidentifier Id PK
        uniqueidentifier ShipmentId FK,UK
        nvarchar_64 PayNetReference UK
        decimal Amount
        char_3 Currency
        int Status
        datetimeoffset ExpiresAt
        rowversion Version
    }
    PaymentEvents["PaymentEvents (phase 3)"] {
        bigint Id PK
        uniqueidentifier PaymentId FK "empty if reference unknown"
        nvarchar_64 EventId UK
        nvarchar_64 PayNetReference
        nvarchar_20 Outcome
        decimal Amount
        bit Applied
        datetimeoffset ReceivedAt
    }
    IdempotencyKeys["IdempotencyKeys (phase 4)"] {
        uniqueidentifier TenantId PK,FK
        nvarchar_100 Key PK
        binary_32 RequestHash
        nvarchar_max Response
        datetimeoffset ExpiresAt
    }
    ProofOfDelivery["ProofOfDelivery (phase 6)"] {
        uniqueidentifier ShipmentId PK,FK
        nvarchar_20 Method "code or photo"
        nvarchar_400 PhotoPath "optional"
        datetimeoffset DeliveredAt
    }
    DeviceTokens["DeviceTokens (phase 7)"] {
        nvarchar_450 UserId PK,FK
        nvarchar_400 Token PK
    }
    OutboxMessages["OutboxMessages (phase 7)"] {
        uniqueidentifier Id PK
        nvarchar_100 Type
        nvarchar_max Payload
        datetimeoffset OccurredAt
        datetimeoffset ProcessedAt "empty until sent"
    }

    Tenants |o--o{ Users : has
    Tenants ||--o{ Shipments : owns
    Tenants ||--o{ IdempotencyKeys : scopes
    Users ||--o{ Shipments : creates
    Users |o--o{ Shipments : delivers
    Users ||--o{ DeviceTokens : registers
    Shipments ||--|| Payments : "paid by"
    Shipments ||--o{ ShipmentStatusHistory : records
    Shipments ||--o| ProofOfDelivery : "proved by"
    Payments |o--o{ PaymentEvents : receives
```

## States

### Shipment today

```mermaid
stateDiagram-v2
    [*] --> PendingPayment: create request
    PendingPayment --> ReadyForDispatch: success webhook
    PendingPayment --> Cancelled: failed webhook
    ReadyForDispatch --> [*]
    Cancelled --> [*]
```

`Paid` is set in memory and overwritten before saving. `Dispatched` and `Failed` are never set.

### Shipment target

```mermaid
stateDiagram-v2
    [*] --> PendingPayment: sender creates
    PendingPayment --> ReadyForDispatch: payment verified
    PendingPayment --> Cancelled: sender cancels, payment expires or wrong amount
    ReadyForDispatch --> Cancelled: sender cancels, refund due
    ReadyForDispatch --> PickedUp: driver collects
    PickedUp --> OutForDelivery: driver starts route
    OutForDelivery --> Delivered: delivery code accepted
    OutForDelivery --> DeliveryFailed: driver records reason
    DeliveryFailed --> OutForDelivery: retry
    DeliveryFailed --> Returned: retry limit reached
    Delivered --> [*]
    Returned --> [*]
    Cancelled --> [*]
```

### Payment target

```mermaid
stateDiagram-v2
    [*] --> Open: shipment created
    Open --> Open: failed attempt, stored as an event
    Open --> Paid: verified success, amount matches
    Open --> Expired: background job
    Open --> Cancelled: sender cancels shipment
    Open --> RefundDue: success with wrong amount
    Expired --> RefundDue: late success
    Cancelled --> RefundDue: late success
    Paid --> RefundDue: paid shipment cancelled
```

There is one payment per shipment, and each attempt is an event. A wrong amount also cancels the shipment. A failed callback never downgrades a paid payment. Duplicate callbacks are stored once and change nothing. Refunds stop at `RefundDue`, because no real money moves.

## Main flow (target, without accounts)

```mermaid
sequenceDiagram
    actor S as Sender
    participant App as Flutter app
    participant API as RapidoLog API
    participant AI as Address parser
    participant Bank as PayNet (simulated)
    participant DB as SQL Server

    S->>App: Origin and messy destination
    App->>API: Parse address (phase 2)
    API->>AI: Raw text
    AI-->>API: Street, postcode, city, state
    API-->>App: Parsed address
    S->>App: Confirm or edit
    App->>API: Create shipment
    API->>Bank: Request payment link
    Bank-->>API: Reference and URL
    API->>DB: Shipment, payment, first history row
    API-->>App: Reference and status
    App->>API: Track reference (SignalR), then read it
    Bank->>API: Signed webhook
    API->>DB: Payment event, new status, history row
    API-->>App: Status changed
    App->>API: Read shipment
    API-->>App: Status and timeline
```

## Features: ranked

| Rank | Feature | Why |
|---|---|---|
| 1 | Status history and timeline | Small, visible, and every later phase needs it |
| 2 | Address check before payment | Shows off the AI parser. Others already autofill addresses ([EasyParcel](https://helpcentre-my.easyparcel.com/support/solutions/articles/9000188594)), so the point is handling messy Malay and English well |
| 3 | Payment retry and expiry | The strongest engineering story: real callbacks arrive late, twice or in conflict ([Stripe](https://docs.stripe.com/webhooks), [Billplz](https://support.billplz.com/guide/webhooks-and-callbacks)) |
| 4 | Accounts and tenants | Required before anything per-user |
| 5 | Delivery stages, driver view, proof of delivery | What courier products show ([Ninja Van statuses](https://www.ninjavan.co/en-my/support/shipper-support/track-your-parcel/what-does-my-parcel-status-mean)), but the largest piece |

**Optional, after phase 7:** price quote by postcode and weight, bulk CSV upload through the parser, Malay and English app text, QR code to open tracking, webhooks for merchants, a real gateway sandbox such as [Billplz](https://support.billplz.com/guide/create-a-sandbox-account).

## Not doing

| Item | Reason |
|---|---|
| Event sourcing | A history table is enough |
| Azure Service Bus, MassTransit | One process; an outbox is enough, and MassTransit v9 is [commercial](https://masstransit.io/introduction/v9-announcement) |
| Post-quantum TLS | Handled by the platform, not an application task |
| API gateway | One API. Keep the parser internal instead |
| Key Vault | Later, if hosted. Platform secrets are enough for now |
| Cash on delivery | Contradicts "dispatch only after payment" |
| Real money, real couriers, insurance | Needs contracts and operations |
| Live driver GPS and maps | High cost for little value here |
| App store releases, iOS push | Paid accounts and review requirements |

## Decisions to make

| Decision | Recommendation | Needed by |
|---|---|---|
| Does a failed payment cancel the shipment? | No. Allow retries until it expires | Phase 3 |
| Login method | ASP.NET Core Identity API endpoints | Phase 4 |
| State management in the app | Keep plain widgets until M3 is done, then consider Bloc or Riverpod | Phase 1 |
| MediatR licence | Version 14 is [dual-licensed](https://github.com/LuckyPennySoftware/MediatR/blob/main/LICENSE.md). Check the community terms and keep any key out of git | Phase 0 |
| Where to host | Decide at phase 5. Free tiers change | Phase 5 |

## Rules for personal data

Use made-up data only. Real names, phone numbers or addresses would bring [PDPA](https://www.dlapiperdataprotection.com/index.html?t=law&c=MY) duties. Bank Negara's [RMiT](https://www.bnm.gov.my/documents/20124/938039/faq-pd-rmit-jul2026.pdf) is for regulated financial institutions, so this project should not claim to comply with it. This is not legal advice.

## How much to trust this

- The current data model and states come from the migration and code.
- Market, payment and tooling points come mostly from search summaries. Many vendor pages could not be opened.
- The claim that `gemini-2.5-flash` has been retired comes from third-party pages. Check [Google's deprecation list](https://ai.google.dev/gemini-api/docs/deprecations).
- Sizes are estimates, not measurements.

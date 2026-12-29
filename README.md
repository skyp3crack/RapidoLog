<div align="center">

# 🚀 RapidoLog

### .NET 10 Logistics & Payment Orchestrator

![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![C# 14](https://img.shields.io/badge/C%23-14-239120?style=for-the-badge&logo=csharp&logoColor=white)
![Python](https://img.shields.io/badge/Python-3.12+-3776AB?style=for-the-badge&logo=python&logoColor=white)
![FastAPI](https://img.shields.io/badge/FastAPI-0.115+-009688?style=for-the-badge&logo=fastapi&logoColor=white)
![EF Core](https://img.shields.io/badge/EF%20Core-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL%20Server-2022-CC2927?style=for-the-badge&logo=microsoftsqlserver&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?style=for-the-badge&logo=docker&logoColor=white)
![SignalR](https://img.shields.io/badge/SignalR-Real--Time-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![License](https://img.shields.io/badge/License-MIT-yellow?style=for-the-badge)
[![CI](https://github.com/skyp3crack/RapidoLog/actions/workflows/ci.yml/badge.svg)](https://github.com/skyp3crack/RapidoLog/actions/workflows/ci.yml)

**A portfolio project: shipments that are only dispatched once payment is confirmed, with a simulated PayNet/DuitNow gateway and an AI service that reads Malaysian addresses.**

[Architecture](#-system-architecture) · [Tech Stack](#-tech-stack) · [Getting Started](#-getting-started) · [API Reference](#-api-endpoints) · [Security](#-security-and-integrity)

</div>

---

## 📋 Project Overview

**RapidoLog** demonstrates how to coordinate a shipment with a payment that is confirmed later. The **PayNet/DuitNow** gateway is simulated: no real money, bank or courier is involved.

### What It Solves

A shipment should not be dispatched until the payment for it is confirmed. The bank answers later, through a webhook, and the shipment has to follow that answer exactly once. RapidoLog handles this with a small **saga** in one service and one database:

```
Client Request → AI Address Extraction → Shipment Creation → Payment Initiation → Bank Webhook → Saga Resolution → Ready for dispatch
```

### Key Highlights

- 🏗️ **Clean Architecture** in four layers, with dependencies pointing inward
- 📨 **CQRS with MediatR** — Commands and queries are fully separated through a mediator pipeline
- 🔄 **Saga** — One handler moves the shipment and its payment together when the bank answers
- 🛡️ **Polly retries** — Exponential backoff around the simulated gateway, which fails on purpose
- 🤖 **AI Microservice** — Google Gemini parses Malay/English addresses; if it fails, the typed address is kept
- 🏦 **Simulated payments** — A stand-in PayNet/DuitNow gateway and signed webhooks
- 🐳 **Docker Compose** — Full multi-service containerization (API + AI + SQL Server)
- 🚦 **Rate Limiting** — Native .NET fixed-window rate limiter, per client IP
- 📡 **Real-Time Streaming** — SignalR hub pushing the payment result to whoever tracks that reference

---

## 🌐 Live Demo

A static, click-through demo lives in [`static-demo/`](static-demo/) — it re-implements a simplified version of the saga, Polly retries, SignalR feed and rate limiter in the browser so the system can be explored without running the .NET stack. See [`static-demo/README.md`](static-demo/README.md).

---

## 🏗️ System Architecture

RapidoLog follows **Clean Architecture** principles with layered separation. Dependencies flow inward — outer layers depend on inner layers, never the reverse.

```
┌──────────────────────────────────────────────────────────────────────┐
│                        API Layer (Presentation)                      │
│                   .NET 10 Minimal APIs · Program.cs                  │
│              POST /api/shipments  ·  POST /api/webhooks/paynet       │
└──────────────────────────┬───────────────────────────────────────────┘
                           │  MediatR Pipeline
                           ▼
┌──────────────────────────────────────────────────────────────────────┐
│                       Application Layer (CQRS)                       │
│          CreateShipmentCommand  ·  ProcessPaymentWebHookCommand      │
│               Interfaces: IAppDbContext · IPayNetService             │
│                          IAiRoutingService                           │
└──────────────────────────┬───────────────────────────────────────────┘
                           │  Dependency Inversion
                           ▼
┌──────────────────────────────────────────────────────────────────────┐
│                     Infrastructure Layer (I/O)                       │
│        AppDbContext (EF Core)  ·  PayNetSimulatorService (Polly)     │
│                  AiRoutingService (HttpClient → FastAPI)             │
│              DependencyInjection.cs · Migrations                     │
└──────────────────────────┬───────────────────────────────────────────┘
                           │
                           ▼
┌──────────────────────────────────────────────────────────────────────┐
│                        Domain Layer (Core)                           │
│           Entities: Shipment · PaymentTransaction                    │
│           Enums: ShipmentStatus · PaymentStatus                      │
│            Rich Domain Model with Business Invariants                │
└──────────────────────────────────────────────────────────────────────┘

                    ┌──────────────────────┐
                    │   AI Microservice    │
                    │  Python · FastAPI    │
                    │  Google Gemini       │
                    │  /api/extract-address│
                    └──────────────────────┘
```

### Saga Flow — Payment Lifecycle

```
 ┌─────────┐       ┌─────────────┐       ┌────────────┐       ┌──────────┐
 │  Client  │──1──▶│ Create      │──2──▶│ AI Service  │──3──▶│ PayNet    │
 │  (POST)  │      │ Shipment    │      │ (Gemini)    │      │ Gateway   │
 └─────────┘       └─────────────┘      └────────────┘       └────┬─────┘
                                                                   │
        ┌──────────────────────────────────────────────────────────┘
        │ 4. Async Webhook Callback
        ▼
 ┌─────────────┐       ┌──────────────────────────────────────────────┐
 │  Webhook    │──5──▶│              SAGA ENGINE                      │
 │  Handler    │      │  ✅ SUCCESS → MarkAsPaid → ReadyForDispatch   │
 │  (POST)     │      │  ❌ FAILED  → MarkAsFailed → CancelShipment  │
 │             │      │  ⚠️ late SUCCESS → RefundDue (stays cancelled)│
 └─────────────┘      └──────────────────────────────────────────────┘
```

---

## ⚙️ Tech Stack

### Backend — .NET Orchestrator

| Technology                     | Version   | Purpose                                          |
| ------------------------------ | --------- | ------------------------------------------------ |
| **.NET**                       | 10.0      | Runtime & Minimal API framework                  |
| **C#**                         | 14        | Primary language with modern syntax features      |
| **Entity Framework Core**      | 10.0.8    | ORM with code-first migrations & Fluent API      |
| **MediatR**                    | 14.1.0    | CQRS mediator pipeline for command/query dispatch |
| **Polly**                      | 8.6.6     | Retry with exponential backoff |
| **SignalR**                    | Built-in  | Real-time WebSocket hub for live shipment tracking |
| **Rate Limiting**              | Built-in  | Fixed-window rate limiter middleware |
| **SQL Server**                 | 2022      | Relational persistence (LocalDB / Express)       |
| **Microsoft.Extensions.Http**  | 10.0.8    | Typed `HttpClient` factory for microservice calls |

### DevOps & Containerization

| Technology           | Purpose                                              |
| -------------------- | ---------------------------------------------------- |
| **Docker**           | Multi-stage build for .NET API + Python AI service   |
| **Docker Compose**   | Full-stack orchestration (API + AI + SQL Server)     |

### AI Microservice — Python

| Technology       | Purpose                                              |
| ---------------- | ---------------------------------------------------- |
| **FastAPI**      | High-performance async REST framework                |
| **Pydantic v2**  | Schema validation & structured JSON output           |
| **Google Gemini**  | Address extraction; model set by `GEMINI_MODEL` |
| **Uvicorn**      | ASGI production server                               |
| **python-dotenv**| Secure environment variable management               |

### Architecture Patterns

| Pattern                    | Implementation                                            |
| -------------------------- | --------------------------------------------------------- |
| **Clean Architecture**     | 4-layer separation: Domain → Application → Infrastructure → API |
| **CQRS**                   | Commands separated via MediatR `IRequest<T>` pipeline     |
| **Saga (Orchestration)**   | `ProcessPaymentWebHookCommandHandler` resolves shipment and payment together |
| **Repository (Implicit)**  | `IAppDbContext` abstracts EF Core `DbSet<T>` access       |
| **Dependency Inversion**   | All contracts defined in Application; implemented in Infrastructure |
| **Rich Domain Model**      | Entities reject state changes that are not allowed |

---

## 🔒 Security and Integrity

This is a demo with simulated payments. It has no login, and it makes no claim to comply with any financial regulation.

| Area | What the code does |
| --- | --- |
| **Webhook signing** | HMAC-SHA256 signature and timestamp check, constant-time comparison, 8 KB body cap; the app refuses to start without `PayNet:Webhook:Secret` |
| **Duplicate and racing callbacks** | Optimistic concurrency; the callback that loses a race is judged again, not dropped |
| **Late payment** | A success for a cancelled shipment is recorded as `RefundDue` and logged |
| **State rules** | Entities reject transitions that are not allowed |
| **Input validation** | Length and format checks on the endpoints and on SignalR group names |
| **Rate limiting** | Per client IP (10 requests/60s to create, 60/60s to read and on the webhook) |
| **References** | PayNet references use 96 random bits; anyone who holds one can read that shipment |
| **Containers** | API runs as non-root; the AI service port is not published; SQL Server is bound to localhost; `.env` files are kept out of images |

---

## 🚀 Getting Started

### Prerequisites

| Requirement        | Version    | Install                                               |
| ------------------ | ---------- | ----------------------------------------------------- |
| .NET SDK           | 10.0+      | [dotnet.microsoft.com](https://dotnet.microsoft.com)   |
| Python             | 3.12+      | [python.org](https://www.python.org)                   |
| SQL Server         | Express+   | [SQL Server Downloads](https://www.microsoft.com/en-us/sql-server/sql-server-downloads) |
| Docker Desktop     | Latest     | [docker.com](https://www.docker.com/products/docker-desktop/) |
| Google Gemini Key  | —          | [Google AI Studio](https://aistudio.google.com)        |

### 1. Clone the Repository

```bash
git clone https://github.com/skyp3crack/RapidoLog.git
cd RapidoLog
```

### 2. Configure the Database

Update the connection string in `RapidoLog.Api/appsettings.json` to match your SQL Server instance:

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=localhost;Database=RapidoLogDb;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True"
  }
}
```

### 3. Set the Webhook Secret

The API refuses to start without a shared webhook secret. In Development, `appsettings.Development.json` ships a throwaway value. For anything else, set your own:

```bash
dotnet user-secrets set "PayNet:Webhook:Secret" "$(openssl rand -hex 32)" --project RapidoLog.Api
# or, in containers / CI:  PayNet__Webhook__Secret=<value>
```

### 4. Apply EF Core Migrations

```bash
dotnet ef database update --project RapidoLog.Infrastructure --startup-project RapidoLog.Api
```

### 5. Run the .NET API

```bash
cd RapidoLog.Api
dotnet watch
```

> The API will start on `http://localhost:5298` (set in `launchSettings.json`).

### 6. Set Up the AI Microservice

```bash
cd RapidoLog.AiService

# Create and activate virtual environment
python -m venv .venv
.venv\Scripts\activate        # Windows
# source .venv/bin/activate   # macOS/Linux

# Install dependencies
pip install -r requirements.txt
```

### 7. Configure the Gemini API Key

Create a `.env` file in the `RapidoLog.AiService/` directory:

```env
GEMINI_API_KEY=your_google_gemini_api_key_here
# Optional: models get retired, so you can change it without editing code
# GEMINI_MODEL=gemini-3.5-flash-lite
```

### 8. Run the AI Microservice

```bash
uvicorn main:app --host 127.0.0.1 --port 8000 --reload
```

> The FastAPI server will be available at `http://127.0.0.1:8000` with interactive docs at `/docs`.

### 🐳 Alternative: Run Everything with Docker Compose

```bash
cp .env.example .env     # then edit .env: set MSSQL_SA_PASSWORD and PAYNET_WEBHOOK_SECRET
docker compose up --build
```

> This starts all three services: the API on `localhost:5001` and SQL Server on `localhost:14333`. The AI service is only reachable by the API. SQL Server has a health check and keeps its data in a volume.

---

## 🧪 Tests

```bash
dotnet test RapidoLog.slnx
```

The suite covers the saga (success, failure, duplicates, unknown input, late payments and webhooks racing each other), the state rules, the address fallback, webhook signature verification and request validation. It uses in-memory SQLite, so no SQL Server is needed. GitHub Actions runs it, and the AI service's Python tests, on every pull request and push to `main`.

```bash
cd RapidoLog.AiService && python -m unittest discover
```

---

## 📡 API Endpoints

### .NET Orchestrator API

| Method | Endpoint                       | Description                                             | Request Body                                                                 |
| ------ | ------------------------------ | ------------------------------------------------------- | ---------------------------------------------------------------------------- |
| `POST` | `/api/shipments`               | Create a new shipment & initiate payment                | `{ "origin": "string", "destination": "string", "tenantId": "guid" }`       |
| `POST` | `/api/webhooks/paynet`         | Receive PayNet/DuitNow async payment webhook (**signed**, see below) | `{ "payNetReference": "string", "status": "SUCCESS \| FAILED" }`            |
| `GET`  | `/api/shipments/{payNetReference}` | Read one shipment's tracking number, addresses and status | none |
| `POST` | `/api/dev/shipments/{payNetReference}/payment` | **Development only.** Simulate the bank's answer without signing | `{ "status": "SUCCESS \| FAILED" }` |
| `WS`   | `/hubs/shipment-tracking`      | SignalR WebSocket hub for real-time shipment tracking    | Connect via SignalR client SDK                                               |

### Python AI Microservice

| Method | Endpoint                  | Description                                             | Request Body                        |
| ------ | ------------------------- | ------------------------------------------------------- | ----------------------------------- |
| `POST` | `/api/extract-address`    | Extract structured address from raw Malaysian text      | `{ "rawAddress": "string" }`        |

### Example — Create Shipment

```bash
curl -X POST http://localhost:5298/api/shipments \
  -H "Content-Type: application/json" \
  -d '{
    "origin": "Kuala Lumpur",
    "destination": "hantar ke blok A-12-3 kondominium seri maya, jln pjs 10/32, 46150 petaling jaya selangor",
    "tenantId": "d3b07384-d9a0-4e9a-8f1a-1b0c5e8b9a7f"
  }'
```

**Response:**

```json
{
  "message": "Shipment created successfully. Pending Payment.",
  "payNetUrl": "https://sandbox.duitnow.my/checkout?ref=PAYNET-3F9A1C07B2D4E5F6A7B8C9D0&amt=15.00",
  "payNetReference": "PAYNET-3F9A1C07B2D4E5F6A7B8C9D0",
  "trackingNumber": "MY-9C2B41AF",
  "origin": "Kuala Lumpur",
  "destination": "Blok A-12-3 Kondominium Seri Maya, Jalan PJS 10/32, 46150, Petaling Jaya, Selangor",
  "status": "PendingPayment"
}
```

### Example — PayNet Webhook Callback

Webhooks must be signed. The signature is `HMAC-SHA256(secret, "<unix-seconds>.<raw body>")`, hex-encoded and prefixed with `sha256=`. Requests with a missing, wrong or stale (> 5 min) signature get `401`.

```bash
SECRET="dev-only-webhook-secret-do-not-use-in-production"   # your PayNet:Webhook:Secret
BODY='{"payNetReference":"PAYNET-3F9A1C07B2D4E5F6A7B8C9D0","status":"SUCCESS"}'
TS=$(date +%s)
SIG=$(printf '%s.%s' "$TS" "$BODY" | openssl dgst -sha256 -hmac "$SECRET" | sed 's/^.* //')

curl -X POST http://localhost:5298/api/webhooks/paynet \
  -H "Content-Type: application/json" \
  -H "X-PayNet-Timestamp: $TS" \
  -H "X-PayNet-Signature: sha256=$SIG" \
  -d "$BODY"
```

**Response:**

```json
{
  "status": "Webhook processed and Saga updated."
}
```

---

## 📁 Project Structure

```
RapidoLog/
├── Dockerfile                        # Multi-stage .NET 10 build (SDK → ASP.NET runtime)
├── docker-compose.yml                # Full-stack orchestration (API + AI + SQL Server)
│
├── RapidoLog.Api/                    # Presentation Layer — Minimal API endpoints
│   ├── Program.cs                    # App bootstrap and startup checks
│   ├── ApiSetup.cs                   # DI wiring, rate limiting and request pipeline
│   ├── Endpoints/                    # HTTP routes and the SignalR hub mapping
│   ├── Security/                     # Webhook HMAC signing, options and middleware
│   ├── Validation/                   # Request validation for public endpoints
│   ├── Hubs/
│   │   └── ShipmentTrackingHub.cs    # SignalR hub for real-time shipment status streaming
│   ├── appsettings.json              # Configuration & connection strings
│   └── RapidoLog.Api.csproj
│
├── RapidoLog.Application/            # Application Layer — CQRS Commands & Interfaces
│   ├── Common/
│   │   └── Interfaces/
│   │       ├── IAppDbContext.cs       # Database abstraction contract
│   │       ├── IPayNetService.cs      # Payment gateway contract
│   │       └── IAiRoutingService.cs   # AI extraction contract
│   ├── Shipments/
│   │   ├── Queries/GetShipmentQuery.cs
│   │   └── Commands/
│   │       ├── CreateShipmentCommand.cs            # Shipment creation + payment initiation
│   │       └── ProcessPaymentWebHookCommand.cs     # Saga engine — webhook resolution
│   └── RapidoLog.Application.csproj
│
├── RapidoLog.Domain/                 # Domain Layer — Entities & Business Rules
│   ├── Entities/
│   │   ├── Shipment.cs               # Rich domain model with state transitions
│   │   └── PaymentTransaction.cs     # Payment lifecycle tracking
│   ├── Enums/
│   │   ├── ShipmentStatus.cs         # PendingPayment → ReadyForDispatch | Cancelled
│   │   └── PaymentStatus.cs          # Pending → Success | Failed → RefundDue
│   └── RapidoLog.Domain.csproj
│
├── RapidoLog.Infrastructure/         # Infrastructure Layer — External I/O
│   ├── Persistence/
│   │   └── AppDbContext.cs           # EF Core context with Fluent API config
│   ├── Services/
│   │   ├── PayNetSimulatorService.cs # Simulated PayNet gateway with Polly retry
│   │   └── AiRoutingService.cs       # HTTP client to Python AI microservice
│   ├── Migrations/                   # EF Core code-first migrations
│   ├── DependencyInjection.cs        # Service registration & DI wiring
│   └── RapidoLog.Infrastructure.csproj
│
├── RapidoLog.Tests/                  # xUnit: saga, concurrency, domain rules, security, validation
│
├── RapidoLog.AiService/             # AI Microservice — Python/FastAPI
│   ├── Dockerfile                    # Python 3.12-slim container image
│   ├── main.py                       # Gemini-powered Malaysian address parser
│   ├── requirements.txt              # Python dependencies
│   └── .env                          # API key configuration (gitignored)
│
├── RapidoLog.slnx                   # .NET Solution file (XML format)
└── LICENSE                          # MIT License
```

---

## 🗺️ Roadmap

- [x] **Docker Compose** — Containerized multi-service deployment (API + AI + SQL Server)
- [x] **Rate Limiting** — Native .NET fixed-window rate limiter, partitioned per client IP
- [x] **API Security Hardening** — Signed webhooks, input validation, unguessable references, non-root container
- [x] **Tests & CI** — xUnit suite and GitHub Actions
- [x] **Real-Time Streaming** — SignalR hub that pushes the payment result
- [ ] **OpenTelemetry** — Distributed tracing across .NET and Python services

---

## 📜 License

This project is licensed under the **MIT License** — see the [LICENSE](LICENSE) file for details.

The MIT license covers this repository's code only. [MediatR](https://github.com/LuckyPennySoftware/MediatR/blob/main/LICENSE.md) has its own licence (RPL-1.5 or commercial). A key, if you have one, goes in `MediatR:LicenseKey` through user secrets or an environment variable, never in git.

---

<div align="center">

**Built with 🇲🇾 for the Malaysian Fintech & Logistics Ecosystem**

*A portfolio project about payment-driven workflows.*

</div>

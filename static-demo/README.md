# RapidoLog — Static Demo

A click-through demo of RapidoLog that runs entirely in the browser (no .NET, SQL Server or Python needed).
RapidoLog is a backend system, so this page acts as a small "control room": it re-implements the real business
logic in JavaScript and lets you drive it.

| Real service | In this demo |
| --- | --- |
| `POST /api/shipments` → `CreateShipmentCommandHandler` | Create form, with a live pipeline trace |
| FastAPI + Gemini address extraction | Rule-based Malaysian address cleaner (same output shape: street / postcode / city / state) |
| `PayNetSimulatorService` + Polly (3 retries, 2s → 4s → 8s) | Same "2 of every 3 gateway calls time out" behaviour; retries appear in the console |
| `POST /api/webhooks/paynet` → saga (`MarkAsPaid` → `ReadyForDispatch`, or `CancelShipment`) | Webhook simulator incl. the idempotency check and unknown-reference `400` |
| SignalR hub `/hubs/shipment-tracking` | In-browser hub: tick "Live" to `TrackShipment(reference)` and receive `ShipmentStatusUpdated` |
| Fixed-window rate limiter (10 req / 60 s, queue 2) | Shared limiter with a burst test (10 pass, 2 queued, rest `429`) |
| SQL Server + EF Core | `localStorage`, with seeded shipments and a **Reset demo** button |

## Run locally

```bash
cd static-demo
python3 -m http.server 8080   # or any static file server
# open http://localhost:8080
```

## Deploy on Vercel

Import the repository, set **Root Directory** to `static-demo`, framework preset **Other**, and leave the build
command empty. No environment variables are needed.

> The address cleanup here is rule-based; the real service sends the text to Google Gemini 2.5 Flash.
> Payments are simulated — no real PayNet/DuitNow calls are made.

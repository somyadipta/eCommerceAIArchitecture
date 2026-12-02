# Ordering and Inventory services

This document describes the current service implementation and the changes required to support production traffic and recovery.

```mermaid
sequenceDiagram
    participant Client
    participant Order as Ordering API
    participant Inv as Inventory API
    participant Repo as InventoryInMemoryPersistent
    Client->>Order: POST /orders with stable request ID and items
    Order->>Inv: POST /reservations with the same request ID
    Inv->>Repo: Reserve normalized items atomically
    Repo-->>Inv: New or previously recorded outcome
    Inv-->>Order: Structured reservation outcome
    alt Reserved
        Order->>Order: Get or create one confirmation for the request ID
        Order-->>Client: Confirmed order ID
    else Rejected
        Order-->>Client: Structured validation error or conflict
    end
```

## Design principles

- **Bounded contexts and ownership.** Ordering coordinates checkout and records confirmation. Inventory owns stock and reservation replay. Ordering references only the shared inventory contract assembly and calls Inventory over HTTP.
- **Ports and adapters.** `PlaceOrder` depends on the `IInventory` port. The typed HTTP client implements that port in Ordering. Inventory binds it to `StockLedger`, the application entry point that validates and normalizes requests. API entry points handle transport concerns.
- **Repository and dependency inversion.** The ledger delegates the atomic reservation operation to `IInventoryRepository`. The API injects one shared `InventoryInMemoryPersistent` instance per process. It holds a lock across replay detection, stock validation, all deductions, and outcome recording. The repository port expects normalized items from the ledger. Its transaction-sized operation keeps competing callers from interleaving a read and a write.
- **Idempotent submission.** Repeat the same request ID and items after a timeout. Inventory returns its recorded result and Ordering converges on one order ID within its process. If Inventory cannot be reached or returns an unreadable response, Ordering reports an unknown outcome with HTTP 503. A missing status result means there is no confirmation visible in this Ordering process yet.

## Run locally

Start the APIs in separate terminals with the .NET 10 SDK. The sample uses one Inventory process, one Ordering process, one stock pool, and globally unique request IDs. Both APIs are intended for local verification and have no authentication.

```powershell
dotnet run --project src/Inventory.Api -- --urls http://localhost:5101
dotnet run --project src/Ordering.Api -- --urls http://localhost:5102
```

```powershell
$body = @{
    requestId = 'REQ-001'
    items = @(@{ sku = 'SKU-101'; quantity = 3 }, @{ sku = 'SKU-202'; quantity = 2 })
} | ConvertTo-Json -Depth 4
Invoke-RestMethod http://localhost:5102/orders -Method Post -ContentType 'application/json' -Body $body
Invoke-RestMethod http://localhost:5102/orders -Method Post -ContentType 'application/json' -Body $body
Invoke-RestMethod http://localhost:5102/orders/by-request/REQ-001
dotnet run --project tests/Inventory.Test.Console -- --test
```

Both submissions should return the same order ID. A changed quantity under the same ID returns HTTP 409. Direct Inventory calls return a typed outcome in HTTP 200. Ordering maps validation rejections to HTTP 400 and stock or request conflicts to HTTP 409.

## Ordering API unit tests

```powershell
dotnet run --project tests/Ordering.Api.Tests
```

The package-free runner calls the endpoint handlers and order use case with fake Inventory responses. It covers confirmation and lookup, overlapping retries, rejected reservations, unavailable or malformed upstream responses, timeouts, and caller cancellation. It exits with a nonzero status if a test fails.

## Production changes

1. **Multiple API instances.** Replace process-local maps with service-owned relational stores. Inventory persists stock, reservation lines, and request outcomes. Ordering persists order lines and submission state. Scope request keys to authenticated customers, enforce uniqueness in each database, secure service-to-service calls, and make the repository API asynchronous for database I/O.
2. **Concurrent orders.** In the Inventory transaction, claim the scoped key under a unique constraint. Lock the affected SKU and warehouse rows in a fixed order and check stock under those locks. Commit every deduction, the reservation, and the replay outcome together. Requests with the same key converge on the committed outcome. Different keys can proceed independently when their stock rows are disjoint.
3. **Process crashes and timeouts.** Persist an Ordering submission as pending before calling Inventory. Use a stable reservation key across attempts. A recovery worker queries or replays that key if the response is lost. After Inventory succeeds, confirm and write an outbox event in one Ordering transaction. If the order is abandoned, release the reservation through an idempotent compensation. Once a confirmation commits, status reads return its stored order ID.
4. **Durability and retention.** Migrate each store independently, retain idempotency outcomes for the supported retry window, and monitor stuck submissions. The current repository stores data for the lifetime of the process. Restarting either API discards its state. An Inventory restart can reset reservations while Ordering still has confirmations, and an Ordering restart can lose its original order IDs.

# Inventory reservation workflow

The reservation operation accepts a request ID and SKU quantities and returns a structured outcome. The reference implementation uses an in-memory stock map. Reject unknown SKUs and nonpositive quantities. Deduct every line together on success. A failed request leaves stock intact, and replaying a request ID cannot deduct stock twice.

## In-memory reference implementation

The reference implementation uses one shared inventory ledger per stock pool. Its repository is seeded from the supplied stock map and uses a single lock. All mutations to that pool go through the same repository instance.

```mermaid
flowchart TD
    A["Receive request ID and SKU quantities"] --> B["Validate input and sum repeated SKUs"]
    B --> C{"Valid input?"}
    C -->|"No"| D["Return InvalidRequest"]
    C -->|"Yes"| E["Acquire ledger lock"]
    E --> F{"Request ID already recorded?"}
    F -->|"Yes"| G{"Same normalized items?"}
    G -->|"Yes"| H["Return recorded result"]
    G -->|"No"| I["Return RequestConflict"]
    F -->|"No"| J{"Known SKUs and enough stock for every line?"}
    J -->|"No"| K["Record failure with reason, keep stock intact"]
    J -->|"Yes"| L["Deduct all lines and record success"]
    H --> M["Release lock and return result"]
    I --> M
    K --> M
    L --> M
```

1. **Validate and normalize.** Require a request ID and at least one item. Reject blank SKUs, nonpositive quantities, and overflow when adding quantities. Combine repeated SKUs and sort them so reordering the request lines produces the same normalized payload.
2. **Check for a replay under the lock.** Return the previous result for the same ID and normalized items. Return a conflict for a changed payload. The ledger rejects structurally invalid requests before entering the critical section. Validly formed requests record their business outcome, including stock failures. Use a new ID for a new attempt after restocking.
3. **Check every line before writing.** Return the offending SKU and reason if it is unknown or insufficient. On success, debit every line and record the result inside the same critical section.

**Concurrency guarantee.** A lock protects the entire check-and-update operation. Two threads can read the same last unit if validation happens outside the lock. Two calls with the same request ID can also both deduct stock if deduplication is outside that critical section. A single lock makes both guarantees easy to explain. It serializes unrelated SKUs and its state disappears on restart.

## Production workflow across API instances

Inventory owns the stock rows and durable reservation records. Scope the idempotency key to the authenticated customer or calling context. Use a unique database constraint on the scoped key and store the normalized request and its outcome.

```mermaid
sequenceDiagram
    participant Order as Ordering API
    participant Inv as Inventory API
    participant DB as Inventory database
    Order->>Inv: Reserve with stable scoped key and normalized items
    Inv->>DB: Begin transaction and claim scoped key
    alt Key already committed
        DB-->>Inv: Stored payload and outcome
        Inv-->>Order: Replay outcome or return payload conflict
    else New key
        Inv->>DB: Lock stock rows in SKU and warehouse order
        alt Any line cannot be fulfilled
            Inv->>DB: Store rejection and commit with stock intact
            Inv-->>Order: Return rejection reason
        else All lines can be fulfilled
            Inv->>DB: Deduct stock, save reservation and outcome, then commit
            Inv-->>Order: Return reservation ID
        end
    end
```

- **Concurrency.** The unique constraint serializes competing claims for the same key. A second caller waits for the first transaction to resolve, then reads the committed result or retries the claim if the first transaction rolled back. Different keys competing for the same stock serialize at the stock rows. Acquire locks in a consistent order and read available quantities while those locks are held.
- **Crash and retry.** Commit stock, reservation, and request outcome together. A crash before commit rolls back the transaction. If the commit succeeds and the reply is lost, look up the outcome or replay the same key and payload. For a transient database failure, retry the whole transaction with the same key.
- **Monolith and microservices.** In the monolith, a shared database transaction can include order confirmation when commerce owns the stock pool. Across services, Ordering persists a pending order, calls Inventory with a stable reservation key, and confirms only after Inventory succeeds. Reconcile pending orders using the same key and release reservations when the workflow is abandoned under the agreed policy. For stock shared with other channels, reserve through the shared allocation authority.

## Verification cases

Run the demo and its self-contained test suite from the repository root with the .NET 10 SDK.

```powershell
dotnet run --project tests/Inventory.Test.Console
dotnet run --project tests/Inventory.Test.Console -- --test
```

The test runner prints each result and exits with a nonzero status if any case fails.

- **Success and replay.** Start with SKU-101 at 8 and SKU-202 at 4. Reserve 3 and 2 under REQ-001. Stock becomes 5 and 2. Replay REQ-001 and verify it stays 5 and 2.
- **All-or-nothing.** Request 1 of SKU-101 and 5 of SKU-202 against the original stock. The request fails and stock remains 8 and 4.
- **Last-unit race.** Start two requests with different IDs for one remaining unit. One succeeds, one returns insufficient stock, and the balance ends at zero.
- **Duplicate race.** Start two concurrent calls with the same ID and payload. Both receive the same outcome and stock is deducted once. Reuse the ID with a different quantity and expect a conflict.
- **Validation.** Try an unknown SKU, zero or negative quantity, and repeated lines whose combined quantity exceeds stock.

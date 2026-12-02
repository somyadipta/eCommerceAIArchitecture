# Microservice design

This proposal describes how the commerce domains can operate across independently deployed services and recover from partial checkout failures.

[Architecture review](architecture-review.md)

```mermaid
flowchart LR
    Buyer["B2B buyer"] --> Gateway["Gateway and identity"]
    Gateway --> Catalog["Catalog and Search"]
    Gateway --> Pricing["Pricing service"]
    Gateway -->|"Check live stock"| Inventory["Inventory service"]
    Gateway --> Orders["Ordering service"]
    Gateway --> Fulfillment["Fulfillment service"]
    Orders -->|"Validate quote"| Pricing
    Orders -->|"Reserve warehouse stock with stable key"| Inventory
    Orders --- OrderDB[("Orders, workflow, and outbox")]
    Inventory --- StockDB[("Warehouse stock, holds, and outbox")]
    Pricing --- PriceDB[("Standard prices and customer terms")]
    Fulfillment --- ShipDB[("Shipment and tracking")]
    Catalog --- Index[("Product search projection")]
    Orders -->|"Order confirmed"| Broker["Message broker"]
    Inventory -->|"Availability changed"| Broker
    Broker -->|"Product master and availability changes"| Catalog
    Broker --> Fulfillment
    ERP["ERP"] -->|"Products, standard prices, and warehouse stock"| Adapter["Integration adapter"]
    Contracts["Contract system"] -->|"Published customer terms and quantity tiers"| Adapter
    Adapter <--> Broker
    Broker -->|"Standard prices and contract terms"| Pricing
    Broker -->|"Physical stock by warehouse"| Inventory
    Inventory -.->|"Reserve if stock is shared"| Authority["ERP or shared allocation authority"]
```

Deploy Ordering and Inventory independently and give each its own database. Catalog, Pricing, and Fulfillment are candidate boundaries in the target design. Extract them when their ownership or operating needs warrant it. Put interactive reads and reservation behind typed APIs. Use messages for projections, ERP ingestion, and post-confirmation fulfillment.

Catalog searches a local projection with customer assortment filters and indicative availability. Pricing batch-quotes the selected SKUs and quantities using ERP standard prices, contract terms, and promotion precedence. The order stores the accepted quote snapshot. Each service enforces the applicable customer scope.

1. Ordering persists a pending submission and its customer-scoped key before contacting Inventory.
2. For dedicated commerce stock, Inventory reserves the full allocation and saves the result in one database transaction. For shared stock, it calls the shared authority with the same stable key and reconciles uncertain outcomes there. Replays use the stored outcome once known. A changed payload with the same key returns a conflict.
3. Once reservation succeeds, Ordering records confirmation and an outbox event in a local transaction. A worker resumes pending workflows after a crash by querying or replaying using the same downstream key.
4. Use explicit release for cancellations and a defined hold expiry policy. If holds can expire, inventory must report their current state and Ordering must verify or finalize a live hold before confirmation. Recover or compensate the workflow according to its durable state.

Use bounded timeouts, retries for transient errors with the same idempotency key, and a queue for work that can continue after the request ends. Use outbox publication and idempotent consumers for at-least-once delivery. Track pending submission age, stock feed lag, message backlogs, and dead-letter queues.

The proposed Azure deployment uses Container Apps and Service Bus. Dapr is an option if standardized service invocation and pub/sub interfaces justify the sidecar overhead. Services still own their data consistency and workflow state.

# Modular monolith design

This proposal describes the initial commerce deployment, including module ownership and the shared checkout transaction.

[Architecture review](architecture-review.md)

```mermaid
flowchart LR
    Buyer["B2B buyer"] --> API["Commerce API and customer authorization"]
    API --> Catalog["Catalog and Search"]
    API --> Pricing["Pricing"]
    API -->|"Check live stock"| Inventory["Inventory"]
    API --> Orders["Ordering"]
    API --> Fulfillment["Fulfillment"]
    subgraph Host["Single ASP.NET Core deployment"]
        API
        Catalog
        Pricing
        Orders -->|"Validate quote"| Pricing
        Orders -->|"Reserve warehouse stock"| Inventory
        Orders -->|"Order confirmed"| Outbox["Transactional outbox"]
        Fulfillment
        Integration["Enterprise integration worker"] -->|"Physical stock by warehouse"| Inventory
        Integration -->|"Product master"| Catalog
        Integration -->|"Standard prices and contract terms"| Pricing
        Integration --> Fulfillment
    end
    Host --- SQL[("Relational DB with module-owned schemas")]
    Catalog -->|"Index products and availability"| Search[("Product search projection")]
    Inventory -->|"Publish availability changes"| Catalog
    Outbox --> Broker["Message broker"]
    ERP["ERP"] -->|"Products, standard prices, and warehouse stock"| Broker
    Contracts["Contract system"] -->|"Published customer terms and quantity tiers"| Broker
    Inventory -.->|"Reserve if stock is shared"| Authority["ERP or shared allocation authority"]
    Broker --> Integration
    Broker -->|"Start fulfillment"| Fulfillment
```

Each module exposes application commands and queries and owns its domain rules and persistence. Other modules use those interfaces. Share the relational database for deployment simplicity while keeping table ownership explicit.

For a dedicated commerce stock pool, Ordering validates the quote and opens a local transaction. Inventory reserves all allocated stock rows through its module interface. Ordering persists the confirmed order, scoped submission outcome, and outbox event in the same transaction. Acquire locks in a consistent SKU and warehouse order, or use guarded updates with rollback, so concurrent requests cannot oversell. Publish fulfillment work after commit.

For shared stock, use a durable pending order and a stable reservation key at the external authority. Confirm after the authority reports success. Resume pending submissions by querying or replaying the same reservation, since the external call is outside the local database transaction.

Index ERP products and indicative availability asynchronously. Filter the search results by the customer's eligible assortment, then batch-fetch quotes for the displayed SKUs and requested quantities. Pricing evaluates ERP standard prices and published contract terms, including quantity tiers and promotion precedence. Keep quotes out of the shared product index and scope any price cache by customer, SKU, quantity, and applicable rule version or expiry.

The Azure baseline uses Container Apps, Azure SQL, Azure AI Search, and Service Bus. Use managed identity and trace each submission across the API, database, outbox, and worker.

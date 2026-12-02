# B2B commerce architecture review

**Status** Proposed architecture for team review.

**Recommendation** Begin with the modular monolith. Evaluate the microservice design when Inventory needs independent scaling, deployment, or failure isolation.

## Bounded contexts

- **Catalog and Search** index the ERP product master and filter discovery by the customer's eligible assortment. Warehouse availability in search is indicative and may lag.
- **Pricing** evaluates ERP standard prices against published customer agreements from the contract system, using requested quantities and promotion precedence. It returns a customer-scoped quote with an expiry. Ordering records the accepted unit prices, currency, and quote or contract version.
- **Inventory** calculates available-to-sell by SKU and warehouse from ERP stock and commitments. Commerce owns reservation for its dedicated stock pool. If channels share stock, Inventory routes reservation to the ERP or shared allocation authority.
- **Ordering** owns the order lifecycle, approval binding, and customer-scoped submission keys. An order can be confirmed only after Inventory succeeds.
- **Fulfillment** owns shipment and tracking status, integrating with the warehouse or carrier systems.
- **Enterprise Integration** translates external payloads into internal commands and events. Apply upstream changes idempotently using source event IDs and a supported versioning contract.

The reference implementation uses one stock pool for reservations. In production, allocate across warehouses when permitted and require the reservation authority to hold every selected SKU and warehouse allocation before confirmation. Fulfillment validates delivery dates against warehouse cutoffs and transit estimates.

Search returns eligible products and indicative stock. Commerce can then fetch customer-specific prices in a batch for the displayed SKUs and quantities. Pricing uses synchronized terms when the contract feed is sufficiently fresh. If the contract system owns price calculation or requires immediate changes, Pricing calls its authoritative API. Checkout validates the quote and reserves stock before confirming the order.

## Azure deployment architecture

This deployment is the proposed Azure baseline for the platform. Start with one Commerce app containing the bounded contexts. In the microservice variant, deploy Ordering and Inventory as separate apps behind the same gateway and give each service its own database.

```mermaid
flowchart LR
    Buyer["B2B buyer"] -->|"Sign in"| Entra["Microsoft Entra identity"]
    Buyer -->|"HTTPS and access token"| Gateway["Azure API Management"]
    ERP["ERP and contract system"] -->|"Product, stock, and contract updates"| Bus["Azure Service Bus"]

    subgraph Runtime["Azure Container Apps in a virtual network"]
        Commerce["Commerce API"]
        Assistant["Assistant API and approval handler"]
        Integration["Enterprise integration worker"]
        Rag["RAG upload and retrieval API"]
        Worker["Temporal .NET ingestion worker"]
    end

    Gateway --> Commerce
    Gateway --> Assistant
    Gateway -->|"Approved document upload"| Rag
    Assistant -->|"Scoped reads and approved submissions"| Commerce
    Assistant -->|"Retrieve authorized evidence"| Rag
    Commerce -->|"Transactions and outbox"| Sql[("Azure SQL")]
    Commerce -->|"Publish committed events via outbox relay"| Bus
    Bus --> Integration
    Integration -->|"Apply enterprise updates"| Commerce
    Integration -->|"Update catalog projection"| Catalog[("Azure AI Search catalog index")]
    Commerce --> Catalog

    Rag -->|"Store files and check source access"| Blob[("Azure Blob Storage")]
    Rag -->|"Document registry and access checks"| Sql
    Assistant -->|"Proposal and approval state"| Sql
    Rag -->|"Start ingestion workflow"| Temporal["Temporal Cloud"]
    Worker -->|"Poll task queue and report results"| Temporal
    Worker -->|"Read files and write chunk manifests"| Blob
    Worker -->|"Activate indexed revision"| Sql
    Worker -->|"Index document chunks"| Knowledge[("Azure AI Search knowledge index")]
    Rag -->|"Hybrid search with access filters"| Knowledge
    Worker -->|"Embed chunks"| Model["Azure OpenAI chat and embeddings"]
    Rag -->|"Embed search queries"| Model
    Assistant -->|"Run agent models"| Model
```

### Resources and responsibilities

- **Entry and identity.** Microsoft Entra issues buyer access tokens. API Management validates tokens, rate-limits requests, and routes them to the APIs. Each API checks customer membership and permissions. Select an API Management tier with virtual network connectivity to the Container Apps environment. Give only gateway-facing apps ingress reachable from that network. [API Management authentication](https://learn.microsoft.com/en-us/azure/api-management/authentication-authorization-overview) · [Container Apps ingress](https://learn.microsoft.com/azure/container-apps/ingress)
- **Compute and images.** Run the ASP.NET Core APIs, enterprise integration worker, and Temporal .NET worker on Azure Container Apps. Store images in Azure Container Registry. Keep at least one Temporal worker replica for continuous task polling. Temporal Cloud runs the workflow service as an external dependency.
- **Persistence.** Use Azure SQL for commerce transactions and idempotency records, assistant proposal and approval state, and the RAG document registry. The monolith can use module-owned schemas. Extracted services own their databases. Blob Storage holds approved Word and Excel revisions and chunk manifests.
- **Messaging and integration.** Service Bus carries ERP and contract updates and committed commerce events. The enterprise adapter bridges source APIs or feeds to the bus when those systems cannot publish directly. Temporal owns file processing and Activity retries.
- **Search and AI.** Azure AI Search hosts a product catalog index and a separate knowledge chunk index. Azure OpenAI provides chat and `text-embedding-3-small` deployments. Customer-specific pricing, live stock, and delivery estimates come from authorized commerce APIs.
- **Security and operations.** Use managed identities and least-privilege roles for Azure resources, Key Vault for credentials that still require secrets, and private endpoints and DNS for supported data services. Route external calls through controlled egress. Use Azure Monitor, Application Insights, and Log Analytics for traces, alerts, and operational logs. Keep PII and raw model context out of routine telemetry. [Container Apps architecture guidance](https://learn.microsoft.com/en-us/azure/well-architected/service-guides/azure-container-apps)

## Companion design documents

- [Modular monolith](modular-monolith.md)
- [Microservices](microservices.md)
- [Inventory reservation workflow](inventory-reservation.md)
- [RAG pipeline](rag-pipeline.md)
- [Agentic AI architecture](agentic-ai-architecture.md)
- [Office-order walkthrough and timeout recovery](assistant-and-recovery.md)

## Decisions to finalize

1. **ERP authority.** Confirm whether this platform can own all reservations or whether other channels can allocate the same physical stock independently. A shared allocation authority is required for a hard no-oversell guarantee across channels.
2. **Warehouse allocation.** Confirm whether split shipments are allowed and whether a partial allocation ever becomes a separate backorder. The reservation contract requires all requested lines to succeed as a unit.
3. **Order confirmation.** Decide whether confirmation can follow a local reservation or also requires ERP acknowledgement. Model the latter explicitly if required.
4. **Deployment.** Keep the monolith as the default. Extract a service when independent scaling, ownership, deployment, or failure isolation has measurable value.

## Reference implementation

The C# solution contains the Inventory library, its console verification runner, and separate Inventory and Ordering APIs. See the [service implementation guide](order-inventory-services.md) for local setup and the changes required for production.

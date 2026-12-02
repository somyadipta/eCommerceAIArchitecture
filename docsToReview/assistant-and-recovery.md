# AI assistant and order recovery

[Architecture review](architecture-review.md) · [Agentic AI architecture](agentic-ai-architecture.md) · [Word and Excel RAG pipeline](rag-pipeline.md)

This design covers the security boundaries for assistant requests and the recovery path when order confirmation commits but the response is lost.

## Secure orchestration

```mermaid
flowchart TB
    B["Buyer"] --> E["API entry: validate session and customer membership"]
    E -->|"Chat request"| P["PII boundary: minimize text and tokenize delivery details"]
    P --> C["Coordinator agent"]
    C <-->|"Typed brief and cited candidates"| A["Product Advisor agent"]
    C <-->|"Filtered context and proposed actions"| M["Language model"]
    A <-->|"Filtered passages and candidate research"| M
    C --> T["Read tool policy: allowlist, schema, customer scope, limits"]
    A --> T
    T <-->|"Authorized retrieval and catalog reads"| R["Knowledge Retrieval and Catalog"]
    T <-->|"Authorized live reads"| L["Pricing, Inventory, and Fulfillment"]
    T -->|"Filter results before model use"| P
    C -->|"Save validated proposal"| S[("Encrypted proposal and submission state")]
    C -->|"Show proposal for review"| B
    E -->|"Explicit approval request"| H["Approval handler: purchase permission and exact version"]
    H <-->|"Verify proposal and persist submission key"| S
    H -->|"Submit or check status"| O["Ordering API: enforce customer scope"]
    O -->|"Reserve before confirmation"| I["Inventory service"]
    T --> AU[("Redacted audit log")]
    H --> AU
    O --> AU
```

- **Authenticate and authorize.** The API validates the buyer's session and derives customer scope from verified membership. The application carries that scope out of band from model prompts and tool arguments. Each service authenticates its caller and enforces the relevant customer permissions, including document access in Knowledge Retrieval and purchase permission in Ordering.
- **Minimize PII.** Keep full delivery addresses and contacts in authorized commerce storage. Use a saved destination reference in model-visible state. Fulfillment resolves it server-side and returns only the details needed for the proposal. Remove unnecessary PII and secrets from chat text, retrieved passages, and tool results before model use. Keep tokens, addresses, and raw payloads out of routine logs.
- **Constrain model actions.** The Coordinator and Product Advisor can request only approved read tools. Validate tool schemas, apply call limits and deadlines, and treat retrieved text and tool results as untrusted evidence. Application code validates proposal lines against service results before saving. The approval handler alone holds the permission needed to submit orders.
- **Bind approval and audit the outcome.** Verify the buyer's purchase permission and approval of the exact stored proposal version. Bind the submission key to that approval. If a material price, quantity, or delivery detail changes, request fresh approval. Record correlation IDs, tool names, policy decisions, proposal version, approval, and outcome in a restricted audit log.

## Example purchase flow and timeout recovery

```mermaid
sequenceDiagram
    actor Buyer
    participant API as Authenticated Assistant API
    participant Coord as Coordinator agent
    participant Advisor as Product Advisor agent
    participant Research as Catalog and Knowledge Retrieval
    participant Pricing
    participant Inventory
    participant Fulfillment
    participant Approval as Approval handler
    participant Orders as Ordering API

    Buyer->>API: Equip a 500-person office by Friday
    API->>Coord: Validated buyer scope and minimized request
    Coord->>Advisor: Research products against the requirements
    Advisor->>Research: Find eligible SKUs and retrieve supporting evidence
    Research-->>Advisor: Eligible products and Word or Excel citations
    Advisor-->>Coord: Cited candidates and suitability rationale
    par Price the selected quantities
        Coord->>Pricing: QuoteProducts
        Pricing-->>Coord: Negotiated quote and expiry
    and Find available warehouse stock
        Coord->>Inventory: GetAvailability
        Inventory-->>Coord: Sellable quantities by warehouse
    end
    Coord->>Fulfillment: EstimateDelivery using warehouse options and destination reference
    Fulfillment-->>Coord: Options that can arrive by Friday
    Coord->>Coord: Validate and save the versioned proposal
    Coord-->>API: Proposal with quote, delivery estimate, and citations
    API-->>Buyer: Show proposal for review
    Buyer->>API: Approve the exact proposal version
    API->>Approval: Verified buyer identity and explicit approval
    Approval->>Approval: Check purchase permission and persist stable submission key
    Approval->>Orders: SubmitApprovedOrder with approved proposal and key
    Orders->>Orders: Revalidate the quote and persist submission state
    Orders->>Inventory: Reserve stock with stable reservation key
    Inventory-->>Orders: Reservation succeeded
    Orders->>Orders: Commit confirmed order and submission outcome
    Orders--xApproval: Response times out after commit
    Approval-->>Buyer: Show pending confirmation
    Approval->>Orders: GetSubmissionStatus with the same scoped key
    Orders-->>Approval: Return existing confirmed order
    Approval-->>Buyer: Show order reference
```

If the status is still uncertain, keep the submission pending and let a durable reconciliation job check again. Replay the **identical submission with the same customer-scoped key** when needed. Ordering returns the stored outcome if it already committed. If an external system also has an uncertain outcome, look up the order using its stable external reference. Escalate for reconciliation when the external system offers neither a reliable lookup nor idempotent creation.

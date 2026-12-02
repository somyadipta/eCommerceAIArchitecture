# Agentic AI architecture

The proposed design uses **one C# Coordinator agent** to manage the conversation and delegate product research to a **Product Advisor agent**. The Coordinator calls Pricing, Inventory, and Fulfillment through typed tools, saves proposal state, and presents results for approval. Each service owns its business rules.

```mermaid
flowchart TB
    B["Signed-in buyer"] --> O["Coordinator agent"]
    O <-->|"Research brief and cited candidates"| P["Product Advisor agent"]
    P -->|"SearchKnowledge"| K["Knowledge Retrieval API"]
    K --> I[("Word and Excel RAG index")]
    P -->|"SearchEligibleProducts"| C["Catalog service"]
    O -->|"QuoteProducts"| Q["Pricing service"]
    O -->|"GetAvailability"| V["Inventory service"]
    O -->|"EstimateDelivery using warehouse options"| F["Fulfillment service"]
    O --> S[("Workflow state and versioned proposal")]
    O -->|"Show proposal"| B
    B -->|"Approve exact version"| A["Application approval handler"]
    A -->|"Verify approval against stored proposal"| S
    A -->|"SubmitApprovedOrder or GetSubmissionStatus"| X["Ordering service"]
    X -->|"Reserve before confirmation"| V
```

## Tools and service owners

- **Knowledge Retrieval API** exposes `SearchKnowledge(question, sku?)` to the Product Advisor. It retrieves product specs and purchasing policies with citations from the [Word and Excel RAG pipeline](rag-pipeline.md).
- **Catalog** exposes `SearchEligibleProducts(requirements)` to the Product Advisor. It returns SKUs and variants the buyer can purchase from the ERP-backed product index.
- **Pricing** exposes `QuoteProducts(items)` to the Coordinator. It applies contract terms and quantity tiers and returns a quote ID, line prices, currency, and expiry.
- **Inventory** exposes `GetAvailability(items)` to the Coordinator. It returns sellable quantities by warehouse and an as-of timestamp. Ordering calls Inventory for the actual reservation.
- **Fulfillment** exposes `EstimateDelivery(items, destination, targetDate, warehouseOptions)` to the Coordinator. It returns delivery options based on warehouse cutoffs and transit times.
- **Ordering** exposes `SubmitApprovedOrder` and `GetSubmissionStatus` to the authenticated approval handler. The handler uses a stable request key for submission and reconciliation.

The Product Advisor returns structured candidates with SKU, variant, suitability rationale, and citations. The Coordinator owns the buyer conversation and proposal. If split shipments later require comparing several warehouse combinations, a Delivery Planner agent can coordinate Inventory and Fulfillment. The initial design uses direct tools for those steps.

## How orchestration works

1. **Understand the request.** For “Equip a 500-person office by Friday,” capture the items, quantities, delivery destination, and deadline. Ask for missing details when they affect the proposal.
2. **Delegate product research.** Send the requirements to the Product Advisor. It searches eligible products and gathers cited evidence for the candidates it returns.
3. **Price and plan delivery.** Once SKUs and quantities are known, call Pricing and Inventory in parallel. Pass the warehouse options to Fulfillment to check which can arrive by Friday.
4. **Prepare a proposal.** Save the selected items, quote, proposed delivery, and citations under a proposal version. The application stores workflow state so another chat turn can resume it. Use a bounded tool loop and flag missing results if an API fails.
5. **Wait for approval.** Verify the buyer's purchase permission and approval of that exact version. The application submits through Ordering, which revalidates the quote and reserves stock before confirmation. Ask for fresh approval if material details change.
6. **Track the outcome.** Log tool calls, approval, and the order result. If submission times out, check status or replay the submission with the same request key. See the [office-order walkthrough](assistant-and-recovery.md).

Every tool receives its customer scope from verified application identity. Tool schemas validate inputs, and the commerce APIs enforce authorization. The model's tool list contains retrieval and live read operations. Order submission belongs to the approval handler.

## Function calling and MCP

- **Function calling connects a model to its host application.** The app gives the model tool names and JSON argument schemas. The model can request a call such as `QuoteProducts(items)`. The app validates the arguments, derives customer scope from the signed-in user, invokes the handler, and sends the result back to the model. [Function calling guide](https://developers.openai.com/api/docs/guides/function-calling)
- **MCP connects the orchestrator to a tool server.** The orchestrator is the MCP host and uses a client to connect to a server. After initialization, it can discover tools with `tools/list` and invoke an allowed tool with `tools/call`. MCP exchanges JSON-RPC messages over stdio for a local process or Streamable HTTP for a remote server. The server still needs its own authorization checks. [MCP client flow](https://ts.sdk.modelcontextprotocol.io/client) · [MCP C# transports](https://csharp.sdk.modelcontextprotocol.io/v2/concepts/transports/transports.html)
- **They can work together.** The model requests `QuoteProducts` through function calling. The dispatcher can route that request to a local C# handler or invoke an MCP tool. The tool calls the same Pricing API in either case.
- **Agent handoff is a typed application call.** The Coordinator sends a research brief to the Product Advisor through a C# interface and receives a structured result. MCP is optional for service tools used by either agent.

**Proposed initial implementation.** Use local C# function handlers and HTTPS calls to commerce APIs. Consider an MCP adapter if multiple assistants need to reuse the same tool server. Keep approval, workflow state, and recovery in the application in both designs.

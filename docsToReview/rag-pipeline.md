# RAG pipeline for Word and Excel

The proposed retrieval pipeline indexes approved Word product sheets and purchasing policies, along with Excel specifications and compatibility matrices. The assistant cites these documents for product facts. Negotiated prices, live stock, and delivery promises come from commerce APIs.

## 1. Ingestion and indexing

```mermaid
flowchart LR
    Upload["Approved DOCX or XLSX version"] --> Intake["Upload API: register revision and start workflow"]
    Intake --> Blob[("Blob Storage: source files and chunk manifests")]
    Intake --> Temporal["Temporal Service: IngestDocument workflow"]
    Temporal --> Queue["Temporal task queue: rag-ingestion"]
    Worker["Temporal .NET Worker"] -->|"Polls for workflow and activity tasks"| Queue
    Worker -->|"Activities read and write artifacts"| Blob
    Worker --> Word["DOCX: headings, paragraphs, and tables"]
    Worker --> Excel["XLSX: sheets, tables, and typed cells"]
    Word --> WordChunks["Section or table row group"]
    Excel --> ExcelChunks["SKU row or related row group"]
    WordChunks --> Validate["Validate and attach source references"]
    ExcelChunks --> Validate
    Validate --> Embed["Azure OpenAI: text-embedding-3-small"]
    Embed --> Index[("Azure AI Search: text, vectors, and filters")]
    Worker <--> Registry[("Azure SQL: versions, permissions, and job status")]
    Index --> Publish["After all chunks succeed, activate revision in SQL"]
```

1. Save the approved file in **Azure Blob Storage**. Register its document ID, revision, checksum, and access scope in **Azure SQL**. Start a Temporal workflow with a stable ID derived from the document ID and revision. A SQL reconciliation job retries starts for registered revisions if the API crashes or the start response is lost. Use the same workflow ID on those retries.
2. A **Temporal .NET Worker** polls the `rag-ingestion` task queue and runs the workflow and its Activities. The workflow schedules **Parse and Chunk → Embed and Index → Activate Revision**. The parse Activity opens each file read-only using the **Open XML SDK** and applies the Word or Excel rules below. It writes a chunk manifest to Blob Storage and returns a reference. Keep file bytes, passages, and vectors out of workflow history by passing IDs and artifact references between Activities. [Temporal .NET SDK guide](https://docs.temporal.io/develop/dotnet)
3. Validate that each chunk has usable content and a source location. Generate an embedding using **Azure OpenAI `text-embedding-3-small`**, with **1,536 dimensions** and cosine similarity in the index. Embed queries with the same model and dimensions. [Azure OpenAI embedding configuration](https://learn.microsoft.com/azure/search/cognitive-search-skill-azure-openai-embedding)
4. Upsert chunks to **Azure AI Search** using stable IDs derived from the document revision and chunk location. Verify all expected chunks were indexed before marking the revision active in SQL. Use a conditional update so a slower workflow cannot replace a newer active revision. Remove superseded chunks after activation. The Retrieval API checks the active revision in SQL before sharing any passage with the model.

**Recovery.** Keep external I/O in Activities so workflow code stays replayable. Set Activity timeouts and bounded retries for transient Blob, embedding, and search failures. Heartbeat long-running batch Activities and record batch progress so they can resume. Make writes idempotent because an Activity can retry after a write succeeds. Route invalid documents and exhausted retries to review while keeping the previous approved revision available.

## 2. How Word is processed

- **Parse.** Read Word body blocks in document order so tables remain associated with their heading, caption, and surrounding text. Walk table rows and cells explicitly. Resolve merged cells, multi-row headings, units, and referenced notes before building text for search. Flag critical tables for review if the header or footnote cannot be mapped reliably. [Open XML SDK Word table documentation](https://learn.microsoft.com/en-us/office/open-xml/word/working-with-wordprocessingml-tables)
- **Chunk prose by section.** Keep headings with their paragraphs, policy exceptions with their rule, and warnings with their procedure. The proposed baseline splits oversized prose at paragraph boundaries into 300–500 tokens with about 50 tokens of overlap. Keep short sections intact.
- **Chunk a table by meaning.** For product specs, group rows by SKU, variant, and spec group. Repeat the effective column headers, units, and applicable notes in each chunk. A small table can stay together if every row describes the same item and topic.
- **Cite by document structure.** Store the revision, section heading, table caption or ordinal, and row reference. Use a page number only if a paginated copy has been verified.

**Example chunk.** “DISP-230 · Electrical specifications · Supply voltage: 220–240 V AC, 50 Hz · Current: 10 A · Footnote 2: dedicated circuit required for this variant.” Cite *Dispenser Spec Sheet, rev. 4, Electrical Specifications, Table 2, DISP-230 row and footnote 2*.

## 3. How Excel is processed

- **Parse.** Start with approved sheets and Excel Tables or explicitly configured ranges. Resolve shared strings and read typed values using cell styles where relevant, such as dates and percentages. Preserve identifiers such as a SKU with leading zeroes according to the source mapping. Require an approved saved value for formula cells used as evidence. Flag missing or unverified formula results for review. [Open XML SDK Excel tables](https://learn.microsoft.com/en-us/office/open-xml/spreadsheet/working-with-tables) · [Shared strings](https://learn.microsoft.com/en-us/office/open-xml/spreadsheet/working-with-the-shared-string-table)
- **Chunk by row or business key.** Use one chunk per SKU or variant for a spec table. Group related rows for a compatibility matrix when they share a SKU and topic. Include the sheet or table name and render each field as “header: value with unit”. Repeat the headers in every chunk. Keep complete rows and split wide records by related columns while retaining the SKU.
- **Cite by exact cell range.** Store the workbook revision, worksheet, and source range. Preserve exact identifiers as filterable fields and include them in the searchable text.

**Example chunk.** “DISP-230 · Compatibility · Filter cartridge: FILTER-7 · Adapter required: No.” Cite *Dispenser Compatibility, rev. 2, Compatibility!A12:D12*.

## 4. Where data lives

- **Blob Storage** holds versioned source files for reprocessing and authorized citation links.
- **Azure SQL** holds document ownership and permissions, revision status, job status, and ingestion provenance.
- **Azure AI Search** holds a rebuildable chunk index. Each record stores text, embedding, document and chunk IDs, access scope, SKU or variant, and a Word or Excel source locator. The product discovery index remains separate because its results represent products.

## 5. Retrieval and answer generation

```mermaid
flowchart LR
    Buyer["Buyer question"] --> API["ASP.NET Core Retrieval API"]
    API --> Query["Derive access scope and embed the question"]
    Query --> Search["Azure AI Search: filtered keyword and vector search"]
    Search --> Select["Rerank and select relevant chunks"]
    Select --> Check["Recheck access and active revision in Azure SQL"]
    Check --> Model["Azure OpenAI chat model"]
    Model --> Answer["Answer with Word or Excel citations"]
```

1. Authenticate the buyer and derive access scope server-side. If the question names a known SKU or variant, use it as an exact filter.
2. Use **hybrid search**. Keyword search helps match SKUs, exact values, and part numbers. Vector search helps match questions such as “Will this dispenser work on a standard outlet?” Rerank and select the most relevant chunks. [Azure AI Search hybrid queries](https://learn.microsoft.com/en-us/azure/search/hybrid-search-how-to-query)
3. Check each result against current permissions and the active revision in Azure SQL. Pass only verified chunks and their citation references to the **Azure OpenAI chat model**. If the Word and Excel sources conflict or lack a critical value, report the gap. The citation endpoint also checks authorization before opening the source.
4. Return the answer with citations to the actual Word section and table row or Excel sheet and cell range. A compatibility question can cite Excel, while the electrical requirements can cite Word in the same answer.

**Implementation stack.** Use ASP.NET Core for upload and retrieval, the Temporal .NET SDK for the ingestion client, Workflow, and Worker, and Open XML SDK for Word and Excel parsing. Use Azure Blob Storage for files and manifests, Azure OpenAI for embeddings and answer generation, Azure AI Search for retrieval, and Azure SQL for the registry. The [agent orchestrator](agentic-ai-architecture.md) can call the Retrieval API as a read tool.

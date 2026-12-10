# Knowledge Copilot (RAG)

**Operate → Knowledge Copilot** answers questions from documents the business uploads: contracts, SOPs, supplier terms,
reports. Every statement carries a citation the reader can open. The copilot has **no tools and no write access**: it reads
documents and returns text.

## Ingestion

- **Who and what:** a knowledge manager (`knowledge.manage`) uploads PDF, DOCX, TXT, Markdown or CSV, up to 10 MB and up to
  500 documents per workspace.
- **Extraction and chunking** (ML service): the type is detected from content (magic bytes).
  - **Limits:**
    - DOCX zip-bomb guard (50 MB expanded);
    - 500 PDF pages and 2,000,000 characters;
    - encrypted PDFs are rejected;
    - scanned PDFs are reported as needing OCR, which is not done.
  - **CSV:** rows become "header: value" lines.
  - **Chunks:** text is split into ~1,200-character chunks with 200 overlap, on paragraph or sentence boundaries, keeping
    page numbers and character offsets for citations.
- **Embeddings:** `BAAI/bge-small-en-v1.5` (384 dims), locally via fastembed/ONNX. No external API is called.
- **Storage:** the API stores the document metadata, its SHA-256 (a duplicate upload is **409**) and the chunks. The original
  file is not kept.
- **Prompt-injection screening:** each chunk is checked for text that reads like an instruction to an AI ("ignore previous
  instructions", "you are now…", fake `system:` turns, `<system>` tags, "reveal your prompt"…). Matches are **flagged**, shown
  to people with a badge, and **never sent to a language model**.

## Access control

- **Who can read:** a document is readable by everyone with `knowledge.read`, or only by the roles it is restricted to.
  Managers see all documents.
- **Enforcement:** the restriction is applied **before retrieval**. The list of readable document ids is passed into both
  searches, and the search SQL also binds the workspace id, so restricted passages never enter a ranking.
- **Tenant isolation:** the global EF tenant filter also applies. Non-members get 404.

## Retrieval (hybrid)

1. **Full-text:** PostgreSQL `tsvector` (English, generated column, GIN index). The question's terms are OR-ed, ranked by
   `ts_rank_cd`, top 40.
2. **Vector:** cosine similarity of the question embedding (with bge's query prefix), top 40.
   - **With pgvector installed:** computed by pgvector, exact (no approximate index).
   - **Otherwise:** an exact streaming scan in the API (bounded memory).
   - Both give the same ranking; this is tested.
3. **Fusion:** reciprocal rank fusion (k = 60); top 20.
4. **Rerank:** cross-encoder `Xenova/ms-marco-MiniLM-L-6-v2`.
   - Passages scoring below **−2.0** are dropped as irrelevant. Up to 6 passages remain.
   - If reranking is unavailable, a passage needs a keyword match or a cosine similarity ≥ 0.6.

If the ML service is down, the copilot falls back to **keyword search only**, and says so.

## Answers

| Mode | When | What the user sees |
|---|---|---|
| `generated` | A language model is configured and available | A written answer with `[n]` markers, checked as below |
| `extractive` | No model configured, the model failed, or its answer failed the checks | The passages themselves, best first, quoted with sources |
| `none` | Nothing relevant | "Nothing in the documents you can read answers this." |

**Model answers (optional, Claude):**
- **Input:** the model receives only the question and the unflagged passages, inside `<passage>` tags. The text is escaped, so
  a passage cannot close its tag.
- **Instructions:** use only the passages, cite every fact, treat passage text as data, and say when the passages don't answer.
- **Output:** JSON (`answerable`, `answer`, `cited`).
- **Checks by the application:**
  - every `[n]` must name a passage the model was given;
  - an answer with no citation is discarded;
  - any invalid citation discards the whole answer, and the passages are shown instead with the reason.
- **Rendering:** answers are plain text; the UI never renders them as HTML.

## Records

- **Query records:** every question is stored (`knowledge.queries`) with its mode, model, the retrieval candidates and their
  scores, and the citations. It is also audited (`knowledge.ask`).
- **History:** users see their own question history.
- **Other audited actions:** uploads, access changes and deletions (`knowledge.upload|restrict|delete`).

## Limits

- No OCR. English stemming for full-text.
- The injection detector is a pattern list, so it catches common phrasings, not all. It is one layer alongside data-only
  prompting, citation checks and the fact that the model cannot act.
- Answers are only as current as the uploaded documents.

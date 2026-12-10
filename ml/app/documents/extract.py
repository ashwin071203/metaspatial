"""Text extraction and chunking for uploaded documents.

Uploads are untrusted. Limits: 10 MB per file, 500 PDF pages, 2,000,000 extracted characters, and DOCX archives must
not expand beyond 50 MB (zip-bomb guard). The file type is decided from its content (magic bytes), not only its name.
"""

from __future__ import annotations

import csv
import io
import re
import zipfile

MAX_BYTES = 10 * 1024 * 1024
MAX_PAGES = 500
MAX_CHARS = 2_000_000
MAX_DOCX_EXPANDED = 50 * 1024 * 1024

CHUNK_CHARS = 1200
CHUNK_OVERLAP = 200


class ExtractionError(ValueError):
    pass


def sniff(data: bytes, filename: str) -> str:
    name = filename.lower()
    if data[:5] == b"%PDF-":
        return "pdf"
    if data[:4] == b"PK\x03\x04":
        if name.endswith(".docx"):
            return "docx"
        raise ExtractionError("Only .docx archives are accepted.")
    if name.endswith((".pdf", ".docx")):
        raise ExtractionError("The file content does not match its extension.")
    if b"\x00" in data[:4096]:
        raise ExtractionError("Binary files are not accepted.")
    if name.endswith(".csv"):
        return "csv"
    if name.endswith((".md", ".markdown")):
        return "markdown"
    if name.endswith(".txt"):
        return "text"
    raise ExtractionError("Unsupported file type. Upload PDF, DOCX, TXT, Markdown or CSV.")


def extract(data: bytes, filename: str) -> dict:
    """Returns {"kind", "pages": [{"page": n|None, "text": str}], "warnings": [...]}."""
    if len(data) == 0:
        raise ExtractionError("The file is empty.")
    if len(data) > MAX_BYTES:
        raise ExtractionError(f"The file is larger than {MAX_BYTES // (1024 * 1024)} MB.")
    kind = sniff(data, filename)
    warnings: list[str] = []
    if kind == "pdf":
        pages = _pdf(data, warnings)
    elif kind == "docx":
        pages = _docx(data)
    elif kind == "csv":
        pages = _csv(data, warnings)
    else:
        pages = [{"page": None, "text": _decode(data)}]
    total = 0
    kept = []
    for p in pages:
        text = _clean(p["text"])
        if not text:
            continue
        if total + len(text) > MAX_CHARS:
            warnings.append(f"Text beyond {MAX_CHARS:,} characters was not indexed.")
            text = text[: MAX_CHARS - total]
        kept.append({"page": p["page"], "text": text})
        total += len(text)
        if total >= MAX_CHARS:
            break
    if not kept:
        raise ExtractionError("No text could be extracted. Scanned PDFs need OCR, which this service does not do.")
    return {"kind": kind, "pages": kept, "warnings": warnings, "characters": total}


def _decode(data: bytes) -> str:
    for enc in ("utf-8-sig", "utf-16"):
        try:
            return data.decode(enc)
        except UnicodeDecodeError:
            continue
    return data.decode("latin-1")


def _clean(text: str) -> str:
    text = text.replace("\x00", "")
    text = re.sub(r"[ \t\f\v]+", " ", text)
    text = re.sub(r"\n{3,}", "\n\n", text)
    return text.strip()


def _pdf(data: bytes, warnings: list[str]) -> list[dict]:
    from pypdf import PdfReader

    try:
        reader = PdfReader(io.BytesIO(data))
        if reader.is_encrypted:
            raise ExtractionError("Encrypted PDFs are not accepted.")
        pages = []
        for i, page in enumerate(reader.pages):
            if i >= MAX_PAGES:
                warnings.append(f"Only the first {MAX_PAGES} pages were indexed.")
                break
            pages.append({"page": i + 1, "text": page.extract_text() or ""})
        return pages
    except ExtractionError:
        raise
    except Exception as exc:
        raise ExtractionError(f"The PDF could not be read: {type(exc).__name__}.") from exc


def _docx(data: bytes) -> list[dict]:
    try:
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            if sum(i.file_size for i in z.infolist()) > MAX_DOCX_EXPANDED:
                raise ExtractionError("The DOCX expands to more than 50 MB.")
            if "word/document.xml" not in z.namelist():
                raise ExtractionError("This archive is not a Word document.")
        from docx import Document

        doc = Document(io.BytesIO(data))
        parts = [p.text for p in doc.paragraphs]
        for table in doc.tables:
            for row in table.rows:
                parts.append(" | ".join(c.text for c in row.cells))
        return [{"page": None, "text": "\n".join(parts)}]
    except ExtractionError:
        raise
    except Exception as exc:
        raise ExtractionError(f"The DOCX could not be read: {type(exc).__name__}.") from exc


def _csv(data: bytes, warnings: list[str]) -> list[dict]:
    """Rows become 'header: value' lines so that each chunk stays readable on its own."""
    text = _decode(data)
    reader = csv.reader(io.StringIO(text))
    try:
        header = next(reader)
    except StopIteration:
        return []
    lines = []
    for n, row in enumerate(reader, start=2):
        if n > 20_000:
            warnings.append("Only the first 20,000 rows were indexed.")
            break
        lines.append(f"Row {n}: " + "; ".join(f"{h.strip()}: {v.strip()}" for h, v in zip(header, row) if v.strip()))
    return [{"page": None, "text": "\n".join(lines)}]


def chunk(pages: list[dict], size: int = CHUNK_CHARS, overlap: int = CHUNK_OVERLAP) -> list[dict]:
    """Splits page text into overlapping chunks on paragraph or sentence boundaries where possible.

    Each chunk keeps its page number and character offsets within the page, so citations can point at the source.
    """
    chunks = []
    for p in pages:
        text = p["text"]
        start = 0
        while start < len(text):
            end = min(len(text), start + size)
            if end < len(text):
                window = text[start:end]
                cut = max(window.rfind("\n\n"), window.rfind(". "), window.rfind("\n"))
                if cut > size // 2:
                    end = start + cut + 1
            piece = text[start:end].strip()
            if piece:
                chunks.append({"index": len(chunks), "page": p["page"], "start": start, "end": end, "text": piece})
            if end >= len(text):
                break
            start = max(end - overlap, start + 1)
    return chunks

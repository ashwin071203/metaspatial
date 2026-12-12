"""METASPATIAL ML and optimisation service.

Internal only: it is not published outside the container network, and every /v1 route requires the shared internal
token (``X-Internal-Token``), compared in constant time. It holds no database credentials and never writes business
data; the .NET API sends it the data and stores what it returns.
"""

from __future__ import annotations

import asyncio
import hmac
import logging
import os
import time

from fastapi import Depends, FastAPI, File, Form, HTTPException, Request, UploadFile
from fastapi.responses import JSONResponse

from . import __version__
from .documents import embed as embedding
from .documents.extract import MAX_BYTES, ExtractionError, chunk, extract
from .forecasting.models import MODEL_VERSION, REGISTRY
from .forecasting.service import run_forecast
from .optimization.common import ValidationError
from .optimization.logistics import optimise_logistics
from .optimization.procurement import optimise_procurement
from .optimization.transfers import optimise_transfers
from .schemas import EmbedRequest, ForecastRequest, LogisticsRequest, ProcurementRequest, RerankRequest, TransferRequest

log = logging.getLogger("metaspatial.ml")
logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s %(message)s")

TOKEN = os.environ.get("ML_INTERNAL_TOKEN", "")
MAX_JSON_BYTES = 32 * 1024 * 1024

# Requests computed at once. Unlimited by default; a small host (e.g. 512 MB) sets ML_MAX_CONCURRENT=1 so requests queue
# instead of each allocating model working memory at the same time.
MAX_CONCURRENT = int(os.environ.get("ML_MAX_CONCURRENT", "0") or 0)
_compute = asyncio.Semaphore(MAX_CONCURRENT) if MAX_CONCURRENT > 0 else None

app = FastAPI(title="METASPATIAL ML service", version=__version__, docs_url=None, redoc_url=None, openapi_url=None)


@app.middleware("http")
async def limit_and_time(request: Request, call_next):
    length = request.headers.get("content-length")
    if length and int(length) > MAX_JSON_BYTES + MAX_BYTES:
        return JSONResponse({"detail": "Request body too large."}, status_code=413)
    started = time.perf_counter()
    if _compute is not None and request.url.path.startswith("/v1/"):
        async with _compute:
            response = await call_next(request)
    else:
        response = await call_next(request)
    log.info("%s %s %s %.0fms", request.method, request.url.path, response.status_code, (time.perf_counter() - started) * 1000)
    return response


def authorised(request: Request) -> None:
    if len(TOKEN) < 24:
        raise HTTPException(503, "The ML service has no internal token configured (ML_INTERNAL_TOKEN, 24+ characters).")
    supplied = request.headers.get("X-Internal-Token", "")
    if not hmac.compare_digest(supplied.encode(), TOKEN.encode()):
        raise HTTPException(401, "Invalid internal token.")


@app.exception_handler(ValidationError)
async def validation_error(_: Request, exc: ValidationError):
    return JSONResponse({"detail": "The request is not valid.", "problems": exc.problems}, status_code=422)


@app.exception_handler(ExtractionError)
async def extraction_error(_: Request, exc: ExtractionError):
    return JSONResponse({"detail": str(exc)}, status_code=422)


@app.get("/health")
def health() -> dict:
    """Liveness only. Reveals nothing about configuration."""
    return {"status": "ok"}


@app.get("/v1/info", dependencies=[Depends(authorised)])
def info() -> dict:
    return {
        "service_version": __version__,
        "forecast_model_version": MODEL_VERSION,
        "forecast_models": [{"key": k, "label": c.label, "min_history_days": c.min_history, "attribution": c.supports_attribution}
                            for k, c in REGISTRY.items()],
        "optimisers": ["transfers", "procurement", "logistics"],
        "solver": "OR-Tools CP-SAT",
        "embedding_model": embedding.MODEL_NAME,
        "embedding_dimensions": embedding.DIMENSIONS,
    }


@app.post("/v1/forecast", dependencies=[Depends(authorised)])
def forecast(req: ForecastRequest) -> dict:
    try:
        return run_forecast(req.model_dump())
    except ValueError as exc:
        raise ValidationError([str(exc)]) from exc


def _with_full_coverage_alternative(solve, payload: dict) -> dict:
    """The main (economic) plan, plus the cheapest plan that covers every need, when the main plan leaves some uncovered."""
    result = solve(payload)
    result["alternatives"] = []
    if payload.get("include_alternatives") and not payload.get("require_full_coverage") and result.get("proven_optimal") is not None:
        uncovered = result.get("shortages") or result.get("shortfall") or []
        if uncovered:
            alt = solve({**payload, "require_full_coverage": True})
            result["alternatives"].append({
                "key": "full_coverage",
                "title": "Cover every need",
                "status": alt["status"],
                "total_cost": alt.get("total_cost"),
                "detail": alt.get("explanation") or "; ".join(alt.get("infeasibility") or []),
                "result": alt if alt["status"] in ("OPTIMAL", "FEASIBLE") else None,
                "infeasibility": alt.get("infeasibility"),
            })
    return result


@app.post("/v1/optimize/transfers", dependencies=[Depends(authorised)])
def transfers(req: TransferRequest) -> dict:
    return _with_full_coverage_alternative(optimise_transfers, req.model_dump(by_alias=True))


@app.post("/v1/optimize/procurement", dependencies=[Depends(authorised)])
def procurement(req: ProcurementRequest) -> dict:
    return _with_full_coverage_alternative(optimise_procurement, req.model_dump())


@app.post("/v1/optimize/logistics", dependencies=[Depends(authorised)])
def logistics(req: LogisticsRequest) -> dict:
    payload = req.model_dump(by_alias=True)
    result = optimise_logistics(payload)
    result["alternatives"] = []
    if payload["include_alternatives"] and result.get("trips"):
        # Next-best assignment: forbid the chosen request → truck pairs and solve again.
        excluded = [[rid, t["vehicle_id"]] for t in result["trips"] for rid in t["request_ids"]]
        alt = optimise_logistics({**payload, "exclude_assignments": excluded})
        result["alternatives"].append({
            "key": "different_trucks", "title": "Alternative assignment (no request on the same truck)",
            "status": alt["status"], "transport_cost": alt.get("transport_cost"), "result": alt if alt.get("trips") else None,
            "detail": alt.get("explanation") or "No alternative assignment exists.",
        })
    return result


@app.post("/v1/documents/extract", dependencies=[Depends(authorised)])
async def documents_extract(file: UploadFile = File(...), filename: str = Form(...)) -> dict:
    data = await file.read(MAX_BYTES + 1)
    result = extract(data, filename)
    chunks = chunk(result["pages"])
    vectors = embedding.embed([c["text"] for c in chunks]) if chunks else []
    for c, v in zip(chunks, vectors):
        c["embedding"] = v
    return {"kind": result["kind"], "characters": result["characters"], "warnings": result["warnings"], "chunks": chunks,
            "embedding_model": embedding.MODEL_NAME, "dimensions": embedding.DIMENSIONS}


@app.post("/v1/embed", dependencies=[Depends(authorised)])
def embed(req: EmbedRequest) -> dict:
    return {"model": embedding.MODEL_NAME, "dimensions": embedding.DIMENSIONS, "vectors": embedding.embed(req.texts, query=req.query)}


@app.post("/v1/rerank", dependencies=[Depends(authorised)])
def rerank(req: RerankRequest) -> dict:
    from .documents.rerank import MODEL_NAME, scores

    return {"model": MODEL_NAME, "scores": scores(req.query, req.passages)}

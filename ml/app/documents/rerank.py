"""Cross-encoder reranking (local, ONNX via fastembed). Scores a query against each candidate passage jointly, which
orders close candidates better than vector similarity alone."""

from __future__ import annotations

import os
import threading

MODEL_NAME = os.environ.get("RERANK_MODEL", "Xenova/ms-marco-MiniLM-L-6-v2")
# Passages scored per model call (fastembed's default is 64). Small hosts (e.g. 512 MB) set ML_RERANK_BATCH=4.
BATCH = max(1, int(os.environ.get("ML_RERANK_BATCH", "64")))
_model = None
_lock = threading.Lock()


def _get():
    global _model
    with _lock:
        if _model is None:
            from fastembed.rerank.cross_encoder import TextCrossEncoder

            _model = TextCrossEncoder(model_name=MODEL_NAME, cache_dir=os.environ.get("FASTEMBED_CACHE_PATH"))
        return _model


def scores(query: str, passages: list[str]) -> list[float]:
    return [round(float(s), 6) for s in _get().rerank(query, passages, batch_size=BATCH)]

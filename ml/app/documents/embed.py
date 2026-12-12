"""Local sentence embeddings (no external API). Model: BAAI/bge-small-en-v1.5 through fastembed (ONNX, CPU), 384 dimensions,
downloaded when the image is built so the service runs offline.
"""

from __future__ import annotations

import os
import threading

MODEL_NAME = os.environ.get("EMBEDDING_MODEL", "BAAI/bge-small-en-v1.5")
DIMENSIONS = 384
QUERY_PREFIX = "Represent this sentence for searching relevant passages: "
# Texts per model call. The model's working memory grows steeply with the batch, so small hosts (e.g. 512 MB) set ML_EMBED_BATCH=4.
BATCH = max(1, int(os.environ.get("ML_EMBED_BATCH", "32")))

_model = None
_lock = threading.Lock()


def _get():
    global _model
    with _lock:
        if _model is None:
            from fastembed import TextEmbedding

            _model = TextEmbedding(model_name=MODEL_NAME, cache_dir=os.environ.get("FASTEMBED_CACHE_PATH"))
        return _model


def embed(texts: list[str], query: bool = False) -> list[list[float]]:
    """Normalised vectors, so cosine similarity equals the inner product. Queries get bge's retrieval prefix."""
    if not texts:
        return []
    inputs = [QUERY_PREFIX + t if query else t for t in texts]
    return [[round(float(x), 6) for x in v] for v in _get().embed(inputs, batch_size=BATCH)]


def ready() -> bool:
    try:
        _get()
        return True
    except Exception:
        return False

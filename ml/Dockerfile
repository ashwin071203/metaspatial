# syntax=docker/dockerfile:1
# METASPATIAL ML and optimisation service (FastAPI). Internal only: not published outside the compose network.
FROM python:3.12-slim AS base
ENV PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1 PIP_DISABLE_PIP_VERSION_CHECK=1 \
    FASTEMBED_CACHE_PATH=/models OMP_NUM_THREADS=2
WORKDIR /srv
COPY requirements*.txt requirements.lock* ./
# Exact versions from the lock when present (reproducible), otherwise the ranges.
# The pip cache mount keeps completed downloads across retries on slow or flaky links; it is not part of the image.
# A corrupted download fails pip's hash check without a retry, so the install itself is retried; completed wheels come from the cache.
RUN --mount=type=cache,target=/root/.cache/pip \
    REQ=$( [ -f requirements.lock ] && echo requirements.lock || echo requirements.txt ); \
    for attempt in 1 2 3 4; do pip install --retries 10 --timeout 120 -r $REQ && exit 0; echo "pip attempt $attempt failed; retrying"; done; exit 1
# Download the embedding and reranking models at build time so the service runs offline.
RUN python -c "from fastembed import TextEmbedding; from fastembed.rerank.cross_encoder import TextCrossEncoder; \
TextEmbedding('BAAI/bge-small-en-v1.5', cache_dir='/models'); TextCrossEncoder('Xenova/ms-marco-MiniLM-L-6-v2', cache_dir='/models')"
COPY app ./app

FROM base AS test
RUN pip install -r requirements-dev.txt
COPY tests ./tests
ENV ML_INTERNAL_TOKEN=test-token-0123456789abcdefghij
CMD ["python", "-m", "pytest", "-q", "tests"]

FROM base AS runtime
RUN useradd --system --uid 10001 ml && chown -R ml /models
USER ml
EXPOSE 8090
HEALTHCHECK --interval=15s --timeout=3s --retries=5 CMD python -c "import urllib.request; urllib.request.urlopen('http://127.0.0.1:8090/health', timeout=2)"
# Hosts such as Render set PORT; compose and local runs use 8090.
CMD ["sh", "-c", "exec uvicorn app.main:app --host 0.0.0.0 --port ${PORT:-8090} --workers 1"]

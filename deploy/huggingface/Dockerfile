# METASPATIAL ML service for a (private) Hugging Face Docker Space. Same code and pinned packages as ml/Dockerfile,
# without BuildKit cache mounts, running as uid 1000 as Spaces expect. Requests still need X-Internal-Token
# (Space secret ML_INTERNAL_TOKEN); a private Space additionally requires a Hugging Face token.
FROM python:3.12-slim
ENV PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1 PIP_DISABLE_PIP_VERSION_CHECK=1 PIP_NO_CACHE_DIR=1 \
    FASTEMBED_CACHE_PATH=/models OMP_NUM_THREADS=2
WORKDIR /srv
COPY requirements.txt requirements.lock ./
RUN pip install --retries 10 --timeout 120 -r requirements.lock
RUN python -c "from fastembed import TextEmbedding; from fastembed.rerank.cross_encoder import TextCrossEncoder; \
TextEmbedding('BAAI/bge-small-en-v1.5', cache_dir='/models'); TextCrossEncoder('Xenova/ms-marco-MiniLM-L-6-v2', cache_dir='/models')"
COPY app ./app
RUN useradd --create-home --uid 1000 user && chown -R user /models /srv
USER user
EXPOSE 8090
CMD ["uvicorn", "app.main:app", "--host", "0.0.0.0", "--port", "8090", "--workers", "1"]

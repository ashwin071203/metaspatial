# PostgreSQL 17 (the same Alpine base as before, so existing data volumes stay compatible) with the pgvector extension,
# compiled from a pinned release tag. Used by the knowledge copilot for vector search; without it the app falls back to an
# exact scan in the API, so the extension is an accelerator, not a requirement.
FROM postgres:17-alpine
ARG PGVECTOR_VERSION=0.8.1
RUN set -eux; \
    apk add --no-cache --virtual .build-deps git build-base; \
    git clone --branch "v${PGVECTOR_VERSION}" --depth 1 https://github.com/pgvector/pgvector.git /tmp/pgvector; \
    cd /tmp/pgvector; \
    make OPTFLAGS="" with_llvm=no; \
    make install with_llvm=no; \
    cd /; rm -rf /tmp/pgvector; \
    apk del .build-deps

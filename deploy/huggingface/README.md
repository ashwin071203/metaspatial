---
title: Metaspatial ML
emoji: 📦
colorFrom: gray
colorTo: red
sdk: docker
app_port: 8090
pinned: false
---

# METASPATIAL ML service

The internal forecasting, optimisation and document service for METASPATIAL. It is not meant to be used directly: the
METASPATIAL API calls it with a shared token (`X-Internal-Token`, from the Space secret `ML_INTERNAL_TOKEN`), and every
other request is refused. Keep the Space private.

This folder is assembled by `deploy/huggingface/prepare.sh` from `ml/` in the METASPATIAL repository.

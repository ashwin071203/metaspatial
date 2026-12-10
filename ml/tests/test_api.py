from __future__ import annotations

import io

import pytest
from fastapi.testclient import TestClient

from app import main
from conftest import weekly_series

TOKEN = "test-token-0123456789abcdefghij"


@pytest.fixture
def client(monkeypatch):
    monkeypatch.setattr(main, "TOKEN", TOKEN)
    return TestClient(main.app)


def auth():
    return {"X-Internal-Token": TOKEN}


def test_health_needs_no_token_and_reveals_nothing(client):
    r = client.get("/health")
    assert r.status_code == 200 and r.json() == {"status": "ok"}


def test_every_v1_route_requires_the_token(client):
    for path in ("/v1/info", "/v1/forecast", "/v1/optimize/transfers", "/v1/optimize/procurement", "/v1/optimize/logistics", "/v1/embed"):
        method = client.get if path == "/v1/info" else client.post
        assert method(path, headers={"X-Internal-Token": "wrong"}).status_code == 401, path


def test_missing_server_token_fails_closed(monkeypatch):
    monkeypatch.setattr(main, "TOKEN", "")
    r = TestClient(main.app).get("/v1/info", headers={"X-Internal-Token": ""})
    assert r.status_code == 503


def test_api_docs_are_not_exposed(client):
    assert client.get("/docs").status_code == 404
    assert client.get("/openapi.json").status_code == 404


def test_forecast_round_trip(client):
    start, values = weekly_series(120)
    body = {"horizon_days": 7, "series": [{"id": "p1", "start": start.isoformat(), "values": values.tolist()}]}
    r = client.post("/v1/forecast", json=body, headers=auth())
    assert r.status_code == 200, r.text
    data = r.json()
    assert data["model_version"] and len(data["series"][0]["point"]) == 7


def test_forecast_rejects_unsupported_horizon_and_extra_fields(client):
    assert client.post("/v1/forecast", json={"horizon_days": 10, "series": []}, headers=auth()).status_code == 422
    body = {"horizon_days": 7, "series": [{"id": "p", "start": "2026-01-01", "values": [1.0]}], "unexpected": 1}
    assert client.post("/v1/forecast", json=body, headers=auth()).status_code == 422


def test_transfer_validation_problems_come_back_as_422(client):
    body = {"horizon_days": 7, "sites": [{"id": "A"}], "products": [{"id": "P", "unit_volume_m3": 0.1, "unit_margin": 1}],
            "positions": [{"site_id": "B", "product_id": "P", "available": 1, "forecast_units": 1}], "lanes": [], "vehicles": []}
    r = client.post("/v1/optimize/transfers", json=body, headers=auth())
    assert r.status_code == 422
    assert any("unknown site" in p for p in r.json()["problems"])


def test_transfer_returns_full_coverage_alternative_when_short(client):
    from test_optimization import network

    body = network(trucks=1)
    r = client.post("/v1/optimize/transfers", json={**body, "include_alternatives": True}, headers=auth())
    assert r.status_code == 200
    data = r.json()
    assert data["shortages"]
    assert data["alternatives"][0]["key"] == "full_coverage"
    assert data["alternatives"][0]["status"] == "INFEASIBLE"


def test_document_extraction_chunks_and_embeds_text(client):
    text = ("Clause 4.2 Delivery penalties. The supplier pays 2% of the order value for each day of late delivery.\n\n" * 30).encode()
    r = client.post("/v1/documents/extract", files={"file": ("contract.txt", io.BytesIO(text), "text/plain")},
                    data={"filename": "contract.txt"}, headers=auth())
    assert r.status_code == 200, r.text
    data = r.json()
    assert data["kind"] == "text" and len(data["chunks"]) > 1
    assert len(data["chunks"][0]["embedding"]) == 384
    assert data["chunks"][1]["start"] < data["chunks"][0]["end"]  # chunks overlap


def test_document_type_is_checked_from_content(client):
    r = client.post("/v1/documents/extract", files={"file": ("x.pdf", io.BytesIO(b"not a pdf"), "application/pdf")},
                    data={"filename": "x.pdf"}, headers=auth())
    assert r.status_code == 422 and "does not match" in r.json()["detail"]
    r = client.post("/v1/documents/extract", files={"file": ("x.exe", io.BytesIO(b"MZ\x00\x00"), "application/octet-stream")},
                    data={"filename": "x.exe"}, headers=auth())
    assert r.status_code == 422


def test_query_embedding_ranks_the_relevant_passage_first(client):
    passages = ["Late deliveries incur a penalty of 2% per day.", "The warehouse opens at 9 am.", "Televisions are stored in zone B."]
    docs = client.post("/v1/embed", json={"texts": passages}, headers=auth()).json()["vectors"]
    query = client.post("/v1/embed", json={"texts": ["Which contracts mention delivery penalties?"], "query": True}, headers=auth()).json()["vectors"][0]
    sims = [sum(a * b for a, b in zip(query, d)) for d in docs]
    assert sims.index(max(sims)) == 0


def test_rerank_scores_relevant_passage_highest(client):
    r = client.post("/v1/rerank", json={"query": "delivery penalty", "passages": ["The office has a canteen.", "A late delivery penalty of 2% applies."]},
                    headers=auth())
    scores = r.json()["scores"]
    assert scores[1] > scores[0]


def test_logistics_through_the_api_without_request_values(client):
    # Regression: optional fields arrive as None after validation (model_dump), not as missing keys.
    body = {
        "requests": [{"id": "R1", "origin": "HUB", "destination": "DC", "volume_m3": 4, "ready_hours": 0, "deliver_by_hours": 30}],
        "vehicles": [{"id": "T1", "site_id": "HUB", "capacity_m3": 10, "cost_per_km": 40}],
        "lanes": [{"id": "L1", "from": "HUB", "to": "DC", "distance_km": 350, "transit_hours": 8}],
        "time_limit_seconds": 5,
    }
    r = client.post("/v1/optimize/logistics", json=body, headers=auth())
    assert r.status_code == 200, r.text
    assert len(r.json()["trips"]) == 1

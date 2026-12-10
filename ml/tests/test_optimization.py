from __future__ import annotations

import pytest

from app.optimization.common import ValidationError
from app.optimization.logistics import optimise_logistics
from app.optimization.procurement import optimise_procurement
from app.optimization.transfers import optimise_transfers


def network(hub_available=500, dc_available=10, margin=400.0, trucks=2, capacity=10.0, dc_capacity=None, distance=350.0):
    return {
        "horizon_days": 7,
        "sites": [{"id": "HUB", "capacity_m3": None, "used_m3": 0}, {"id": "DC", "capacity_m3": dc_capacity, "used_m3": 0}],
        "products": [{"id": "TV", "sku": "TV-1", "unit_volume_m3": 0.1, "unit_margin": margin}],
        "positions": [
            {"site_id": "HUB", "product_id": "TV", "available": hub_available, "inbound": 0, "safety_stock": 50, "forecast_units": 100},
            {"site_id": "DC", "product_id": "TV", "available": dc_available, "inbound": 0, "safety_stock": 20, "forecast_units": 140},
        ],
        "lanes": [{"id": "L1", "from": "HUB", "to": "DC", "distance_km": distance, "transit_hours": 8, "toll": 500}],
        "vehicles": [{"id": f"T{i}", "site_id": "HUB", "capacity_m3": capacity, "cost_per_km": 40} for i in range(trucks)],
        "require_full_coverage": False,
        "time_limit_seconds": 5,
    }


def test_transfer_covers_need_when_margin_exceeds_trip_cost():
    r = optimise_transfers(network())
    assert r["status"] == "OPTIMAL" and r["proven_optimal"]
    # DC need = 20 + 140 − 10 = 150 units = 15 m³ → two 10 m³ trucks (₹29,000) protect ₹60,000 of margin.
    assert r["moves"][0]["units"] == 150
    assert len(r["moves"][0]["vehicle_ids"]) == 2
    assert r["shortages"] == []
    assert r["transport_cost"] == pytest.approx(2 * (350 * 40 + 500))
    assert r["expected_savings"] == pytest.approx(150 * 400 - r["transport_cost"])


def test_source_keeps_its_own_safety_stock_and_forecast():
    # Hub surplus = 260 − (50 + 100) = 110, so only 110 of the 150 needed can move.
    # A high margin so that even the second, part-filled truck pays for itself: the limit is the surplus, not the economics.
    r = optimise_transfers(network(hub_available=260, trucks=3, margin=2000.0))
    assert r["moves"][0]["units"] == 110
    assert r["shortages"][0]["units"] == 40
    assert any("exhausted" in b for b in r["binding"])


def test_no_transfer_when_trucks_cost_more_than_the_margin_protected():
    r = optimise_transfers(network(margin=1.0))
    assert r["moves"] == []
    assert r["total_cost"] == pytest.approx(150 * 1.0)
    assert "pays for itself" in r["explanation"]


def test_truck_capacity_limits_units_moved():
    r = optimise_transfers(network(trucks=1))
    assert r["moves"][0]["units"] == 100  # 10 m³ / 0.1 m³
    assert r["moves"][0]["utilisation"] == pytest.approx(1.0)


def test_destination_capacity_is_respected():
    r = optimise_transfers(network(dc_capacity=5.0))
    assert r["moves"][0]["volume_m3"] <= 5.0 + 1e-9


def test_full_coverage_infeasible_is_explained_not_relaxed():
    req = network(hub_available=200)
    req["require_full_coverage"] = True
    r = optimise_transfers(req)
    assert r["status"] == "INFEASIBLE"
    assert r["moves"] == []
    assert any("can spare only" in reason for reason in r["infeasibility"])


def test_lane_longer_than_horizon_is_not_used():
    req = network()
    req["lanes"][0]["transit_hours"] = 24 * 8
    r = optimise_transfers(req)
    assert r["moves"] == [] and r["excluded_lanes"] == ["L1"]


def test_invalid_transfer_input_is_rejected_with_reasons():
    req = network()
    req["positions"][0]["site_id"] = "NOPE"
    req["products"][0]["unit_volume_m3"] = 0
    with pytest.raises(ValidationError) as e:
        optimise_transfers(req)
    assert any("unknown site" in p for p in e.value.problems)
    assert any("unit volume" in p for p in e.value.problems)


def procurement(budget=None, moq=0, capacity=None, full=False, need_by=10):
    return {
        "needs": [{"site_id": "DC", "product_id": "TV", "sku": "TV-1", "category": "TV", "units": 120, "need_by_days": need_by,
                   "unit_cost": 1000.0, "unit_margin": 300.0}],
        "suppliers": [
            {"id": "CHEAP-SLOW", "categories": ["TV"], "lead_time_days": 14, "price_index": 0.9, "min_order_units": 0, "on_time_rate": 0.9},
            {"id": "FAIR", "categories": ["TV"], "lead_time_days": 5, "price_index": 1.02, "min_order_units": moq, "capacity_units": capacity,
             "on_time_rate": 0.95},
            {"id": "PRICEY", "categories": ["TV"], "lead_time_days": 2, "price_index": 1.15, "on_time_rate": 1.0},
            {"id": "OTHER", "categories": ["Phones"], "lead_time_days": 1, "price_index": 0.5},
        ],
        "budget": budget, "require_full_coverage": full, "holding_cost_rate": 0.24, "holding_days": 30, "time_limit_seconds": 5,
    }


def test_procurement_prefers_cheapest_eligible_supplier_and_respects_lead_time():
    r = optimise_procurement(procurement())
    assert r["status"] == "OPTIMAL"
    assert [o["supplier_id"] for o in r["orders"]] == ["FAIR"]
    assert r["orders"][0]["units"] == 120
    assert any(x["supplier_id"] == "CHEAP-SLOW" for x in r["excluded"])  # lead time 14 d > need-by 10 d


def test_minimum_order_quantity_forces_excess_or_alternative():
    r = optimise_procurement(procurement(moq=500))
    for o in r["orders"]:
        if o["supplier_id"] == "FAIR":
            assert o["units"] >= 500
    assert sum(o["units"] for o in r["orders"]) >= 120


def test_supplier_capacity_splits_the_order():
    r = optimise_procurement(procurement(capacity=80))
    by = {o["supplier_id"]: o["units"] for o in r["orders"]}
    assert by.get("FAIR", 0) <= 80
    assert sum(by.values()) == 120


def test_budget_is_never_exceeded():
    r = optimise_procurement(procurement(budget=50_000))
    assert r["spend"] <= 50_000
    assert r["shortfall"] and r["shortfall"][0]["units"] > 0


def test_full_coverage_over_budget_is_infeasible_with_reason():
    r = optimise_procurement(procurement(budget=50_000, full=True))
    assert r["status"] == "INFEASIBLE"
    assert any("budget" in x for x in r["infeasibility"])


def test_category_mismatch_is_never_ordered():
    r = optimise_procurement(procurement())
    assert all(o["supplier_id"] != "OTHER" for o in r["orders"])


def logistics(deadline=30.0):
    return {
        "requests": [
            {"id": "R1", "origin": "HUB", "destination": "DC", "volume_m3": 4, "ready_hours": 0, "deliver_by_hours": deadline},
            {"id": "R2", "origin": "HUB", "destination": "DC", "volume_m3": 5, "ready_hours": 2, "deliver_by_hours": deadline},
        ],
        "vehicles": [{"id": "T1", "site_id": "HUB", "capacity_m3": 10, "cost_per_km": 40},
                     {"id": "T2", "site_id": "HUB", "capacity_m3": 10, "cost_per_km": 45}],
        "lanes": [{"id": "L1", "from": "HUB", "to": "DC", "distance_km": 350, "transit_hours": 8, "toll": 500}],
        "time_limit_seconds": 5,
    }


def test_requests_on_one_lane_are_consolidated():
    r = optimise_logistics(logistics())
    assert len(r["trips"]) == 1
    assert sorted(r["trips"][0]["request_ids"]) == ["R1", "R2"]
    assert r["trips"][0]["vehicle_id"] == "T1"
    assert r["trips"][0]["departure_hours"] == 2  # waits for R2
    assert r["expected_savings"] > 0
    assert "Not multi-stop" in r["scope"]


def test_deadline_that_cannot_be_met_is_explained():
    r = optimise_logistics(logistics(deadline=7.0))
    assert r["trips"] == []
    assert all(u["reasons"] for u in r["unassigned"])
    assert "deadline" in r["unassigned"][0]["reasons"][0]


def test_missing_lane_is_a_validation_error():
    req = logistics()
    req["requests"][0]["destination"] = "NOWHERE"
    with pytest.raises(ValidationError):
        optimise_logistics(req)

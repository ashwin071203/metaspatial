from __future__ import annotations

from datetime import date

import numpy as np
import pytest

from app.forecasting.backtest import metrics, plan_folds
from app.forecasting.service import run_forecast
from conftest import weekly_series


def request(series, horizon=14, **kw):
    return {"horizon_days": horizon, "interval_level": 0.8, "models": None, "force_model": None, "explain": True,
            "series": series, **kw}


def as_input(id_, start, values):
    return {"id": id_, "start": start.isoformat(), "values": [float(v) for v in values]}


def test_metrics_match_hand_calculation():
    m = metrics(np.array([10.0, 0.0, 20.0]), np.array([12.0, 1.0, 17.0]), seasonal_scale=2.0)
    assert m.mae == pytest.approx(2.0)
    assert m.rmse == pytest.approx(np.sqrt((4 + 1 + 9) / 3))
    assert m.wape == pytest.approx(6 / 30)
    assert m.mase == pytest.approx(1.0)
    assert m.bias == pytest.approx(0.0)


def test_wape_is_undefined_not_infinite_when_demand_is_zero():
    m = metrics(np.zeros(7), np.ones(7), seasonal_scale=None)
    assert m.wape is None and m.mase is None
    assert m.mae == pytest.approx(1.0)


@pytest.mark.parametrize("horizon", [7, 14, 30, 90])
def test_every_horizon_returns_that_many_days(horizon):
    start, values = weekly_series(240)
    out = run_forecast(request([as_input("a", start, values)], horizon))
    s = out["series"][0]
    assert len(s["point"]) == horizon
    if s["lower"] is not None:
        assert len(s["lower"]) == len(s["upper"]) == horizon
        assert all(lo <= p + 1e-9 <= up + 2e-9 for lo, p, up in zip(s["lower"], s["point"], s["upper"]))
    assert all(v >= 0 for v in s["point"])


def test_weekly_pattern_is_detected_and_beats_the_flat_average(seasonal):
    start, values = seasonal
    out = run_forecast(request([as_input("a", start, values)], 14))
    s = out["series"][0]
    assert s["weekly_pattern"]["detected"] is True
    scores = s["evaluation"]
    assert scores[s["model"]]["wape"] <= scores["moving_average"]["wape"]
    assert scores["seasonal_naive"]["wape"] < scores["moving_average"]["wape"]
    assert s["model"] != "moving_average"


def test_short_history_is_reported_not_forecast():
    out = run_forecast(request([as_input("short", date(2026, 3, 1), [3] * 20)], 7))
    assert out["series"] == []
    assert out["insufficient"][0]["id"] == "short"
    assert "28" in out["insufficient"][0]["reason"]


def test_no_sales_is_reported_not_forecast():
    out = run_forecast(request([as_input("zero", date(2026, 3, 1), [0] * 60)], 7))
    assert out["insufficient"][0]["reason"].startswith("No units sold")


def test_ml_models_are_skipped_with_a_reason_when_history_is_short():
    start, values = weekly_series(45)
    out = run_forecast(request([as_input("a", start, values)], 7))
    notes = {m["key"]: m["note"] for m in out["models"]}
    assert notes["xgboost"] and "needs at least" in notes["xgboost"]
    assert out["series"][0]["model"] in ("seasonal_naive", "moving_average", "weekday_profile")


def test_unusual_days_are_flagged():
    start, values = weekly_series(120, noise=0.5)
    values[100] = 400
    out = run_forecast(request([as_input("a", start, values)], 7))
    flagged = [d["date"] for d in out["series"][0]["unusual_days"]]
    assert (start.fromordinal(start.toordinal() + 100)).isoformat() in flagged


def test_forecast_is_reproducible():
    start, values = weekly_series(150)
    a = run_forecast(request([as_input("a", start, values)], 14))
    b = run_forecast(request([as_input("a", start, values)], 14))
    assert a["series"][0]["point"] == b["series"][0]["point"]
    assert a["series"][0]["evaluation"] == b["series"][0]["evaluation"]


def test_xgboost_attribution_is_exact_shap():
    """TreeSHAP contributions plus the base value must reconstruct each forecast step (in scaled units, summed per row)."""
    start, values = weekly_series(200)
    out = run_forecast(request([as_input("a", start, values)], 7, force_model="xgboost"))
    s = out["series"][0]
    attr = s["attribution"]
    assert attr["method"].startswith("TreeSHAP")
    names = [f["name"] for f in attr["features"]]
    assert "lag_7" in names and "day_of_week" in names
    mean_point = float(np.mean(s["point"]))
    reconstructed = attr["base_value"] + sum(f["mean_contribution"] for f in attr["features"])
    assert reconstructed == pytest.approx(mean_point, rel=0.02, abs=0.05)


def test_short_history_narrows_backtest_windows_and_says_so():
    plan = plan_folds(60, 90)
    assert plan.test_days == 32
    start, values = weekly_series(60)
    out = run_forecast(request([as_input("a", start, values)], 90))
    assert "not measured" in out["backtest"]["note"]


def test_invalid_values_are_rejected():
    with pytest.raises(ValueError):
        run_forecast(request([as_input("bad", date(2026, 1, 1), [1.0] * 30 + [-2.0])], 7))

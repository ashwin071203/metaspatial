"""One forecast run: validate inputs, backtest every candidate model, choose per series, refit on all history,
predict with empirical intervals, and describe patterns and unusual days.
"""

from __future__ import annotations

import time
from datetime import date, datetime, timedelta, timezone

import numpy as np

from .backtest import FoldResult, backtest, metrics, plan_folds, pooled, seasonal_scale
from .models import MODEL_VERSION, REGISTRY, Series

MIN_FORECAST_DAYS = 28
ANOMALY_Z = 3.5


def weekly_pattern(values: np.ndarray) -> dict:
    """Weekly seasonality from the lag-7 autocorrelation, with the usual ±2/√n significance band."""
    n = len(values)
    if n < 21 or float(np.std(values)) == 0:
        return {"detected": False, "acf_7": None, "threshold": None, "reason": "Too little history or no variation."}
    x = values - np.mean(values)
    acf7 = float(np.sum(x[7:] * x[:-7]) / np.sum(x * x))
    threshold = 2 / np.sqrt(n)
    return {"detected": bool(acf7 > threshold), "acf_7": round(acf7, 4), "threshold": round(float(threshold), 4), "reason": None}


def unusual_days(s: Series) -> list[dict]:
    """Days whose demand is far from the series' typical level: |robust z| > 3.5 using the median and MAD."""
    v = s.values
    if len(v) < 14:
        return []
    med = float(np.median(v))
    mad = float(np.median(np.abs(v - med)))
    scale = 1.4826 * mad if mad > 0 else float(np.std(v))
    if scale <= 0:
        return []
    out = []
    for i, value in enumerate(v):
        z = (value - med) / scale
        if abs(z) > ANOMALY_Z:
            out.append({"date": (s.start + timedelta(days=i)).isoformat(), "units": float(value), "robust_z": round(float(z), 2)})
    return out[-20:]


def run_forecast(request: dict) -> dict:
    started = time.perf_counter()
    horizon = int(request["horizon_days"])
    level = float(request.get("interval_level", 0.8))
    requested = request.get("models") or list(REGISTRY)
    unknown = [m for m in requested if m not in REGISTRY]
    if unknown:
        raise ValueError(f"Unknown model(s): {', '.join(unknown)}. Available: {', '.join(REGISTRY)}.")
    explain = bool(request.get("explain", True))

    series: list[Series] = []
    insufficient: list[dict] = []
    for raw in request["series"]:
        values = np.asarray(raw["values"], dtype=float)
        if np.any(values < 0) or not np.all(np.isfinite(values)):
            raise ValueError(f"Series {raw['id']}: daily units must be finite and non-negative.")
        start = date.fromisoformat(raw["start"])
        if len(values) < MIN_FORECAST_DAYS:
            insufficient.append({
                "id": raw["id"], "days": int(len(values)),
                "reason": f"{len(values)} days of sales history; at least {MIN_FORECAST_DAYS} are needed to forecast and measure accuracy.",
            })
            continue
        if float(values.sum()) == 0:
            insufficient.append({"id": raw["id"], "days": int(len(values)), "reason": "No units sold in the recorded history."})
            continue
        series.append(Series(raw["id"], start, values))

    model_notes: dict[str, str] = {}
    per_series: dict[str, dict] = {s.id: {"models": {}} for s in series}
    fold_results: dict[str, dict[str, list[FoldResult]]] = {m: {} for m in requested}
    longest = max((len(s.values) for s in series), default=0)
    plan = plan_folds(longest, horizon)

    for key in requested:
        cls = REGISTRY[key]
        eligible = [s for s in series if len(s.values) >= cls.min_history + 7]
        if not eligible:
            model_notes[key] = f"Not evaluated: needs at least {cls.min_history + 7} days of history."
            continue
        try:
            fold_results[key] = backtest(cls, eligible, plan)
        except Exception as exc:  # a model that fails must not sink the run; it is reported instead
            model_notes[key] = f"Failed during backtesting: {exc}"
            continue
        for s in eligible:
            folds = fold_results[key].get(s.id) or []
            if not folds:
                continue
            actual, predicted = pooled(folds)
            m = metrics(actual, predicted, seasonal_scale(s.values[: len(s.values) - plan.test_days]))
            per_series[s.id]["models"][key] = {**m.as_dict(), "folds": len(folds)}

    predictions = []
    fitted: dict[str, object] = {}
    for s in series:
        scores = per_series[s.id]["models"]
        if scores:
            def rank(item):
                k, v = item
                primary = v["wape"] if v["wape"] is not None else float("inf")
                return (primary, v["mae"], list(REGISTRY).index(k))
            chosen = min(scores.items(), key=rank)[0]
            reason = "Lowest WAPE in backtesting" if scores[chosen]["wape"] is not None else "Lowest MAE in backtesting (WAPE undefined: no demand in test windows)"
        else:
            chosen = "moving_average" if "moving_average" in requested else requested[0]
            reason = "Not enough history for a backtest; using the simplest model, without a measured accuracy."
        if request.get("force_model"):
            chosen, reason = request["force_model"], "Chosen by the user for comparison."
            if chosen not in REGISTRY:
                raise ValueError(f"Unknown model {chosen}.")
        cls = REGISTRY[chosen]
        if len(s.values) < cls.min_history:
            chosen, reason = "moving_average", f"{cls.label} needs {cls.min_history} days; fell back to the moving average."
            cls = REGISTRY[chosen]

        if chosen not in fitted:
            model = cls()
            model.fit([x for x in series if len(x.values) >= cls.min_history])
            fitted[chosen] = model
        model = fitted[chosen]
        point = np.maximum(0.0, model.predict([s], horizon)[s.id])

        lower = upper = None
        interval_note = None
        folds = (fold_results.get(chosen) or {}).get(s.id) or []
        if folds:
            actual, predicted = pooled(folds)
            residuals = actual - predicted
            if len(residuals) >= 14:
                lo_q, hi_q = np.quantile(residuals, [(1 - level) / 2, (1 + level) / 2])
                lower = np.maximum(0.0, point + lo_q)
                upper = np.maximum(0.0, point + hi_q)
            else:
                interval_note = "Fewer than 14 backtest errors; no interval reported."
        else:
            interval_note = "No backtest for this series; no interval reported."

        attribution = None
        if explain and getattr(cls, "supports_attribution", False):
            attribution = model.attribution(s, horizon)

        predictions.append({
            "id": s.id,
            "model": chosen,
            "model_label": cls.label,
            "selection_reason": reason,
            "history_days": int(len(s.values)),
            "history_units": float(s.values.sum()),
            "first_day": s.end.isoformat(),
            "point": [round(float(v), 4) for v in point],
            "lower": [round(float(v), 4) for v in lower] if lower is not None else None,
            "upper": [round(float(v), 4) for v in upper] if upper is not None else None,
            "interval_note": interval_note,
            "evaluation": scores,
            "weekly_pattern": weekly_pattern(s.values),
            "unusual_days": unusual_days(s),
            "attribution": attribution,
            "backtest_actuals": _last_fold(s, folds),
        })

    return {
        "model_version": MODEL_VERSION,
        "generated_at": datetime.now(timezone.utc).isoformat(),
        "horizon_days": horizon,
        "interval_level": level,
        "backtest": {"test_days": plan.test_days, "folds": plan.folds,
                     "note": None if plan.test_days >= horizon or plan.test_days == 0 else
                     f"History allows {plan.test_days}-day test windows; accuracy beyond {plan.test_days} days ahead is not measured."},
        "models": [{"key": k, "label": REGISTRY[k].label, "note": model_notes.get(k)} for k in requested],
        "series": predictions,
        "insufficient": insufficient,
        "elapsed_ms": int((time.perf_counter() - started) * 1000),
    }


def _last_fold(s: Series, folds: list[FoldResult]) -> dict | None:
    """The most recent fold, for drawing forecast against actual on days the model never saw."""
    if not folds:
        return None
    f = max(folds, key=lambda x: x.origin)
    return {"first_day": (s.start + timedelta(days=f.origin)).isoformat(),
            "actual": [float(v) for v in f.actual], "predicted": [round(float(v), 4) for v in f.predicted]}

"""Rolling-origin backtesting and accuracy metrics.

Time series are never split at random. For each fold the model is fitted on the series *up to* an origin and asked to
forecast the days after it; those days were never visible during fitting. Folds walk backwards from the end of the
history in non-overlapping test windows.
"""

from __future__ import annotations

from dataclasses import dataclass, field

import numpy as np

from .models import Series

MIN_TRAIN_DAYS = 28
MAX_FOLDS = 3


@dataclass
class Metrics:
    mae: float
    rmse: float
    wape: float | None  # undefined when actual demand in the test windows is zero
    mase: float | None  # undefined when the series has no week-on-week variation
    bias: float
    n: int
    abs_error: float = 0.0  # Σ|e|, so WAPE can be aggregated exactly across series
    abs_actual: float = 0.0  # Σ|y|

    def as_dict(self) -> dict:
        return {"mae": self.mae, "rmse": self.rmse, "wape": self.wape, "mase": self.mase, "bias": self.bias, "points": self.n,
                "abs_error": self.abs_error, "abs_actual": self.abs_actual}


def metrics(actual: np.ndarray, predicted: np.ndarray, seasonal_scale: float | None) -> Metrics:
    """MAE, RMSE, WAPE = Σ|e| / Σ|y|, MASE against the seasonal-naive in-sample error, and mean bias (pred − actual).

    MAPE is deliberately not reported: it divides by each day's actual, which is zero on many days for slow movers.
    """
    err = predicted - actual
    mae = float(np.mean(np.abs(err)))
    total = float(np.sum(np.abs(actual)))
    return Metrics(
        mae=mae,
        rmse=float(np.sqrt(np.mean(err**2))),
        wape=float(np.sum(np.abs(err)) / total) if total > 0 else None,
        mase=mae / seasonal_scale if seasonal_scale and seasonal_scale > 0 else None,
        bias=float(np.mean(err)),
        n=int(len(actual)),
        abs_error=float(np.sum(np.abs(err))),
        abs_actual=total,
    )


def seasonal_scale(values: np.ndarray) -> float | None:
    """Mean absolute week-on-week change in the training data (the denominator of MASE)."""
    if len(values) <= 7:
        return None
    diffs = np.abs(values[7:] - values[:-7])
    scale = float(np.mean(diffs))
    return scale if scale > 0 else None


@dataclass
class FoldPlan:
    test_days: int
    origins: list[int] = field(default_factory=list)  # index of the first test day in each fold

    @property
    def folds(self) -> int:
        return len(self.origins)


def plan_folds(length: int, horizon: int) -> FoldPlan:
    """Test windows of ``horizon`` days where history allows, shortened (never below 7) when it does not."""
    test = min(horizon, max(0, length - MIN_TRAIN_DAYS))
    if test < 7:
        return FoldPlan(test_days=0)
    plan = FoldPlan(test_days=test)
    origin = length - test
    while origin >= MIN_TRAIN_DAYS and plan.folds < MAX_FOLDS:
        plan.origins.append(origin)
        origin -= test
    return plan


@dataclass
class FoldResult:
    origin: int
    actual: np.ndarray
    predicted: np.ndarray


def backtest(model_factory, series: list[Series], plan: FoldPlan) -> dict[str, list[FoldResult]]:
    """Runs every fold for every series that is long enough for it. Returns fold results per series id.

    A fresh model is fitted at each origin on the truncated series only, so no test value can reach training.
    """
    results: dict[str, list[FoldResult]] = {s.id: [] for s in series}
    for origin in plan.origins:
        train = [s.head(origin) for s in series if len(s.values) >= origin + plan.test_days]
        if not train:
            continue
        model = model_factory()
        if any(len(s.values) < model.min_history for s in train):
            train = [s for s in train if len(s.values) >= model.min_history]
            if not train:
                continue
        model.fit(train)
        preds = model.predict(train, plan.test_days)
        by_id = {s.id: s for s in series}
        for s in train:
            actual = by_id[s.id].values[origin : origin + plan.test_days]
            results[s.id].append(FoldResult(origin=origin, actual=actual, predicted=preds[s.id]))
    return results


def pooled(folds: list[FoldResult]) -> tuple[np.ndarray, np.ndarray]:
    return np.concatenate([f.actual for f in folds]), np.concatenate([f.predicted for f in folds])

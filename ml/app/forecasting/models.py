"""Forecasting models.

Every model implements ``fit(series_list)`` on training data only and ``predict(series_list, horizon)`` for the days
after each series' training window. Statistical baselines are per series; the gradient-boosted models are *global*
(one model across every series in the run, on level-scaled values), which lets short series borrow strength from long
ones. Multi-step forecasts from the global models are recursive: each predicted day becomes a lag for the next.
"""

from __future__ import annotations

from dataclasses import dataclass
from datetime import date, timedelta
from typing import Protocol

import numpy as np

from .features import FEATURE_NAMES, features_at, series_scale, training_matrix


@dataclass
class Series:
    id: str
    start: date
    values: np.ndarray  # daily units, contiguous from ``start``

    @property
    def end(self) -> date:
        """The day after the last observation (the first day to forecast)."""
        return self.start + timedelta(days=len(self.values))

    def head(self, n: int) -> "Series":
        return Series(self.id, self.start, self.values[:n])


class Model(Protocol):
    key: str
    label: str
    min_history: int
    supports_attribution: bool

    def fit(self, series: list[Series]) -> None: ...

    def predict(self, series: list[Series], horizon: int) -> dict[str, np.ndarray]: ...


class SeasonalNaive:
    """Repeats the last observed week. The standard weekly baseline."""

    key = "seasonal_naive"
    label = "Seasonal naive (last week repeated)"
    min_history = 7
    supports_attribution = False

    def fit(self, series: list[Series]) -> None:
        return None

    def predict(self, series: list[Series], horizon: int) -> dict[str, np.ndarray]:
        out = {}
        for s in series:
            week = s.values[-7:]
            out[s.id] = np.array([week[i % 7] for i in range(horizon)], dtype=float)
        return out


class MovingAverage:
    """Trailing 28-day mean, flat. This is what METASPATIAL used before (ADR 40), kept as the incumbent to beat."""

    key = "moving_average"
    label = "28-day moving average (previous method)"
    min_history = 7
    supports_attribution = False

    def fit(self, series: list[Series]) -> None:
        return None

    def predict(self, series: list[Series], horizon: int) -> dict[str, np.ndarray]:
        return {s.id: np.full(horizon, float(np.mean(s.values[-28:]))) for s in series}


class WeekdayProfile:
    """Trailing 28-day level times a day-of-week index estimated from up to 16 weeks of history."""

    key = "weekday_profile"
    label = "Level × weekday profile"
    min_history = 14
    supports_attribution = False

    def fit(self, series: list[Series]) -> None:
        return None

    def predict(self, series: list[Series], horizon: int) -> dict[str, np.ndarray]:
        out = {}
        for s in series:
            hist = s.values[-112:]
            first = s.end - timedelta(days=len(hist))
            level = float(np.mean(s.values[-28:]))
            overall = float(np.mean(hist))
            index = np.ones(7)
            if overall > 0:
                for dow in range(7):
                    days = [hist[i] for i in range(len(hist)) if (first + timedelta(days=i)).weekday() == dow]
                    if days:
                        index[dow] = float(np.mean(days)) / overall
            out[s.id] = np.array([level * index[(s.end + timedelta(days=i)).weekday()] for i in range(horizon)])
        return out


class _GlobalTreeModel:
    """Shared training and recursive prediction for the gradient-boosted models."""

    key = ""
    label = ""
    min_history = 56
    supports_attribution = False

    def __init__(self) -> None:
        self.model = None
        self._scales: dict[str, float] = {}

    def _make(self):  # pragma: no cover - overridden
        raise NotImplementedError

    def fit(self, series: list[Series]) -> None:
        xs, ys = [], []
        for s in series:
            scale = series_scale(s.values)
            self._scales[s.id] = scale
            x, y = training_matrix(s.values / scale, s.start)
            if len(y):
                xs.append(x)
                ys.append(y)
        if not xs:
            raise ValueError("No training rows: every series is shorter than a week.")
        self.model = self._make()
        self.model.fit(np.vstack(xs), np.concatenate(ys))

    def _rows(self, s: Series, horizon: int, collect: list[np.ndarray] | None = None) -> np.ndarray:
        scale = self._scales.get(s.id) or series_scale(s.values)
        work = list(s.values / scale)
        preds = []
        for step in range(horizon):
            t = len(work)
            row = np.asarray([features_at(np.asarray(work), t, s.start + timedelta(days=t))], dtype=float)
            if collect is not None:
                collect.append(row[0])
            y = max(0.0, float(self.model.predict(row)[0]))
            preds.append(y)
            work.append(y)
        return np.asarray(preds) * scale

    def predict(self, series: list[Series], horizon: int) -> dict[str, np.ndarray]:
        if self.model is None:
            raise RuntimeError("Model is not fitted.")
        return {s.id: self._rows(s, horizon) for s in series}


class GradientBoosting(_GlobalTreeModel):
    key = "gradient_boosting"
    label = "Gradient boosting (scikit-learn, global)"

    def _make(self):
        from sklearn.ensemble import HistGradientBoostingRegressor

        return HistGradientBoostingRegressor(max_iter=200, learning_rate=0.05, max_leaf_nodes=15, l2_regularization=1.0, random_state=0)


class XGBoost(_GlobalTreeModel):
    key = "xgboost"
    label = "XGBoost (global)"
    supports_attribution = True

    def _make(self):
        from xgboost import XGBRegressor

        return XGBRegressor(n_estimators=250, learning_rate=0.05, max_depth=4, subsample=0.9, colsample_bytree=0.9,
                            reg_lambda=1.0, random_state=0, n_jobs=1, tree_method="hist")

    def attribution(self, s: Series, horizon: int) -> dict:
        """Exact TreeSHAP contributions (XGBoost ``pred_contribs``) for the rows used to forecast this series.

        Values are in the model's scaled units, converted back to units per day with the series scale. The rows are
        the recursive forecast's own inputs, so lag features include earlier predicted days.
        """
        import xgboost as xgb

        rows: list[np.ndarray] = []
        self._rows(s, horizon, collect=rows)
        matrix = xgb.DMatrix(np.asarray(rows), feature_names=list(FEATURE_NAMES), missing=np.nan)
        contribs = self.model.get_booster().predict(matrix, pred_contribs=True)
        scale = self._scales.get(s.id) or series_scale(s.values)
        values = contribs[:, :-1] * scale
        bias = float(np.mean(contribs[:, -1]) * scale)
        return {
            "method": "TreeSHAP (XGBoost pred_contribs)",
            "base_value": bias,
            "features": [
                {
                    "name": name,
                    "mean_abs_contribution": float(np.mean(np.abs(values[:, i]))),
                    "mean_contribution": float(np.mean(values[:, i])),
                    "mean_value": float(np.nanmean(np.asarray(rows)[:, i]) * (scale if name.startswith(("lag", "mean", "std")) else 1.0))
                    if not np.all(np.isnan(np.asarray(rows)[:, i])) else None,
                }
                for i, name in enumerate(FEATURE_NAMES)
            ],
        }


REGISTRY: dict[str, type] = {
    m.key: m for m in (SeasonalNaive, MovingAverage, WeekdayProfile, GradientBoosting, XGBoost)
}

MODEL_VERSION = "2026.12.1"

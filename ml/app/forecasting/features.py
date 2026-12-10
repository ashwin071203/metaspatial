"""Feature engineering for daily demand series.

Every feature for day ``t`` is computed only from values strictly before ``t``. This is the single place where
leakage could enter the models, and ``tests/test_leakage.py`` checks it by changing future values and asserting that
earlier features do not move.
"""

from __future__ import annotations

from datetime import date, timedelta

import numpy as np

LAGS = (1, 7, 14, 28)
FEATURE_NAMES = (
    "lag_1",
    "lag_7",
    "lag_14",
    "lag_28",
    "mean_7",
    "mean_28",
    "std_28",
    "day_of_week",
    "day_of_month",
    "month",
)


def features_at(history: np.ndarray, t: int, day: date) -> list[float]:
    """Features for predicting position ``t`` from ``history[:t]`` (values at index >= t are never read).

    ``history`` is already scaled by the series level. Missing lags (series too short) are NaN, which both tree
    learners handle natively.
    """
    past = history[:t]
    row: list[float] = []
    for lag in LAGS:
        row.append(float(past[-lag]) if len(past) >= lag else np.nan)
    row.append(float(np.mean(past[-7:])) if len(past) >= 1 else np.nan)
    row.append(float(np.mean(past[-28:])) if len(past) >= 1 else np.nan)
    row.append(float(np.std(past[-28:])) if len(past) >= 2 else np.nan)
    row.append(float(day.weekday()))
    row.append(float(day.day))
    row.append(float(day.month))
    return row


def training_matrix(history: np.ndarray, start: date, min_index: int = 7) -> tuple[np.ndarray, np.ndarray]:
    """One row per day from ``min_index`` to the end: features from the past, target the day itself."""
    xs: list[list[float]] = []
    ys: list[float] = []
    for t in range(min_index, len(history)):
        xs.append(features_at(history, t, start + timedelta(days=t)))
        ys.append(float(history[t]))
    if not xs:
        return np.empty((0, len(FEATURE_NAMES))), np.empty(0)
    return np.asarray(xs, dtype=float), np.asarray(ys, dtype=float)


def series_scale(history: np.ndarray) -> float:
    """Level used to make series comparable for a global model. Never zero."""
    level = float(np.mean(history)) if len(history) else 0.0
    return level if level > 1e-9 else 1.0

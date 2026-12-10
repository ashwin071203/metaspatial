"""Time-series leakage: no feature, fit or backtest prediction may depend on values at or after the point it predicts."""

from __future__ import annotations

from datetime import timedelta

import numpy as np
import pytest

from app.forecasting.backtest import backtest, plan_folds
from app.forecasting.features import features_at
from app.forecasting.models import REGISTRY, Series
from conftest import weekly_series


def test_features_ignore_the_present_and_future():
    start, values = weekly_series(120)
    t = 80
    before = features_at(values, t, start + timedelta(days=t))
    changed = values.copy()
    changed[t:] = 10_000  # the day being predicted and everything after it
    after = features_at(changed, t, start + timedelta(days=t))
    np.testing.assert_array_equal(np.asarray(before, dtype=float), np.asarray(after, dtype=float))


@pytest.mark.parametrize("key", list(REGISTRY))
def test_backtest_predictions_do_not_see_the_test_window(key):
    start, values = weekly_series(200)
    plan = plan_folds(len(values), 14)
    assert plan.folds >= 2
    base = backtest(REGISTRY[key], [Series("a", start, values)], plan)["a"]

    # Corrupt every value from the earliest test origin onwards. Each fold's prediction may only depend on data before its origin,
    # so the earliest fold must be unaffected.
    earliest = min(plan.origins)
    corrupted = values.copy()
    corrupted[earliest:] = corrupted[earliest:] * 50 + 999
    moved = backtest(REGISTRY[key], [Series("a", start, corrupted)], plan)["a"]

    fold_base = next(f for f in base if f.origin == earliest)
    fold_moved = next(f for f in moved if f.origin == earliest)
    np.testing.assert_allclose(fold_base.predicted, fold_moved.predicted, rtol=1e-9, atol=1e-9)


def test_folds_are_ordered_in_time_and_do_not_overlap():
    plan = plan_folds(200, 30)
    windows = sorted((o, o + plan.test_days) for o in plan.origins)
    for (a0, a1), (b0, _) in zip(windows, windows[1:]):
        assert a1 <= b0
    assert all(o >= 28 for o in plan.origins)
    assert windows[-1][1] == 200

"""Synthetic series for tests only. They exercise the algorithms; nothing here is ever written to a workspace."""

from __future__ import annotations

from datetime import date

import numpy as np
import pytest


def weekly_series(days: int, base: float = 20.0, weekend_lift: float = 1.8, noise: float = 1.0, seed: int = 7, start=date(2026, 1, 5)):
    rng = np.random.default_rng(seed)
    values = []
    for i in range(days):
        dow = (start.toordinal() + i - 1) % 7  # date(1, 1, 1) was a Monday, so this is 0 on Mondays, 5–6 at weekends
        lift = weekend_lift if dow >= 5 else 1.0
        values.append(max(0.0, base * lift + rng.normal(0, noise)))
    return start, np.asarray(values)


@pytest.fixture
def seasonal():
    return weekly_series(180)

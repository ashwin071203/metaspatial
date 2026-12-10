"""Request schemas. Every field is typed and bounded, so malformed input is rejected (422) before any model runs."""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, ConfigDict, Field

Id = Field(min_length=1, max_length=64)


class Strict(BaseModel):
    model_config = ConfigDict(extra="forbid")


# ── Forecasting ──────────────────────────────────────────────────────────────────────────────────────────

class SeriesIn(Strict):
    id: str = Id
    start: str = Field(pattern=r"^\d{4}-\d{2}-\d{2}$")
    values: list[float] = Field(min_length=1, max_length=1500)


class ForecastRequest(Strict):
    horizon_days: Literal[7, 14, 30, 90]
    interval_level: float = Field(default=0.8, ge=0.5, le=0.99)
    models: list[str] | None = Field(default=None, max_length=10)
    force_model: str | None = None
    explain: bool = True
    series: list[SeriesIn] = Field(min_length=1, max_length=2000)


# ── Optimisation ─────────────────────────────────────────────────────────────────────────────────────────

class SiteIn(Strict):
    id: str = Id
    code: str | None = None
    capacity_m3: float | None = Field(default=None, ge=0)
    used_m3: float = Field(default=0, ge=0)


class ProductIn(Strict):
    id: str = Id
    sku: str | None = None
    unit_volume_m3: float = Field(gt=0)
    unit_margin: float = Field(ge=0)
    unit_cost: float | None = Field(default=None, ge=0)


class PositionIn(Strict):
    site_id: str = Id
    product_id: str = Id
    available: float = Field(ge=0)
    inbound: float = Field(default=0, ge=0)
    safety_stock: float = Field(default=0, ge=0)
    forecast_units: float = Field(ge=0)


class LaneIn(Strict):
    id: str = Id
    from_: str = Field(alias="from", min_length=1, max_length=64)
    to: str = Id
    distance_km: float = Field(gt=0)
    transit_hours: float = Field(gt=0)
    toll: float = Field(default=0, ge=0)
    closed: bool = False

    model_config = ConfigDict(extra="forbid", populate_by_name=True)


class VehicleIn(Strict):
    id: str = Id
    site_id: str = Id
    capacity_m3: float = Field(gt=0)
    cost_per_km: float = Field(ge=0)
    available_from_hours: float = Field(default=0, ge=0)


class TransferRequest(Strict):
    horizon_days: int = Field(ge=1, le=90)
    sites: list[SiteIn] = Field(min_length=1, max_length=500)
    products: list[ProductIn] = Field(min_length=1, max_length=5000)
    positions: list[PositionIn] = Field(max_length=50_000)
    lanes: list[LaneIn] = Field(max_length=5000)
    vehicles: list[VehicleIn] = Field(max_length=5000)
    require_full_coverage: bool = False
    include_alternatives: bool = True
    time_limit_seconds: float = Field(default=10, gt=0, le=60)
    seed: int = 0


class NeedIn(Strict):
    site_id: str = Id
    site_code: str | None = None
    product_id: str = Id
    sku: str | None = None
    category: str | None = None
    units: int = Field(gt=0, le=100_000_000)
    need_by_days: int = Field(ge=0, le=365)
    unit_cost: float = Field(gt=0)
    unit_margin: float = Field(ge=0)


class SupplierIn(Strict):
    id: str = Id
    code: str | None = None
    categories: list[str] = Field(default_factory=list, max_length=100)
    lead_time_days: int = Field(ge=0, le=365)
    price_index: float = Field(gt=0, le=10)
    min_order_units: int = Field(default=0, ge=0)
    capacity_units: int | None = Field(default=None, ge=0)
    order_cost: float = Field(default=0, ge=0)
    on_time_rate: float = Field(default=1, ge=0, le=1)


class ProcurementRequest(Strict):
    needs: list[NeedIn] = Field(min_length=1, max_length=5000)
    suppliers: list[SupplierIn] = Field(min_length=1, max_length=500)
    budget: float | None = Field(default=None, gt=0)
    holding_cost_rate: float = Field(default=0.24, ge=0, le=1)
    holding_days: int = Field(default=30, ge=1, le=365)
    require_full_coverage: bool = False
    include_alternatives: bool = True
    time_limit_seconds: float = Field(default=10, gt=0, le=60)
    seed: int = 0


class TransportRequestIn(Strict):
    id: str = Id
    origin: str = Id
    destination: str = Id
    volume_m3: float = Field(gt=0)
    ready_hours: float = Field(default=0, ge=0)
    deliver_by_hours: float = Field(gt=0)
    value: float | None = Field(default=None, ge=0)


class LogisticsRequest(Strict):
    requests: list[TransportRequestIn] = Field(min_length=1, max_length=2000)
    vehicles: list[VehicleIn] = Field(min_length=1, max_length=2000)
    lanes: list[LaneIn] = Field(min_length=1, max_length=5000)
    include_alternatives: bool = True
    time_limit_seconds: float = Field(default=10, gt=0, le=60)
    seed: int = 0


# ── Documents ────────────────────────────────────────────────────────────────────────────────────────────

class EmbedRequest(Strict):
    texts: list[str] = Field(min_length=1, max_length=256)
    query: bool = False


class RerankRequest(Strict):
    query: str = Field(min_length=1, max_length=2000)
    passages: list[str] = Field(min_length=1, max_length=100)

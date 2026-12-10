# Demand Intelligence

Backtested demand forecasts per stock position (site × product), computed from **recorded sales history**: the stock ledger,
or a sales-history CSV import. Nothing is invented: a position without enough history is listed as skipped, with the reason.

## Using it

**Operate → Demand Intelligence**:
1. Choose a horizon of **7, 14, 30 or 90 days**, and optionally a site, category, product, interval level or forced model.
2. Run the forecast (`intelligence.run`). It is queued and runs in the background.

Each run stores:
- its inputs and their SHA-256 fingerprint;
- the model chosen per position, and why;
- every model's backtest accuracy;
- daily predictions with intervals;
- the stock-out day it implies, and a recommended order.

## Models (`ml/app/forecasting/models.py`)

| Key | Model | Min. history |
|---|---|---|
| `seasonal_naive` | Last observed week repeated | 7 days |
| `moving_average` | Trailing 28-day mean (the previous method, kept as the incumbent to beat) | 7 days |
| `weekday_profile` | Level × weekday profile | 14 days |
| `gradient_boosting` | scikit-learn HistGradientBoosting, one global model across series | 56 days |
| `xgboost` | XGBoost, one global model across series; supports exact TreeSHAP attributions | 56 days |

- **Features** (tree models): lags 1, 7, 14 and 28; 7- and 28-day means; 28-day standard deviation; day of week, day of month
  and month. They are computed from history scaled by each
  series' level.
- **Recursive prediction:** a prediction never sees a value from its own future.

## Backtesting and selection (`backtest.py`)

- **Rolling origin:** up to 3 folds, each a test window of the horizon's length, shortened to fit the history but never below 7
  days. Every fold trains on at least 28 days that precede it. Models are fitted only on data before each origin, so nothing
  leaks from the future.
- **Metrics:**
  - **MAE** and **RMSE**.
  - **WAPE** = Σ|error| / Σ|actual|.
  - **MASE**, against the in-sample seasonal-naive error.
  - **Bias** = mean(prediction − actual).
  - **MAPE is not reported:** it divides by daily actuals, which are often zero for slow movers.
- **Selection:** per position, the model with the lowest backtest WAPE wins (the reason is stored). If there are fewer than 7
  test days, there is no backtest and the incumbent moving average is used, with that stated.
- **Intervals:** empirical quantiles of the position's backtest residuals at the chosen level (default 80%). With fewer than
  14 residuals no interval is reported, rather than an assumed distribution.

## Explanations

- **XGBoost forecasts** come with exact **TreeSHAP** contributions (XGBoost `pred_contribs`): the mean absolute contribution
  of each feature, and the base value.
- **Weekly pattern:** detected by lag-7 autocorrelation against a significance threshold.
- **Unusual days:** flagged by robust z-scores (median / MAD).

## Downstream use

Forecast runs feed:
- **optimisation:** demand over the horizon;
- **risk simulation:** demand distribution per position (σ from the interval width);
- **replenishment:** stock-out day at the point forecast and at the upper bound, and an order quantity covering lead time plus
  review period.

## API

`POST /intelligence/forecasts` (202, queued) · `GET /intelligence/forecasts[/{id}]` · `GET .../{id}/evaluation` ·
`GET .../{id}/series/{seriesId}` · `GET /intelligence/status`. See [API_REFERENCE](API_REFERENCE.md).

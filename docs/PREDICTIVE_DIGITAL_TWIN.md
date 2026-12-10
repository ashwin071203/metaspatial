# Predictive Digital Twin (Monte Carlo risk simulation)

**Operate → Risk Simulation** projects every stock position (or one site's) forward over thousands of possible futures.
- **Output:** per position, the probability of a stock-out, expected lost units and expected lost margin.
- **Plan comparison:** optionally with a plan applied, either a pending proposal or an optimisation plan, on the **same
  random draws**, so the comparison is like for like.
- **Read-only:** a simulation never changes anything. Implemented in .NET (`RiskSimulationService`); it does not need the ML
  service.

## Method (stored with every run)

**Demand per day:**
- **With a forecast:** a normal draw around the point forecast, σ = interval width / (2·z) at the forecast's interval level,
  truncated at 0.
- **Without a forecast** (or for positions it skipped): mean = recorded average daily demand, σ = √mean (Poisson-like).

**Scenario levers:**
- **Demand shock** (−90% … +500%) scales every draw.
- **Extra supplier delay** (0–60 days) is added to supplier arrivals.

**Arrivals:**
- Scheduled shipments and open purchase orders arrive on their ETA plus a delay **resampled from recorded deliveries** (actual
  minus promised).
- The resampling is used only when at least 5 such records exist. Otherwise arrivals are taken as on time, and the method says
  so.

**With a plan:**
- The plan's arrivals are added. They are drawn from a separate RNG stream seeded from (seed, trial), so the *as is* side is
  identical with or without the plan (common random numbers).

**Run settings and outputs:**
- **Trials:** 100–5,000. **Horizon:** 1–90 days.
- **Seeded:** the same seed and inputs reproduce a run exactly. The inputs are fingerprinted (SHA-256).
- **Outputs:**
  - per position: P(stock-out), expected and P90 lost units, expected lost margin;
  - per site: worst position and positions at risk (stock-out in at least 50% of trials);
  - a cumulative "share of positions out by day d" curve.
- **Precision:** probabilities carry a 95% Monte Carlo margin of 1.96·√(p(1−p)/trials).
- **Limits** (protecting the server): positions × trials ≤ 2M, and × days ≤ 40M.

## On the twin

**Show on twin** sends the run to the Operations Twin as a *simulation* overlay. Each site gets a risk ring:
- **Colour:** healthy / warning ≥ 20% / critical ≥ 50%.
- **Text:** "P(stock-out) x% → y%".

The overlay works in both the 3D view and the **2D fallback**, and the banner lists the riskiest sites as text, so the
information never depends on colour or WebGL alone. Optimisation and proposal plans can be previewed the same way.

## API

`POST /intelligence/simulations` (`intelligence.run`, 201) · `GET /intelligence/simulations[/{id}]` (`intelligence.read`).

"""Inventory transfer optimisation (mixed-integer, OR-Tools CP-SAT).

Decision: how many units of each product to send on each lane, and which free trucks to dispatch.

Objective: minimise transport cost + lost margin on demand that is still unmet (units short × unit margin). A transfer
is therefore made only where the margin it protects exceeds what the trucks cost, unless full coverage is required.

Hard constraints (never relaxed):
- a source sends no more than its surplus: available stock minus what it needs itself (safety stock + its own forecast,
  net of its own inbound), and never more than it holds, so stock cannot go negative;
- a destination receives no more than it needs and no more volume than its free capacity;
- the volume on a lane fits the trucks dispatched on it; each truck makes at most one trip, from where it is;
- a lane is used only if its transit time lands within the planning horizon;
- with ``require_full_coverage`` every need must be met, or the problem is reported infeasible with the reasons.
"""

from __future__ import annotations

from collections import defaultdict

from ortools.sat.python import cp_model

from .common import ValidationError, describe, litres, money, require, rupees, solve


def _validate(req: dict) -> list[str]:
    p: list[str] = []
    sites = {s["id"] for s in req.get("sites", [])}
    products = {x["id"]: x for x in req.get("products", [])}
    require(p, bool(sites), "At least one site is required.")
    require(p, bool(products), "At least one product is required.")
    for x in products.values():
        require(p, x.get("unit_volume_m3", 0) > 0, f"Product {x.get('sku', x['id'])}: unit volume must be positive.")
        require(p, x.get("unit_margin", 0) >= 0, f"Product {x.get('sku', x['id'])}: unit margin cannot be negative.")
    for pos in req.get("positions", []):
        tag = f"Position {pos.get('site_id')}/{pos.get('product_id')}"
        require(p, pos.get("site_id") in sites, f"{tag}: unknown site.")
        require(p, pos.get("product_id") in products, f"{tag}: unknown product.")
        for k in ("available", "inbound", "safety_stock"):
            require(p, pos.get(k, 0) >= 0, f"{tag}: {k} cannot be negative.")
        require(p, pos.get("forecast_units", 0) >= 0, f"{tag}: forecast cannot be negative.")
    for lane in req.get("lanes", []):
        require(p, lane.get("from") in sites and lane.get("to") in sites, f"Lane {lane.get('id')}: unknown endpoint.")
        require(p, lane.get("from") != lane.get("to"), f"Lane {lane.get('id')}: origin and destination are the same.")
        require(p, lane.get("distance_km", 0) > 0 and lane.get("transit_hours", 0) > 0, f"Lane {lane.get('id')}: distance and transit time must be positive.")
    for v in req.get("vehicles", []):
        require(p, v.get("site_id") in sites, f"Vehicle {v.get('id')}: unknown site.")
        require(p, v.get("capacity_m3", 0) > 0, f"Vehicle {v.get('id')}: capacity must be positive.")
        require(p, v.get("cost_per_km", 0) >= 0, f"Vehicle {v.get('id')}: cost per km cannot be negative.")
    require(p, 1 <= int(req.get("horizon_days", 0)) <= 90, "Horizon must be 1–90 days.")
    return p


def optimise_transfers(req: dict) -> dict:
    problems = _validate(req)
    if problems:
        raise ValidationError(problems)

    horizon_h = int(req["horizon_days"]) * 24
    products = {x["id"]: x for x in req["products"]}
    sites = {s["id"]: s for s in req["sites"]}
    full = bool(req.get("require_full_coverage", False))

    need: dict[tuple[str, str], int] = {}
    surplus: dict[tuple[str, str], int] = {}
    for pos in req["positions"]:
        key = (pos["site_id"], pos["product_id"])
        own = pos["safety_stock"] + pos["forecast_units"]
        gap = own - pos["available"] - pos["inbound"]
        if gap > 0:
            need[key] = int(-(-gap // 1))  # ceil
        # A source keeps what it needs itself (its own inbound counts towards that) and cannot give more than it holds.
        keep = max(0.0, own - pos["inbound"])
        give = int(max(0, min(pos["available"], pos["available"] - keep)))
        if give > 0:
            surplus[key] = give

    lanes = [l for l in req["lanes"] if l["transit_hours"] <= horizon_h and not l.get("closed", False)]
    excluded_lanes = [l["id"] for l in req["lanes"] if l not in lanes]

    m = cp_model.CpModel()
    x: dict[tuple[str, str], cp_model.IntVar] = {}  # (lane id, product id) → units
    for lane in lanes:
        for pid in products:
            s, d = surplus.get((lane["from"], pid), 0), need.get((lane["to"], pid), 0)
            if s > 0 and d > 0:
                x[(lane["id"], pid)] = m.new_int_var(0, min(s, d), f"x_{lane['id']}_{pid}")

    vehicles_at = defaultdict(list)
    for v in req["vehicles"]:
        vehicles_at[v["site_id"]].append(v)
    z: dict[tuple[str, str], cp_model.IntVar] = {}  # (vehicle id, lane id) → dispatched
    trip_cost: dict[tuple[str, str], int] = {}
    lane_by_id = {l["id"]: l for l in lanes}
    for lane in lanes:
        if not any(k[0] == lane["id"] for k in x):
            continue
        for v in vehicles_at[lane["from"]]:
            z[(v["id"], lane["id"])] = m.new_bool_var(f"z_{v['id']}_{lane['id']}")
            trip_cost[(v["id"], lane["id"])] = money(lane["distance_km"] * v["cost_per_km"] + lane.get("toll", 0))

    for v in req["vehicles"]:
        mine = [z[k] for k in z if k[0] == v["id"]]
        if len(mine) > 1:
            m.add_at_most_one(mine)

    for lane in lanes:
        units = [(pid, var) for (lid, pid), var in x.items() if lid == lane["id"]]
        if not units:
            continue
        volume = sum(litres(products[pid]["unit_volume_m3"]) * var for pid, var in units)
        capacity = sum(litres(v["capacity_m3"]) * z[(v["id"], lane["id"])] for v in vehicles_at[lane["from"]] if (v["id"], lane["id"]) in z)
        m.add(volume <= capacity)

    for (site, pid), amount in surplus.items():
        out = [var for (lid, p), var in x.items() if p == pid and lane_by_id[lid]["from"] == site]
        if out:
            m.add(sum(out) <= amount)

    short: dict[tuple[str, str], cp_model.IntVar] = {}
    for (site, pid), amount in need.items():
        inflow = [var for (lid, p), var in x.items() if p == pid and lane_by_id[lid]["to"] == site]
        short[(site, pid)] = m.new_int_var(0, amount, f"short_{site}_{pid}")
        if inflow:
            m.add(sum(inflow) + short[(site, pid)] >= amount)
        else:
            m.add(short[(site, pid)] >= amount)
        if full:
            m.add(short[(site, pid)] == 0)

    for site_id, site in sites.items():
        if site.get("capacity_m3") is None:
            continue
        free = max(0, litres(site["capacity_m3"]) - litres(site.get("used_m3", 0)))
        inflow = [litres(products[pid]["unit_volume_m3"]) * var for (lid, pid), var in x.items() if lane_by_id[lid]["to"] == site_id]
        if inflow:
            m.add(sum(inflow) <= free)

    transport = sum(trip_cost[k] * var for k, var in z.items())
    lost = sum(money(products[pid]["unit_margin"]) * var for (_, pid), var in short.items())
    m.minimize(transport + lost)

    solver, status = solve(m, req.get("time_limit_seconds", 10), int(req.get("seed", 0)))
    result = describe(solver, status)
    baseline_lost = sum(money(products[pid]["unit_margin"]) * n for (_, pid), n in need.items())
    result.update({
        "objective_description": "Minimise transport cost + lost margin on unmet need" + (" (every need must be met)" if full else ""),
        "constraints": _constraints(len(x), len(z), len(need), len(surplus), full),
        "assumptions": [
            "Need at a site = safety stock + forecast demand over the horizon − available − inbound.",
            "A source keeps its own safety stock and forecast demand (net of its own inbound) and gives only the rest.",
            "Trip cost = lane distance × the truck's cost per km + tolls; each truck makes at most one trip.",
            "Lost margin per unit short = unit price − unit cost.",
            f"Lanes whose transit time exceeds the {req['horizon_days']}-day horizon or that are closed are not used.",
        ],
        "excluded_lanes": excluded_lanes,
        "baseline": {"key": "do_nothing", "transport_cost": 0.0, "lost_margin": rupees(baseline_lost), "total_cost": rupees(baseline_lost),
                     "units_short": int(sum(need.values()))},
        "needs": [{"site_id": s, "product_id": p, "units": n} for (s, p), n in need.items()],
    })

    if status not in (cp_model.OPTIMAL, cp_model.FEASIBLE):
        result["moves"] = []
        result["shortages"] = []
        result["infeasibility"] = _diagnose(need, surplus, lanes, vehicles_at) if status == cp_model.INFEASIBLE else None
        return result

    moves = []
    for lane in lanes:
        lines = [{"product_id": pid, "units": int(solver.value(var))} for (lid, pid), var in x.items() if lid == lane["id"] and solver.value(var) > 0]
        trucks = [v["id"] for v in vehicles_at[lane["from"]] if (v["id"], lane["id"]) in z and solver.value(z[(v["id"], lane["id"])])]
        if not lines:
            continue
        cost = sum(trip_cost[(t, lane["id"])] for t in trucks)
        volume = sum(products[l["product_id"]]["unit_volume_m3"] * l["units"] for l in lines)
        capacity = sum(v["capacity_m3"] for v in vehicles_at[lane["from"]] if v["id"] in trucks)
        moves.append({"lane_id": lane["id"], "from": lane["from"], "to": lane["to"], "vehicle_ids": trucks, "lines": lines,
                      "units": sum(l["units"] for l in lines), "volume_m3": round(volume, 3),
                      "utilisation": round(volume / capacity, 4) if capacity else None, "transport_cost": rupees(cost),
                      "transit_hours": lane["transit_hours"]})
    shortages = [{"site_id": s, "product_id": p, "units": int(solver.value(v)),
                  "lost_margin": rupees(money(products[p]["unit_margin"]) * solver.value(v))}
                 for (s, p), v in short.items() if solver.value(v) > 0]
    transport_cost = rupees(sum(trip_cost[k] * solver.value(v) for k, v in z.items()))
    lost_margin = rupees(sum(money(products[p]["unit_margin"]) * solver.value(v) for (_, p), v in short.items()))
    result.update({
        "moves": moves,
        "shortages": shortages,
        "transport_cost": transport_cost,
        "lost_margin": lost_margin,
        "total_cost": round(transport_cost + lost_margin, 2),
        "expected_savings": round(rupees(baseline_lost) - transport_cost - lost_margin, 2),
        "binding": _binding(solver, x, surplus, lane_by_id, z, vehicles_at, moves),
    })
    result["explanation"] = _explain(result, full)
    return result


def _constraints(n_x: int, n_z: int, n_need: int, n_surplus: int, full: bool) -> list[dict]:
    rows = [
        {"name": "Source surplus", "detail": "Units sent from a site ≤ its surplus (never below its own safety stock and forecast, never negative).", "count": n_surplus},
        {"name": "Destination need", "detail": "Units received ≤ need; the remainder is reported as short.", "count": n_need},
        {"name": "Truck capacity", "detail": "Volume on a lane ≤ total capacity of the trucks dispatched on it.", "count": n_z},
        {"name": "One trip per truck", "detail": "Each free truck is dispatched on at most one lane, from where it stands.", "count": n_z},
        {"name": "Destination capacity", "detail": "Volume received ≤ the site's free storage capacity.", "count": None},
    ]
    if full:
        rows.append({"name": "Full coverage", "detail": "Every need must be met in full.", "count": n_need})
    rows.append({"name": "Decision variables", "detail": "Integer units per lane and product; binary truck dispatches.", "count": n_x + n_z})
    return rows


def _binding(solver, x, surplus, lane_by_id, z, vehicles_at, moves) -> list[str]:
    """Constraints that limited the solution: exhausted sources and fully loaded or fully used fleets."""
    notes = []
    for (site, pid), amount in surplus.items():
        sent = sum(solver.value(var) for (lid, p), var in x.items() if p == pid and lane_by_id[lid]["from"] == site)
        if sent >= amount and amount > 0:
            notes.append(f"Source surplus exhausted: site {site}, product {pid} ({amount} units).")
    for site, vs in vehicles_at.items():
        used = [v for v in vs if any(solver.value(z[k]) for k in z if k[0] == v["id"])]
        if vs and len(used) == len(vs) and any(m["from"] == site for m in moves):
            notes.append(f"Every free truck at site {site} is dispatched.")
    return notes[:20]


def _diagnose(need, surplus, lanes, vehicles_at) -> list[str]:
    """Why full coverage cannot be met: needs with no reachable surplus, or no truck where surplus is."""
    reasons = []
    for (site, pid), amount in need.items():
        reachable = sum(surplus.get((l["from"], pid), 0) for l in lanes if l["to"] == site)
        if reachable < amount:
            reasons.append(f"Site {site} needs {amount} of product {pid}, but connected sources can spare only {reachable}.")
        elif not any(vehicles_at[l["from"]] for l in lanes if l["to"] == site and surplus.get((l["from"], pid), 0) > 0):
            reasons.append(f"Site {site} needs product {pid}; sources with surplus have no free truck.")
    if not reasons:
        reasons.append("Needs exceed what the free trucks or destination capacity can carry in one trip each.")
    return reasons[:20]


def _explain(r: dict, full: bool) -> str:
    if not r["moves"]:
        if r["baseline"]["units_short"] == 0:
            return "No site is short over the horizon, so no transfer is needed."
        return ("No transfer pays for itself: every possible trip costs more than the margin it would protect, "
                "or no source has surplus on a connected lane with a free truck.")
    proof = "proven optimal by CP-SAT" if r["proven_optimal"] else f"the best found within the time limit (gap {r.get('gap', 0):.2%})"
    return (f"{len(r['moves'])} lane(s), {sum(len(m['vehicle_ids']) for m in r['moves'])} truck(s), {sum(m['units'] for m in r['moves'])} units. "
            f"Total cost ₹{r['total_cost']:,.0f} against ₹{r['baseline']['total_cost']:,.0f} for doing nothing "
            f"(saving ₹{r['expected_savings']:,.0f}). This plan is {proof}"
            + (" under the requirement to cover every need." if full else ", trading transport cost against lost margin."))

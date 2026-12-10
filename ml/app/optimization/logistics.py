"""Vehicle allocation (OR-Tools CP-SAT).

Scope, stated plainly: this assigns transport requests to trucks on **direct lanes**, consolidating requests that share
a lane onto one truck when volume and delivery windows allow. Each truck makes at most one trip. It is not multi-stop
vehicle routing, so no claim is made about optimal routes, only about the optimal assignment within this model.

Objective: minimise trip cost + a penalty for each request left unassigned (its stated value, or a large default).

Hard constraints:
- a truck carries requests only from the site where it stands, on one lane, within its volume capacity;
- a truck departs no earlier than it is available and no earlier than every request it carries is ready;
- departure + lane transit time must be within each carried request's delivery deadline.
"""

from __future__ import annotations

from ortools.sat.python import cp_model

from .common import ValidationError, describe, litres, money, require, rupees, solve

DEFAULT_UNASSIGNED_PENALTY = 1_000_000.0  # rupees: assigning always beats leaving a request behind, when feasible


def _validate(req: dict) -> list[str]:
    p: list[str] = []
    lanes = {(l["from"], l["to"]) for l in req.get("lanes", [])}
    require(p, bool(req.get("requests")), "At least one transport request is required.")
    require(p, bool(req.get("vehicles")), "At least one vehicle is required.")
    for r in req.get("requests", []):
        tag = f"Request {r.get('id')}"
        require(p, r.get("volume_m3", 0) > 0, f"{tag}: volume must be positive.")
        require(p, r.get("ready_hours", 0) >= 0, f"{tag}: ready time cannot be negative.")
        require(p, r.get("deliver_by_hours", 0) > r.get("ready_hours", 0), f"{tag}: deadline must be after the ready time.")
        require(p, (r.get("origin"), r.get("destination")) in lanes, f"{tag}: no lane from {r.get('origin')} to {r.get('destination')}.")
    for v in req.get("vehicles", []):
        require(p, v.get("capacity_m3", 0) > 0, f"Vehicle {v.get('id')}: capacity must be positive.")
        require(p, v.get("available_from_hours", 0) >= 0, f"Vehicle {v.get('id')}: availability cannot be negative.")
    return p


def optimise_logistics(req: dict) -> dict:
    problems = _validate(req)
    if problems:
        raise ValidationError(problems)
    requests = req["requests"]
    vehicles = req["vehicles"]
    lanes = {(l["from"], l["to"]): l for l in req["lanes"]}
    exclude = {tuple(x) for x in req.get("exclude_assignments", [])}  # (request id, vehicle id) pairs, for alternatives

    m = cp_model.CpModel()
    a: dict[tuple[int, int], cp_model.IntVar] = {}
    reasons: dict[int, list[str]] = {i: [] for i in range(len(requests))}
    for i, r in enumerate(requests):
        lane = lanes[(r["origin"], r["destination"])]
        for j, v in enumerate(vehicles):
            if v["site_id"] != r["origin"]:
                continue
            if (r["id"], v["id"]) in exclude:
                continue
            if r["volume_m3"] > v["capacity_m3"]:
                reasons[i].append(f"{v['id']} is too small ({v['capacity_m3']} m³).")
                continue
            earliest = max(r["ready_hours"], v.get("available_from_hours", 0))
            if earliest + lane["transit_hours"] > r["deliver_by_hours"]:
                reasons[i].append(f"{v['id']} would arrive at {earliest + lane['transit_hours']:.1f} h, after the {r['deliver_by_hours']} h deadline.")
                continue
            a[(i, j)] = m.new_bool_var(f"a_{i}_{j}")
        if not any(k[0] == i for k in a) and not reasons[i]:
            reasons[i].append(f"No vehicle stands at {r['origin']}.")

    # Each truck serves one lane; departure respects readiness of everything it carries and every carried deadline.
    used: dict[tuple[int, tuple], cp_model.IntVar] = {}
    for j, v in enumerate(vehicles):
        mine = [(i, var) for (i, jj), var in a.items() if jj == j]
        if not mine:
            continue
        by_lane: dict[tuple, list] = {}
        for i, var in mine:
            by_lane.setdefault((requests[i]["origin"], requests[i]["destination"]), []).append((i, var))
        lane_vars = []
        dep = m.new_int_var(int(v.get("available_from_hours", 0) * 60), 10**7, f"dep_{j}")
        for key, items in by_lane.items():
            u = m.new_bool_var(f"u_{j}_{key[0]}_{key[1]}")
            used[(j, key)] = u
            lane_vars.append(u)
            for i, var in items:
                m.add_implication(var, u)
                r = requests[i]
                m.add(dep >= int(r["ready_hours"] * 60)).only_enforce_if(var)
                m.add(dep + int(lanes[key]["transit_hours"] * 60) <= int(r["deliver_by_hours"] * 60)).only_enforce_if(var)
            m.add(sum(litres(requests[i]["volume_m3"]) * var for i, var in items) <= litres(v["capacity_m3"]) * u)
        m.add_at_most_one(lane_vars)

    unassigned = {}
    for i, r in enumerate(requests):
        options = [var for (ii, _), var in a.items() if ii == i]
        unassigned[i] = m.new_bool_var(f"miss_{i}")
        if options:
            m.add(sum(options) + unassigned[i] == 1)
        else:
            m.add(unassigned[i] == 1)

    trip = {(j, key): money(lanes[key]["distance_km"] * vehicles[j]["cost_per_km"] + lanes[key].get("toll", 0)) for (j, key) in used}
    # "value" arrives as None when the caller states none (the API dumps every optional field), not as a missing key.
    penalty = {i: money(DEFAULT_UNASSIGNED_PENALTY if r.get("value") is None else r["value"]) for i, r in enumerate(requests)}
    m.minimize(sum(trip[k] * u for k, u in used.items()) + sum(penalty[i] * x for i, x in unassigned.items()))

    solver, status = solve(m, req.get("time_limit_seconds", 10), int(req.get("seed", 0)))
    result = describe(solver, status)
    result.update({
        "scope": "Vehicle assignment and consolidation on direct lanes; one trip per vehicle. Not multi-stop routing.",
        "objective_description": "Minimise trip cost + penalty for requests left unassigned",
        "constraints": [
            {"name": "Origin", "detail": "A truck carries requests only from the site where it stands.", "count": len(a)},
            {"name": "Capacity", "detail": "Volume on a truck ≤ its capacity.", "count": len(used)},
            {"name": "One lane per truck", "detail": "Consolidation only among requests on the same lane.", "count": len(vehicles)},
            {"name": "Delivery window", "detail": "Departure ≥ ready time of every carried request; departure + transit ≤ every carried deadline.", "count": len(a)},
        ],
        "assumptions": [
            "Trip cost = lane distance × the truck's cost per km + tolls.",
            "Times are hours from now; transit time is the lane's planned transit time.",
            "Requests without a stated value are treated as must-ship (large penalty if left behind).",
        ],
    })
    if status not in (cp_model.OPTIMAL, cp_model.FEASIBLE):
        result["trips"] = []
        result["unassigned"] = [{"request_id": r["id"], "reasons": reasons[i]} for i, r in enumerate(requests)]
        return result

    trips = []
    for j, v in enumerate(vehicles):
        carried = [i for (i, jj), var in a.items() if jj == j and solver.value(var)]
        if not carried:
            continue
        key = (requests[carried[0]]["origin"], requests[carried[0]]["destination"])
        departure = max([v.get("available_from_hours", 0)] + [requests[i]["ready_hours"] for i in carried])
        volume = sum(requests[i]["volume_m3"] for i in carried)
        trips.append({"vehicle_id": v["id"], "lane_id": lanes[key].get("id"), "from": key[0], "to": key[1],
                      "request_ids": [requests[i]["id"] for i in carried], "volume_m3": round(volume, 3),
                      "utilisation": round(volume / v["capacity_m3"], 4), "departure_hours": departure,
                      "arrival_hours": round(departure + lanes[key]["transit_hours"], 2), "cost": rupees(trip[(j, key)])})
    missed = [{"request_id": requests[i]["id"], "reasons": reasons[i] or ["Leaving it behind is cheaper than its stated value."]}
              for i, x in unassigned.items() if solver.value(x)]
    cost = round(sum(t["cost"] for t in trips), 2)
    separate = round(sum(min((rupees(money(lanes[(requests[i]['origin'], requests[i]['destination'])]['distance_km'] * vehicles[j]['cost_per_km']
                                             + lanes[(requests[i]['origin'], requests[i]['destination'])].get('toll', 0)))
                              for (ii, j) in a if ii == i), default=0) for i in range(len(requests)) if not solver.value(unassigned[i])), 2)
    result.update({
        "trips": trips,
        "unassigned": missed,
        "transport_cost": cost,
        "baseline": {"key": "one_truck_per_request", "transport_cost": separate,
                     "description": "Each assigned request on its own cheapest eligible truck, without consolidation."},
        "expected_savings": round(separate - cost, 2),
    })
    proof = "proven optimal within this model" if result["proven_optimal"] else f"the best found within the time limit (gap {result.get('gap', 0):.2%})"
    result["explanation"] = (f"{len(trips)} truck(s) carry {sum(len(t['request_ids']) for t in trips)} request(s) for ₹{cost:,.0f}, "
                             f"against ₹{separate:,.0f} with one truck per request. {len(missed)} request(s) unassigned. The assignment is {proof}.")
    return result

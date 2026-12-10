"""Procurement optimisation (mixed-integer, OR-Tools CP-SAT).

Decision: how many units of each needed product to order from which supplier.

Objective: minimise purchase premium over standard cost + reliability risk + fixed ordering cost + holding cost on
units bought beyond the need (minimum order quantities can force that) + lost margin on need left uncovered.
Buying at standard cost is cost-neutral (the goods become stock); paying above it is not.

Hard constraints:
- a supplier supplies only products in its categories and only where its lead time meets the need-by date;
- an order line is either zero or at least the supplier's minimum order quantity;
- a supplier's total units stay within its stated capacity for the period;
- total spend (goods + ordering cost) stays within the budget, when one is given;
- with ``require_full_coverage`` every need must be met.
"""

from __future__ import annotations

from ortools.sat.python import cp_model

from .common import ValidationError, describe, money, require, rupees, solve


def _validate(req: dict) -> list[str]:
    p: list[str] = []
    require(p, bool(req.get("needs")), "At least one need is required.")
    require(p, bool(req.get("suppliers")), "At least one supplier is required.")
    for n in req.get("needs", []):
        tag = f"Need {n.get('sku', n.get('product_id'))} at {n.get('site_code', n.get('site_id'))}"
        require(p, n.get("units", 0) > 0, f"{tag}: units must be positive.")
        require(p, n.get("unit_cost", 0) > 0, f"{tag}: unit cost must be positive.")
        require(p, n.get("unit_margin", 0) >= 0, f"{tag}: unit margin cannot be negative.")
        require(p, n.get("need_by_days", 0) >= 0, f"{tag}: need-by days cannot be negative.")
    for s in req.get("suppliers", []):
        tag = f"Supplier {s.get('code', s.get('id'))}"
        require(p, s.get("lead_time_days", -1) >= 0, f"{tag}: lead time cannot be negative.")
        require(p, s.get("price_index", 0) > 0, f"{tag}: price index must be positive.")
        require(p, s.get("min_order_units", 0) >= 0, f"{tag}: minimum order cannot be negative.")
        cap = s.get("capacity_units")
        require(p, cap is None or cap >= 0, f"{tag}: capacity cannot be negative.")
        if cap is not None and s.get("min_order_units", 0) > cap:
            p.append(f"{tag}: minimum order ({s['min_order_units']}) exceeds capacity ({cap}).")
        rate = s.get("on_time_rate", 1)
        require(p, 0 <= rate <= 1, f"{tag}: on-time rate must be between 0 and 1.")
    budget = req.get("budget")
    require(p, budget is None or budget > 0, "Budget must be positive when given.")
    require(p, 0 <= req.get("holding_cost_rate", 0.24) <= 1, "Annual holding cost rate must be between 0 and 1.")
    return p


def optimise_procurement(req: dict) -> dict:
    problems = _validate(req)
    if problems:
        raise ValidationError(problems)
    needs = req["needs"]
    suppliers = req["suppliers"]
    full = bool(req.get("require_full_coverage", False))
    budget = req.get("budget")
    holding_rate = float(req.get("holding_cost_rate", 0.24))
    holding_days = int(req.get("holding_days", 30))

    m = cp_model.CpModel()
    q: dict[tuple[int, int], cp_model.IntVar] = {}
    b: dict[tuple[int, int], cp_model.IntVar] = {}
    excluded: list[dict] = []
    for i, s in enumerate(suppliers):
        cats = {c.lower() for c in s.get("categories", [])}
        for k, n in enumerate(needs):
            if n.get("category") and cats and n["category"].lower() not in cats:
                continue
            if s["lead_time_days"] > n["need_by_days"]:
                excluded.append({"supplier_id": s["id"], "need": k, "reason": f"Lead time {s['lead_time_days']} d exceeds need-by {n['need_by_days']} d."})
                continue
            moq = int(s.get("min_order_units", 0))
            cap = s.get("capacity_units")
            upper = int(min(cap, max(n["units"], moq) * 3)) if cap is not None else int(max(n["units"], moq) * 3)
            if upper < max(1, moq):
                continue
            q[(i, k)] = m.new_int_var(0, upper, f"q_{i}_{k}")
            b[(i, k)] = m.new_bool_var(f"b_{i}_{k}")
            m.add(q[(i, k)] <= upper * b[(i, k)])
            m.add(q[(i, k)] >= max(1, moq) * b[(i, k)])

    for i, s in enumerate(suppliers):
        if s.get("capacity_units") is not None:
            lines = [v for (si, _), v in q.items() if si == i]
            if lines:
                m.add(sum(lines) <= int(s["capacity_units"]))

    short, excess = {}, {}
    for k, n in enumerate(needs):
        lines = [v for (_, nk), v in q.items() if nk == k]
        short[k] = m.new_int_var(0, int(n["units"]), f"short_{k}")
        excess[k] = m.new_int_var(0, 10**9, f"excess_{k}")
        total = sum(lines) if lines else 0
        m.add(total + short[k] >= int(n["units"]))
        m.add(excess[k] >= total - int(n["units"]))
        if full:
            m.add(short[k] == 0)

    def price(i: int, k: int) -> float:
        return needs[k]["unit_cost"] * suppliers[i]["price_index"]

    goods = sum(money(price(i, k)) * v for (i, k), v in q.items())
    ordering = sum(money(suppliers[i].get("order_cost", 0)) * v for (i, _), v in b.items())
    if budget is not None:
        m.add(goods + ordering <= money(budget))
    premium = sum(money(price(i, k) - needs[k]["unit_cost"]) * v for (i, k), v in q.items())
    risk = sum(money(price(i, k) * (1 - suppliers[i].get("on_time_rate", 1)) * 0.5) * v for (i, k), v in q.items())
    holding = sum(money(needs[k]["unit_cost"] * holding_rate * holding_days / 365) * v for k, v in excess.items())
    lost = sum(money(needs[k]["unit_margin"]) * v for k, v in short.items())
    m.minimize(premium + risk + ordering + holding + lost)

    solver, status = solve(m, req.get("time_limit_seconds", 10), int(req.get("seed", 0)))
    result = describe(solver, status)
    baseline = sum(n["units"] * n["unit_margin"] for n in needs)
    result.update({
        "objective_description": "Minimise purchase premium + reliability risk + ordering cost + holding cost of excess + lost margin"
                                 + (" (every need must be met)" if full else ""),
        "constraints": [
            {"name": "Category and lead time", "detail": "A supplier serves only its categories and only needs its lead time can meet.", "count": len(q)},
            {"name": "Minimum order quantity", "detail": "Each order line is zero or at least the supplier's minimum.", "count": len(b)},
            {"name": "Supplier capacity", "detail": "Units per supplier ≤ stated capacity for the period.", "count": sum(1 for s in suppliers if s.get('capacity_units') is not None)},
            {"name": "Budget", "detail": "Goods + ordering cost ≤ budget." if budget is not None else "No budget given.", "count": 1 if budget is not None else 0},
        ] + ([{"name": "Full coverage", "detail": "Every need must be met.", "count": len(needs)}] if full else []),
        "assumptions": [
            "Unit price = standard unit cost × the supplier's price index.",
            "Reliability risk = price × (1 − on-time rate) × 0.5, the same rule the RFQ recommendation uses.",
            f"Units above the need are held for {holding_days} days at {holding_rate:.0%} a year of unit cost.",
            "Lost margin per unit not bought = unit price − unit cost.",
            "Supplier minimum order quantities and capacities are the values entered for this run.",
        ],
        "excluded": excluded[:50],
        "baseline": {"key": "do_nothing", "lost_margin": round(baseline, 2), "total_cost": round(baseline, 2)},
    })
    if status not in (cp_model.OPTIMAL, cp_model.FEASIBLE):
        result["orders"] = []
        result["infeasibility"] = _diagnose(needs, suppliers, q, budget, full) if status == cp_model.INFEASIBLE else None
        return result

    orders = []
    for (i, k), v in q.items():
        units = solver.value(v)
        if units <= 0:
            continue
        s, n = suppliers[i], needs[k]
        orders.append({"supplier_id": s["id"], "need_index": k, "site_id": n["site_id"], "product_id": n["product_id"], "units": int(units),
                       "unit_price": round(price(i, k), 2), "goods_cost": round(units * price(i, k), 2), "order_cost": float(s.get("order_cost", 0)),
                       "lead_time_days": s["lead_time_days"], "excess_units": int(max(0, units - n["units"]))})
    shortfall = [{"need_index": k, "site_id": needs[k]["site_id"], "product_id": needs[k]["product_id"], "units": int(solver.value(v)),
                  "lost_margin": round(solver.value(v) * needs[k]["unit_margin"], 2)} for k, v in short.items() if solver.value(v) > 0]
    spend = round(sum(o["goods_cost"] for o in orders) + sum(float(suppliers[i].get("order_cost", 0)) for (i, _), v in b.items() if solver.value(v)), 2)
    result.update({
        "orders": orders,
        "shortfall": shortfall,
        "spend": spend,
        "budget": budget,
        "premium": rupees(solver.value(premium)) if q else 0.0,
        "holding_cost": rupees(solver.value(holding)),
        "lost_margin": round(sum(s["lost_margin"] for s in shortfall), 2),
        "total_cost": result.get("objective"),
        "expected_savings": round(baseline - (result.get("objective") or 0), 2),
    })
    proof = "proven optimal" if result["proven_optimal"] else f"the best found within the time limit (gap {result.get('gap', 0):.2%})"
    result["explanation"] = (
        f"{len(orders)} order line(s) for ₹{spend:,.0f}" + (f" within a ₹{budget:,.0f} budget" if budget else "")
        + f"; {sum(s['units'] for s in shortfall)} units left uncovered. The plan is {proof}."
        if orders else "No order is worth placing: no eligible supplier can meet the need-by dates, or the premium exceeds the margin protected.")
    return result


def _diagnose(needs, suppliers, q, budget, full) -> list[str]:
    reasons = []
    for k, n in enumerate(needs):
        if not any(nk == k for (_, nk) in q):
            reasons.append(f"No supplier can serve {n.get('sku', n['product_id'])} at {n.get('site_code', n['site_id'])}: "
                           "none carries the category with a lead time within the need-by date.")
    if budget is not None and full:
        cheapest = sum(n["units"] * n["unit_cost"] * min((s["price_index"] for s in suppliers), default=1) for n in needs)
        if cheapest > budget:
            reasons.append(f"Covering every need costs at least ₹{cheapest:,.0f}, above the ₹{budget:,.0f} budget.")
    if not reasons:
        reasons.append("Supplier capacities or minimum order quantities make full coverage impossible.")
    return reasons

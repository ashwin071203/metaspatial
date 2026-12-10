"""Helpers shared by the optimisation models."""

from __future__ import annotations

from ortools.sat.python import cp_model

PAISE = 100  # money is optimised in paise so that CP-SAT works on integers
LITRES = 1000  # volumes are optimised in litres (m³ × 1000)


class ValidationError(ValueError):
    """The request is malformed or inconsistent. Each message names the record and the problem."""

    def __init__(self, problems: list[str]):
        super().__init__("; ".join(problems))
        self.problems = problems


def money(rupees: float) -> int:
    return int(round(rupees * PAISE))


def rupees(paise: float) -> float:
    return round(paise / PAISE, 2)


def litres(m3: float) -> int:
    return int(round(m3 * LITRES))


def solve(model: cp_model.CpModel, time_limit: float, seed: int = 0) -> tuple[cp_model.CpSolver, int]:
    solver = cp_model.CpSolver()
    solver.parameters.max_time_in_seconds = max(0.5, min(float(time_limit), 60.0))
    solver.parameters.num_search_workers = 4
    solver.parameters.random_seed = seed
    status = solver.solve(model)
    return solver, status


def describe(solver: cp_model.CpSolver, status: int) -> dict:
    """Solver status as reported, with the optimality gap when a feasible solution was found but not proven optimal."""
    name = solver.status_name(status)
    out = {"status": name, "wall_time_s": round(solver.wall_time, 3), "proven_optimal": status == cp_model.OPTIMAL}
    if status in (cp_model.OPTIMAL, cp_model.FEASIBLE):
        obj = solver.objective_value
        bound = solver.best_objective_bound
        out["objective"] = rupees(obj)
        out["best_bound"] = rupees(bound)
        out["gap"] = 0.0 if obj == 0 else round(abs(obj - bound) / max(1.0, abs(obj)), 6)
    return out


def require(problems: list[str], condition: bool, message: str) -> None:
    if not condition:
        problems.append(message)

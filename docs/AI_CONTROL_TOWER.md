# AI Control Tower

The Control Tower is the existing **Command** module, the directive workforce, extended rather than replaced.
1. A person writes a directive, e.g. *"Prevent TV stock-outs in Madurai over the next 7 days within ₹5 lakh"*.
2. It is read by the deterministic parser, or by Claude when configured. Claude only *reads*; its reading is validated against
   the workspace catalogue.
3. A task graph of agents runs:

```
scope → forecast → projection → logistics → procurement → optimise* → finance → plan
                                                         (* only when the ML service is configured)
```

## The optimise step (`WorkforceOptimiser`)

- **Input:** builds a transfer problem from the directive's own network snapshot and scope, under the same rules as the
  logistics agent:
  - the hub keeps its reorder point, and gives nothing when the directive is a rebalance;
  - only in-scope positions may receive.
- **Solver call:** OR-Tools CP-SAT with an 8-second limit.
- **Result:** the solver's plan is added as the option **"Optimised transfers (OR-Tools)"**, with a caveat that states whether
  it is proven optimal (or the gap). The finance agent then costs it alongside the heuristic options. The recommendation is
  still the best-scoring option, whichever produced it.
- **Never blocks:** if the ML service is down or rejects the input, the step **succeeds** with *"Optimiser not used: … The plan
  uses the heuristic options."* The directive completes as before. Without an ML service the step is not added at all, so the
  graph is unchanged.

## Safety

- **No direct actions:** agents and the optimiser produce *options*. Acting on one requires a person to propose it and another
  to approve it, under the approval rules; execution re-validates everything.
- **Caller's authority:** directives run with the submitter's workspace and permissions (`directives.submit`), and progress
  is pushed only to readers with `agents.read`.
- **Auditable:** every task records its attempts, timings, summary and output. See [AI_GOVERNANCE](AI_GOVERNANCE.md) for
  decision lineage.

## Tests

`ControlTowerTests`:
- the optimise step runs before finance, and its plan is costed and shown;
- an optimiser outage leaves the directive completed, with the heuristic options.

`DirectiveTests` continue to pass with the ML service disabled.

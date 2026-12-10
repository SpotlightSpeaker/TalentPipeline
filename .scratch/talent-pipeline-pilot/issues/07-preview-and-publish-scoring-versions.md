# 07: Preview and publish scoring versions

**What to build:** Let the IBM Program Administrator preview and publish a version of the five mentor-matching weights.

**Blocked by:** 05 — Request and review Bob’s mentor recommendations

**Status:** done

- [ ] The administrator can preview a draft against synthetic profiles and inspect how factor weights change the order.
- [ ] Publishing requires the five supported factor weights to total 100% and creates a version used on subsequent rankings.
- [ ] Historical recommendations retain their original factor scores and scoring version. A published formula never rewrites the scoring history of existing assignments.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `cd2a097`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.

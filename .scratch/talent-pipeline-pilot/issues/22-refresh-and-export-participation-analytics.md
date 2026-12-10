# 22: Refresh and export participation analytics

**What to build:** Give administrators a participation dashboard with filters, trends, refresh controls, and privacy-preserving exports.

**Blocked by:** 01 — Run the pilot and self-register

**Status:** done

- [ ] University Administrators see the configured university's reports. IBM Program Administrator access follows the program scope. Counts, trends, and filters work on the seeded pilot data.
- [ ] The dashboard exposes a manual Refresh button, daily automatic refresh, and the last successful refresh.
- [ ] Charts, tables, drilldowns, and exports apply the same fewer-than-five suppression rule. Source updates and job retries preserve consistent figures.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `6f7d37c`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.

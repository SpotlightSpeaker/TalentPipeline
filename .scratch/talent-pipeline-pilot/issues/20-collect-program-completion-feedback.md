# 20: Collect program-completion feedback

**What to build:** Collect program feedback at completion and give authorized administrators an audited way to review flagged comments.

**Blocked by:** 12 — Send and collect event feedback, 18 — Record offboarding and open reassignment

**Status:** done

- [ ] Program completion triggers an invitation for eligible participants using the shared survey window, reminders, and final submission rules.
- [ ] The flow records program and match satisfaction results for downstream reporting.
- [ ] Authorized administrators can review serious flagged comments. Access is audited, and summarization follows the agreed redaction and model data boundaries.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `3d9a604`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.

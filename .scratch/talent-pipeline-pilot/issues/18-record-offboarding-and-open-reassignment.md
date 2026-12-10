# 18: Record offboarding and open reassignment

**What to build:** Let mentors report changes in participation and let the administrator choose how to handle affected assignments.

**Blocked by:** 06 — Create a mentor assignment

**Status:** done

- [ ] A mentor can report leave, withdrawal, or program completion. The administrator sees the participation change and affected mentees, with reasons restricted to authorized staff.
- [ ] Only a mentor whose status is InActive can trigger reassignment. The administrator can pause the existing assignment or start a case, and an active mentor is rejected by the case-opening flow.
- [ ] A mentor on leave cannot receive new assignments. On return, status and effective capacity are derived from participation and current assignments.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `4c884f2`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.

# 21: Show aggregate mentor scorecards

**What to build:** Give mentors an aggregate view of participation, satisfaction, and referral response activity.

**Blocked by:** 13 — Report a meeting and collect mentee feedback, 17 — Request and manage mentor referrals, 20 — Collect program-completion feedback

**Status:** done

- [ ] The mentor sees available scorecard metrics based on meeting, program-feedback, and referral records.
- [ ] Each metric requires at least three responses or events. Below that threshold the view shows insufficient data and exposes no individual response.
- [ ] Mentors can see their own aggregates, and low satisfaction does not generate a scorecard alert.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `c23f7a7`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.

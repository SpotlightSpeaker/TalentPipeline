# 24: Report applications and referral stages

**What to build:** Show administrators how mentees progress from externally submitted applications through referral stages.

**Blocked by:** 17 — Request and manage mentor referrals, 22 — Refresh and export participation analytics

**Status:** done

- [ ] Application counts use mentee-confirmed submissions. Shortlists and unconfirmed external visits do not count as applications.
- [ ] Referral figures distinguish request, approval, and external submission stages using the source records.
- [ ] Manual and scheduled refresh, filters, exports, and small-group suppression behave consistently with the other dashboard sections.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `b7d1cca`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.

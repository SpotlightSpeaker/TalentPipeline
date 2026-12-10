# 15: Add private postings and review extracted requirements

**What to build:** Let mentees save postings they found and verify the extracted qualifications before Bob uses them.

**Blocked by:** 14 — Publish and track opportunities

**Status:** done

- [ ] A mentee can save up to three private postings from an HTTPS URL and pasted job description. Outside listings are labeled external.
- [ ] Bob extracts a reviewable draft from the pasted description. The mentee can correct and confirm required and preferred qualifications using the shared vocabulary.
- [ ] Duplicate detection applies before saving. Private postings stay owner-only until shared through an authorized referral.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `bfd0f18`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.

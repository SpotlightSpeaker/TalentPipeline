# 17: Request and manage mentor referrals

**What to build:** Let mentees share an opportunity and resume with their current mentor and track the referral through an external submission.

**Blocked by:** 06 — Create a mentor assignment, 16 — Show Bob Match Factor

**Status:** done

- [ ] A mentee can send a referral for a saved or applied-to opportunity to the current mentor, with the posting, relevant Match Factor summary, note, and resume attachment. Keep the configured request limits and one active request per opportunity.
- [ ] The mentor can approve, decline, request more information, or record an externally submitted referral. Application and referral history reflect the distinct decisions.
- [ ] Private posting and attachment access are limited to the open request and current assignment. Ending the assignment revokes the departing mentor's access and leaves any new sharing to the mentee.
- [ ] Attachments are encrypted, removable by the mentee, and deleted 90 days after closure. Deletion preserves status history and remains safe to retry.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `8a50b0d`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.

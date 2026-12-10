# 02: Activate pilot-admin and recover passwords

**What to build:** Let the pilot owner use the first IBM Program Administrator account and let users recover access through the pilot test inbox.

**Blocked by:** 01 — Run the pilot and self-register

**Status:** done

- [ ] The pilot owner can receive the initial pilot-admin credential through the local credential handoff. Signing in with the temporary password requires a password change before administrator workflows are available.
- [ ] Users can request recovery through their account's recovery email. MailKit delivers the message to Mailpit, and the link expires after 30 minutes and can be used once.
- [ ] Password rules, failed-attempt lockout, session handling, and recovery auditing are verified through the application's normal sign-in and reset flows.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `f889054`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.

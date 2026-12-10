# 01: Run the pilot and self-register

**What to build:** Start Talent Pipeline on Windows and let all four roles register, sign in, and open their role dashboards in the single-university pilot.

**Blocked by:** None (can start immediately)

**Status:** done

- [ ] The local Angular app and ASP.NET Core 10 API are served from one origin and run against a dedicated SQL Server database initialized by versioned migrations and repeatable synthetic seeds.
- [ ] Student (Mentee), Mentor, IBM Program Administrator, and University Administrator can self-register with the pilot university, supply a recovery email, and sign in with a username or email and password.
- [ ] ASP.NET Core Identity establishes a session cookie. Role dashboards and their underlying requests enforce server-side authorization, and sign-in activity is auditable.
- [ ] The checked-in NSwag client matches the OpenAPI contract and a verification check detects drift. Registration and role isolation are exercised through the UI and API at the appropriate test boundary.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `3a01702`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.

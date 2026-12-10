# 04: Complete a mentee profile from a resume

**What to build:** Let a mentee finish their profile by uploading a supported resume, reviewing a redacted extraction, and approving the professional evidence Bob can use.

**Blocked by:** 01 — Run the pilot and self-register

**Status:** done

- [ ] Text-based PDF, DOCX, and TXT uploads produce an editable redacted draft through a SQL Server-backed Hangfire job and the deterministic Bob test provider. The draft reaches approval without live AI credentials.
- [ ] Scanned PDFs without extractable text and uploads that cannot be safely redacted ask for a replacement. Bob receives only permitted inputs and processing logs contain metadata.
- [ ] The extraction upload uses private encrypted storage and is deleted after extraction. Retrying a job produces one reviewable draft for that upload.
- [ ] Mentee profile completion requires approval. A repeat upload keeps the same participant profile ID, and the last approved profile stays active until the replacement is approved.

## Comments

- 2026-12-07: Resolved. Implemented on `integrate/talent-pipeline-pilot` (ticket work at `e4519c3`; review fixes merged at `4ce0a3b`). Verified at `4ce0a3b`: API tests 177/177, e2e 27/27 three consecutive runs, client contract check clean.

# Local Markdown issue tracker

- Store each feature under `.scratch/<feature-slug>/`, with its spec at `spec.md`.
- Store each implementation ticket at `issues/<NN>-<slug>.md` in its feature directory. Number tickets from `01`.
- Record triage state in a `Status:` line near the top. Use the values in [triage-labels.md](triage-labels.md).
- Append discussion under `## Comments`.

To publish, create the spec or ticket at its local tracker path. To fetch a ticket, read its path or find its number in the feature's `issues/` directory.

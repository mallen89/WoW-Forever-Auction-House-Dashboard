# AGENTS.md

## Project scope

Build and maintain a simple, reliable WoW Forever auction house dashboard. Favor readable, maintainable code and incremental delivery over unnecessary architecture. Inspect the existing project and follow its established conventions; do not introduce a new framework or dependency without a concrete need.

## Reasoning efficiency and loop prevention

- Do not repeatedly reconsider a conclusion without new evidence.
- If an assumption cannot be verified after two reasonable attempts, document the uncertainty and proceed with a reasonable, reversible implementation when safe. If it blocks correctness or safety, report the blocker instead.
- Prefer authoritative documentation, API inspection, and empirical tests over speculation.
- If reasoning becomes repetitive or no new evidence is being produced, immediately change approach: run a targeted check, implement a reversible next step, or report a blocker.
- Do not attempt to resolve every hypothetical edge case before writing code.
- Break complex problems into small, independently verifiable tasks.
- Avoid inventing explanations for missing data.
- Prioritize measurable progress over prolonged internal deliberation.
- If uncertainty materially affects correctness, delegate verification to the reviewer agent when available; otherwise report the uncertainty.
- Keep reasoning and progress summaries concise. Do not repeat the same analysis in multiple sections.
- Before retrying a failed action, identify what changed. Stop retrying an unchanged failing approach after two attempts.
- If resuming after an interruption or reasoning loop, inspect the current working tree and task state. Resume from the last verified step instead of repeating completed investigation.

## Auction house data correctness

- Verify API endpoints, response schemas, item class IDs, price units, pagination, and timestamps against available documentation and representative responses. Do not assume WoW Forever behaves identically to retail or vanilla WoW.
- Distinguish confirmed mappings from inferred or unknown values. Preserve unknown class IDs and render a neutral fallback such as "Unknown (ID)" instead of guessing. Missing categories in a sample are not evidence that they do not exist.
- Keep raw identifiers separate from display labels. Confirm stack quantity, per-unit prices, and total buyout semantics before calculating comparisons.
- Handle empty results, missing fields, unexpected values, and failed requests gracefully. Respect documented access restrictions and rate limits.
- Never commit credentials, session cookies, API keys, or other secrets. Use fixtures or redacted samples for tests.

## Implementation and review

- Qwen is the implementation agent. Inspect existing files, make focused changes, and validate each meaningful step using the project's available build, lint, or test commands.
- GPT is the independent reviewer when available. Request review of correctness, data assumptions, edge cases, and regressions. Do not claim review or approval unless it actually occurred.
- Preserve unrelated changes and do not reset, discard, or overwrite user work.
- Report completed changes, validation results, remaining uncertainty, and the next actionable step. Clearly distinguish successful tests from tests not run.
- Follow explicit user instructions for commits and pushes. Never force-push or rewrite history without explicit authorization.

## Runtime safeguards

These instructions guide model behavior but cannot reliably interrupt a generation loop once it starts. Reasoning budgets, sampling configuration, cancellation, and automated repetition detection belong in the inference runtime or client configuration. Do not modify those settings as part of dashboard work unless the user explicitly requests it.

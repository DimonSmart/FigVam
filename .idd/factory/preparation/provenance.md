# Provenance

Original HEAD: 90fc72ddfbb0a95e4c63272089d46dc6f3ab8898
Pre-existing uncommitted changes: tests/FigVam.Ui.Tests/fixtures.js, tests/FigVam.Ui.Tests/playwright.navigation.config.js, tests/FigVam.Ui.Tests/screen-navigation.bench.js, docs/performance/screen-navigation/exploratory-baseline.md and exploratory JSON results; prior Factory cancellation moved temporary state to results. Preserve these as pre-existing, not Factory changes.

Pending owner: idd-engineering-change. Authorization: complete request.md section 12 requests durable engineering constraints to prevent repeated navigation performance problems. Before: managed engineering paths clean at HEAD.

Engineering owner completed: success; added ENG-0009 and updated INDEX allocator. Mechanical validation: canonical names/headings, sections, applicability, index rows and allocator checked; no archive; git diff --check passed. Original request section 12 authorizes the new navigation guardrail. No other Engineering rules changed.

Pending owner: idd-intent-change. Authorization: original request sections 9 and 12; operation add, existing owner IDD-0013; before state is original HEAD.

Product owner completed: operation add, existing owner IDD-0013. Added requested local navigation performance targets and reproducible browser verification, preserving security, integrity and API/MCP contracts. Existing operational goals remain unchanged. The full request and implementation-specific architecture remain authoritative in request.md; architecture details are not product intent.

Effective preflight boundary: Engineering management success and Product Intent covered. No new product decision is required. Existing security, revision history, collaboration, editing and layout contracts remain in force. Existing exploratory work is pre-existing; it is not the required baseline. Original baseline remains 90fc72ddfbb0a95e4c63272089d46dc6f3ab8898.

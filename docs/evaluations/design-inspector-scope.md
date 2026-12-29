# Design Inspector — V1 scope and validation

The inspector extends the original screen diagnostic indicator, with a single new read-only MCP tool and HTTP API. The service uses the same immutable revision, structure diagnostics and cached projection as ordinary queries. It does not write to the journal. Ordinary selection highlights and focuses the authored layer.

Supported:
- Existing structure and binding diagnostics; meaningful authored bounds, normal flow containers, zero sizes, inherited clipping and scrolling exceptions.
- Current theme/variant and automatic viewport or explicit editor breakpoint context; explicit color/token suggestions with grouped literal repeats.
- Limited solid-background contrast where the paint branch and visible colors are established.
- The existing headless renderer can return native plain Text scroll-size evidence and font failure families instead of generating PNG. Native line clamp and transforms are excluded, not guessed. Rendered reports are for the initial compatible Preview context; manual variant combinations that cannot be reproduced by the current capture path are not silently substituted.
- HTTP/MCP report pagination, access checks, cancellation, UI filters and navigation; no automatic mutations.

Deliberately limited: arbitrary overlapping layers, exact contour intersections, generated component/repeater internals and live Preview sessions, full font shaping, complex image/gradient/blend contrast, and actual clamp line count. These produce partial coverage or are outside the declared V1 rules, because broad inference from approximate geometry would be misleading. Font-load diagnostics are document-wide; subtree attribution is not invented.

Local verification on the cloud .NET 10 SDK:
- Actual server MCP/HTTP fixture detects the 24-unit overflow, ignores deliberate scrolling/hidden control, matches token and repeated literals, checks theme and responsive range boundary, verifies paging, fixes findings through existing commands and proves read-only revision.
- Existing diagnostics and MCP catalog regression suite passed. In-memory 1,000 authored nodes: ~249 ms cold and ~9 ms repeat, 1,311 serialized bytes, one grouped repeated-color suggestion; no browser invocation. Single solid white background with pale text reports low contrast.
- The first full CI found two real browser regressions: inspector CSS outside the application scope and a failed typed measurement transfer from Playwright. After scoped CSS and explicit JSON transfer fixes, the three relevant browser tests passed locally (Chromium Headless Shell 159.0.8154.6, the exact pinned version downloaded through the official Chrome for Testing distribution; sandbox enabled for the server). Tests cover application CSS isolation, inspector navigation and correction, actual text overflow and explicit partial coverage for line clamp. Full regression is still required on the repaired commit.
- IDD-0041 is the canonical approved requirement summary. The IDD plugin was not available in this environment; the approved specification was recorded directly, not presented as an IDD factory run.

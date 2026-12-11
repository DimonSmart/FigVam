# Collection & Complex UI Gallery

Run against a FigVam server with an authorized account:

```sh
node docs/examples/create-collections-gallery.mjs http://localhost:5000 YOUR_BEARER
```

The script creates a document and access grant over HTTP, then performs **all** page, screen, fixture, template, repeater and behavior authoring through versioned MCP batches. It returns the document ID, revision and authored IDs. Open the document in FigVam and select a screen.

The seven example screens are Users DataGrid, Product Catalog, File Explorer, Kanban Board, Settings Accordion, Advanced Form List, and Scroll & Sticky Lab. An additional shared edit overlay is used by DataGrid records. Repeated records are always derived from fixture data, not duplicated authored nodes.

The acceptance test `tests/FigVam.Ui.Tests/collections-gallery.spec.js` starts a local server, authors the gallery, discovers collection instances, invokes record-addressed actions and checks HTTP/MCP/browser behavior. Use the existing Playwright setup to run it. The test captures the browser preview of Advanced Form List.

## Progressive MCP discovery

Start a session with `simulate_preview` and an empty event list. Pass its `sessionId` and `sessionVersion` to `discover_preview_collections`. Omit `repeaterId` for the collection overview, provide it for the configuration and unique record keys, and add `itemKey` to inspect one record's occurrences and functional parts. Each level has its own bounded page; functional parts are independently paginated. The call is read-only and rejects stale session versions. Use the existing `simulate_preview` events to perform interactions.

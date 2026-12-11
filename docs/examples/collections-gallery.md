# Collection & Complex UI Gallery

Run against a FigVam server with an authorized account:

```sh
node docs/examples/create-collections-gallery.mjs http://localhost:5000 YOUR_BEARER
```

The script creates a document and access grant over HTTP, then performs **all** page, screen, fixture, template, repeater and behavior authoring through versioned MCP batches. It returns the document ID, revision and authored IDs. Open the document in FigVam and select a screen.

The seven example screens are Users DataGrid, Product Catalog, File Explorer, Kanban Board, Settings Accordion, Advanced Form List, and Scroll & Sticky Lab. An additional shared edit overlay is used by DataGrid records. Repeated records are always derived from fixture data, not duplicated authored nodes.

The acceptance test `tests/FigVam.Ui.Tests/collections-gallery.spec.js` starts a local server, authors the gallery, discovers collection instances, invokes record-addressed actions and checks HTTP/MCP/browser behavior. Use the existing Playwright setup to run it. The test captures the browser preview of Advanced Form List.

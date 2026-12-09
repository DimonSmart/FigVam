# Universal Control Templates — Basic Controls Gallery

Run against a server built from the Wave 2 branch (Node.js 22+):

```powershell
$env:FIGVAM_URL = 'http://localhost:5000'
$env:FIGVAM_TOKEN = '<local development token>'
node docs/examples/create-basic-controls-gallery.mjs
```

Use the actual server URL and an authorized token. The script creates a new document and prints its ID, screens, component definitions and control IDs. It does not modify existing documents. Open the document in FigVam, select a gallery screen or Form Showcase, and switch between Design and Preview and between Light and Dark. All six galleries reuse ordinary component definitions (compact and alternate); Form Showcase reuses those same definitions. Advance progress changes the ProgressBar through a scenario, not a direct interactive part.

The generator uses the regular authenticated document API; separate MCP tests exercise creation, assignment, simulation and rendering. The generated examples are editable through the same component editor as other documents.

The acceptance spec `tests/FigVam.Ui.Tests/basic-controls-gallery.spec.js` generates the gallery, queries both themes, opens the Form Showcase in a real browser, and uses the granted MCP endpoint for a before/after render and semantic actions. The test saves PNGs in its result directory. `Wave 2 preview benchmark` compares the original and expanded workloads against the pinned pre-Wave-2 commit using the same Windows runner, Release configuration and incremental execution path; its artifact includes raw JSON and a p50/p95 table.

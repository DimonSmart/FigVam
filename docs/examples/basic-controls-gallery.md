# Universal Control Templates — Basic Controls Gallery

Run against a server built from the Wave 2 branch (Node.js 22+):

```powershell
$env:FIGVAM_URL = 'http://localhost:5000'
$env:FIGVAM_TOKEN = '<local development token>'
node docs/examples/create-basic-controls-gallery.mjs
```

Use the actual server URL and an authorized token. The script creates a new document and prints its ID, screens, component definitions and control IDs. It does not modify existing documents. Open the document in FigVam, select a gallery screen or Form Showcase, and switch between Design and Preview and between Light and Dark. All six galleries reuse ordinary component definitions (compact and alternate); Form Showcase reuses those same definitions. Advance progress changes the ProgressBar through a scenario, not a direct interactive part.

The generator uses the regular authenticated document API; separate MCP tests exercise creation, assignment, simulation and rendering. The generated examples are editable through the same component editor as other documents.

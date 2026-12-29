# Component Packages (.figvamlib)

This implementation guide accompanies IDD-0006; the Product Intent is authoritative.

A version 1 package is a self-contained ZIP using the same bounded container, asset formats and portable document serialization as a .figvam export, but with a distinct manifest contract. The extension is .figvamlib. It cannot be opened through the full-document import endpoint.

- manifest.json: schemaVersion=1, files (path, byte size, SHA-256), package (formatVersion=1, name, optional description, rootComponentIds).
- document.json: portable document v1 snapshot at the selected source revision, no saved version; the profile reference is embedded in the snapshot.
- assets/: one verified file per included asset, named by the existing container convention.

The snapshot is restricted to the transitive closure of the exported definitions and a minimal page/screen structure needed to own source nodes. The manifest root list distinguishes explicitly exported definitions from dependencies. Export uses deterministic ordering and fixed ZIP timestamps. The reader verifies both archive integrity and dependency closure. External navigation, document-owned overlays, connectors and out-of-closure node references are diagnosed, never fetched. Fixture resource IDs are discovered and remapped only at concrete paths consumed by typed resource bindings, including all collection rows (not just the visible page) and nested parent-record paths. Unrelated business fields are preserved. Unresolved resource IDs and missing nested parent contexts are diagnosed.

In Component Library use **Экспорт пакета…** (one component from its context menu, several or all from the library toolbar), analyze the selection and download. In another document use **Импорт пакета…**, choose the file, analyze, optionally select a subset and explicitly reuse verified identical image assets, then import. Import creates independent copies, allocates fresh IDs and never replaces an existing component. Font family name conflicts are currently diagnosed rather than silently changing font semantics. The import operation is one revision with a command ID and expected revision; undo/redo uses the ordinary history mechanism. The import preview does not edit the document.

## REST

All endpoints are scoped to a document and require edit permission, with ordinary authorization:

| POST /api/v1/documents/{documentId}/component-packages/... | Input |
| --- | --- |
| analyze-export | JSON metadata, optional revision |
| export | JSON metadata, optional revision; returns ZIP |
| validate | Raw ZIP; validates without target conflict planning |
| analyze-import | Raw ZIP; optional repeated selectedRoots and reuseAsset (source UUID:target UUID) |
| import | Raw ZIP; required commandId, expectedRevision; optional repeated selectedRoots and reuseAsset |

For exact DTOs see live OpenAPI and generated TypeScript contracts. An omitted root selection means all exported roots. Copy is the default; reuse is explicit and limited to verified compatible assets. MCP grants do not confer access to binary package operations or other documents. Agents may author and inspect components using existing document-bound MCP tools; transfer packages through REST/UI with an independently authorized actor.

## Coffee UI Kit acceptance

The example uses the real MCP and REST APIs, not a mock renderer:

`node docs/examples/create-coffee-ui-kit.mjs <local-server-url> <bearer>`

The Component Packages Coffee UI Kit Playwright test creates a source, exports two roots, checks dependency inventory and deterministic bytes, analyzes a subset, imports into a separate document through the editor, inspects new identity, opens Authoring Workspace and Playground, re-exports via the browser, inspects the imported instance via document-scoped MCP, and assigns the imported template to a working NumericInput. Screenshots are saved in Playwright test results.

Focused verification: `dotnet test tests/FigVam.Server.Tests --filter FullyQualifiedName~ComponentPackageTests` and `npx playwright test components.spec.js --grep "Component Packages Coffee UI Kit"` (from tests/FigVam.Ui.Tests). The example and tests are not a completed acceptance report until the actual executions succeed.

## Shared libraries

An ordinary `.figvamlib` import creates editable independent copies. A shared
library instead uses explicit **Publish library** in the component catalog.
Select the root components, inspect their dependency closure and give the
release a version label (for example `1.0`). Published versions cannot be
overwritten; changing the source document does not publish another version.
Font files must be uploaded locally before publication if selected components
use an external web font: shared snapshots must not depend on a remote CDN.

In a consumer document, open **Shared libraries**, choose an accessible
published version, analyze, and install it. All selected components, dependent
tokens, styles, assets, fonts and other package data are stored inside the
consumer. The local snapshot is read-only, while instances' public parameters
remain editable. The source can be deleted or become inaccessible without
breaking the installed document or its portable export. The source's release
catalog is not part of a portable consumer export.

Choose a new version and analyze before explicitly updating. Compatible
entities retain their existing local IDs, and consumer overrides are not
discarded. An incompatible update is rejected atomically; for example, if
a parameter used by an instance disappears. A removed or renamed installed
font family is treated conservatively as a conflict. Undo/redo apply to
installation, update and detach. **Detach library** converts the entire local
snapshot into normal editable independent resources, retaining IDs and usages.

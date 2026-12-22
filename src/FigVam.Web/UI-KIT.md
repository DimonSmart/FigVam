# FigVam UI Kit

Application chrome only; not the component catalog or design tokens of user documents.

| Component | Source | Usage and constraints |
| --- | --- | --- |
| Button | `src/ui/Button.tsx` | `<Button onClick={refresh}>Обновить</Button>`. Base UI, defaults to non-submitting; use `type="submit"` deliberately. |
| IconButton | `src/ui/IconButton.tsx` | `<IconButton icon={Trash2} label="Удалить" onClick={remove}/>`. Lucide icon, required accessible name, native title; do not use an unlabeled icon. |
| TextInput | `src/ui/Inputs.tsx` | `<TextInput id="name" value={draft} onChange={change}/>`. Base UI Input, native ref and validation; associate a label. |
| NumberInput | `src/ui/Inputs.tsx` | `<NumberInput min={0} step="any" value={draft} onChange={change}/>`. Native number field for browser numeric semantics; caller owns validation and commit policy. |
| ColorPicker | `src/ui/ColorPicker.tsx` | `react-colorful` in a Base UI popover for application color fields. Pass a six-digit RGB value; callers retain alpha and token bindings. Save after a completed palette gesture or valid HEX edit, not on every pointer movement. The built-in prototype ColorPicker is separate. |
| Checkbox | `src/ui/Inputs.tsx` | `<Checkbox checked={value} onChange={change}/>`. Native input with a shared 16px indicator, focus, disabled and indeterminate states. Use a wrapping `label.ui-checkbox-row` with the caption first for full-width property rows; keep inline lists and menus in their existing layout. |
| ConfirmationDialog | `src/ui/ConfirmationDialog.tsx`, `src/ui/confirmation.ts` | Base UI AlertDialog; `await requestConfirmation(message, {action:'Удалить'})`. Escape and Cancel resolve false; the caller checks that the original document/revision is still current before mutating. Do not use browser confirmation dialogs. | 
| InlineError | `src/ui/Feedback.tsx` | `<InlineError id="save-error">{error}</InlineError>`. Alert for an error, not routine progress. |
| StatusMessage | `src/ui/Feedback.tsx` | `<StatusMessage id="save-status">{status}</StatusMessage>`. Polite live status. |
| ResourceUsages | `src/ui/ResourceUsages.tsx` | Group direct/indirect usages and select a layer from either tokens or styles. Caller owns navigation and resource names. |
| Pagination | `src/ui/Pagination.tsx` | `<Pagination prefix="components" ... />`. Revision-pinned navigation with consistent disabled states. |

Use the existing component before adding an alternative. Native select, checkbox, file and numeric fields remain appropriate where their browser behavior is sufficient; specialized canvas controls are separate. Standard application icons use Lucide React. Shared components inherit the application's semantic CSS tokens and must not reference user document tokens.

The drawing toolbar uses the shared Base UI Button with Lucide glyphs (16px, 1.7 stroke width), explicit accessible names and profile-based availability. Common hover, selection, disabled, surface, border and error colors are defined as application CSS variables; keep document colors and layout geometry independent.

### Property editors

`property-value.ts` owns typed raw drafts, pure validation, token resolution and literal conversion. `property-value-editor.tsx` supplies controlled text/number/enum/boolean, color and alpha, shadow, typography composition and reference-picker components. `property-layout.tsx` supplies property rows, override actions, compact geometry and the shared padding diagram. Field models publish independently through `useSyncExternalStore`; they do not own DOM nodes or React roots. Commit events distinguish completed palette gestures, discrete choices and text drafts. The pinned react-colorful stylesheet is allowed by its exact CSP hash; update the hash and run the browser palette tests when upgrading the dependency. The feature controller retains the prepared operation and its feature-specific conflict and synchronization policy; the shared command infrastructure owns immutable command IDs and wire payloads. Ordinary properties apply automatically; explicit confirmation is reserved for independent creation, import, destructive or complex form actions. The token theme editor reuses these same components.

### Shell and state ownership

Prefer controlled React inputs and explicit actions for normal forms, feedback and navigation. Use the application/document shell models for route visibility, form drafts and access; do not read these values back from DOM IDs. Native file inputs are an exception: select the File through the React event and reset via the file-picker key. Use the shared Button and feedback components in new or migrated panels; retain native controls for browser-specific semantics. Feature controllers publish immutable view snapshots; shared controls must not allocate command IDs or implement transport retries. The MCP panel follows the typed editor-menu state; it does not observe native details toggle events as its state source. Navigator rename uses a shared Lucide IconButton to begin editing and one workspace draft. `src/ui/inline-rename.ts` supplies the common Enter/blur commit and Escape cancellation events for controlled name inputs; it avoids committing again when focus leaves after Enter or Escape, and ignores IME composition. The caller owns validation, edit identity, permissions and command state. Ordinary rename has no persistent submit/cancel buttons; only explicit retry of an uncertain command is a separate action. Native popover positioning and focus remain browser integrations, not sources of business state.

## Ownership boundary

Shared Button, IconButton, Inputs, Feedback, Pagination and ResourceUsages components retain their existing contracts. Feature-specific token and layer views render model snapshots. The layer move class is driven by document shell state, not controller DOM mutation. Direct style writes are reserved for popup geometry; ordinary property inputs must not introduce an Apply action.

### Application appearance

`ApplicationThemeProvider` is the single owner of the application theme preference (browser-local storage). When no explicit theme is saved, it follows the system theme; choosing Light or Dark overrides that default. `ApplicationThemeSwitch` uses the shared Light/Dark segmented switch in the home header, editor settings and Preview header. The effective scheme is exposed declaratively through the shell; both sidebars, menus, token and prototype workspaces inherit the central semantic palette in `editor-shell.css`. No feature-specific OS dark palette is allowed. Rendered Design/Preview surfaces retain independent renderer defaults and document token resolution; the application preference never sends document commands.

### DockableToolbar / DockingSurface

`src/ui/DockableToolbar.tsx` provides a stable content host and multiple independently movable toolbars (canvas controls and drawing tools). Supply a list of stable toolbar IDs, accessible names, toolbar React nodes, optional initial placements, and the content. Horizontal docks share a row when they fit and retain a normalized position along the edge; side docks use independent columns and normalized vertical positions. Floating tools share the content area. The drawing toolbar retains its addition-options popup in the browser top layer. The drag grip uses dnd-kit; placement and reset are also available through a Base UI menu. Four dock edges use CSS Grid; left/right controls use vertical layout. Floating placement is normalized to the available travel inside the host; the browser-local preference is independent of document state. Keep tool actions in the supplied toolbar, not in the docking component. `toolbar-placement.ts` owns the pure placement model and bounds calculations.

## CSS ownership

- `editor.css`, `editor-shell.css`, `home.css`: application UI; all rules are scoped to exclude the document renderer's `[data-visual-node]` subtree. Use `--ui-*` for application tokens.
- `document-renderer.css`: shared document rendering in Design, Preview, component visuals and headless PNG capture. Defaults and `--figvam-*` presentation variables belong to the renderer; resolved document properties override them.
- `editor-canvas-chrome.css`: explicit editor-only decorations on document nodes; no dimensions, typography or layout overrides. Never included in headless capture.

The boundary is the renderer's existing node ownership marker, not a document property, a particular screen ID, or a list of native control tags. Do not solve CSS collisions by changing layout boxes or enlarging selection outlines.

**StatusBar** — `src/ui/StatusBar.tsx` provides a thin fixed 24px row of start, middle and end status content below the editor. Keep document diagnostics, transient hints and active screen/variant context here; keep commands in toolbars.

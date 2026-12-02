# TabControl

Add a TabControl to a screen using the normal node creation command. It creates Overview, Details and Settings Frame children and an ordinary Tab Header component on the Control Templates page. Inspect the tab configuration using get_node (MCP) or GET /api/v1/documents/{id}/nodes/{nodeId}?fields=kind,tabControl.

The tab ID is the content Frame ID. Add/delete/reorder content Frames with ordinary node operations. Configure the title, enabled flag, defaultTabId, placement (0 Top, 1 Bottom, 2 Left, 3 Right) and assignments by editing the returned tabControl object. HTTP: POST commands/edit-nodes with action set-tab-control, nodeId, tabControl in operations and the expected revision. MCP: execute_batch with command set_tab_control, arguments nodeId and tabControl. MCP accepts the enum names or numbers. Duplicate a tab or entire control with duplicate_tab or duplicate_tab_control (nodeId and newNodeId).

The assignment maps component parameter IDs to Id, Title, Index, Selected and Enabled; stateVariants maps visual state flags to component variant IDs. Default=0, Hover=1, Pressed=2, Focused=4, Selected=8, Disabled=16; bitwise combinations are allowed. A tab may have its own headerTemplate and headerParameters (component values).

For a transient screenshot use the Preview selection scenario with SetDemoValue, or layout with tabSelections (control ID -> tab ID) and tabHeaderStates (header occurrence ID -> transient flags 1/2/4). These do not mutate a document.

## Example recipes

| Example | Component structure and appearance | Placement |
| --- | --- | --- |
| Material Tabs | Frame with Text and a Line bound to Selected | Top |
| Segmented Control | Rounded Frame with token-driven Selected fill | Top |
| IDE Tabs | Horizontal Frame containing Icon, Text, Ellipse; per-tab icon and unsaved bool | Top |
| Vertical Navigation | Fixed-width horizontal Frame with Icon and Text | Left |
| Dashboard Tabs | Vertical Frame with title, count and description parameters | Top |
| Mobile Navigation | Vertical Frame with Icon and Text, Fill width | Bottom |
| Nested Tabs | Another TabControl in a content Frame | Any |

Use Light/Dark color tokens for each ordinary component's fill and text, and assign state variants instead of special renderer code. The same seven examples can be generated as an editable FigVam document by running the supplied gallery creator against a running server (Node.js 22+):

```powershell
$env:FIGVAM_URL = "http://localhost:5000"
$env:FIGVAM_TOKEN = "<your authorized bearer token>"
node docs/examples/create-tab-gallery.mjs
```

Use the returned documentId in the editor. The script creates new screens, source components, typed bindings, variants, independent content and Light/Dark tokens through ordinary HTTP commands. It does not change any existing document.

The header panel supports `headerSizeMode` (Fixed, Content, Fill) on its thickness axis, `headerSize` for Fixed, `headerCrossAlignment`, and `headerOverflow` (Scroll, Clip). Its scrolling axis follows the placement; header sizing along that axis remains the responsibility of the ordinary component layout.

## Visual template authoring

Select a visual layer and expand the `Компонент / визуальный шаблон` section in the inspector. Create a component from the source layer, bind source properties to parameters and create variants with parameter overrides. Return to the TabControl inspector to assign the component, map tab context and visual states, and configure per-tab values. The source template navigation button opens the original editable component.

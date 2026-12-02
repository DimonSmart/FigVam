# NumericInput Template Gallery

Run the existing FigVam server and set `FIGVAM_URL` and `FIGVAM_TOKEN` to a development endpoint and bearer token.

```sh
node docs/examples/create-numeric-input-gallery.mjs
```

Open the returned document. The Gallery page has six ordinary-component compositions and a disabled instance of each. The Template sources page contains their editable component definitions. Classic Desktop starts at the minimum, Rounded Buttons starts at the maximum. Use Preview to enter an off-step or out-of-range value, hover, press, focus, step, switch Light/Dark, and reset. The same component variants handle the states independently.

The document does not contain copies of the projected parts. Edit a source definition and reopen Preview to see all its usages change. In the inspector, create a standard editable copy, assign an existing template, or restore the implicit standard.

Programmatic authoring uses `edit-nodes` with `set-control-template-roles` and `set-control-template`, or MCP `execute_batch` with `set_control_template_roles`, `set_control_template` and `create_default_control_template`. Read the profile or MCP `get_node_schema` for context and role contracts.

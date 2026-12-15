# Simplified Data Binding & Component Interactions acceptance

## RadioManager baseline

Source: Radio2 revision 19 (read through the FigVam MCP server). The source is not modified.
The baseline inventory is 32 prototype variables (including 10 manually maintained folder counters), 51 scenarios and two ordinary component definitions.

## Verification procedure on a build containing this change

1. Open a copy of revision 19. Keep the original unchanged.
2. Bind each folder badge to Count of its dataset array with the folder predicate. Search the visible list and verify the badges do not change; move a record and verify both folder counts update. Back and Restart must restore the corresponding values.
3. Declare the detail container context as SelectedItem of its keyed Single-selection collection. Bind title, content and other scalar fields through relative paths. Verify no-selection fallback, selection of two different rows, editing and switching selection without copying the draft. Save the selected record, cancel another edit, and verify the stored fixture remains unchanged outside Preview.
4. Expose the card's internal Click/Change control as a named Interaction Point. Assign the reaction to its consumer (including the repeated card) instead of duplicating a private implementation scenario. Check independent item keys, EventValue, Back and Restart. Rename the point, confirm the reaction remains attached; deletion while in use must fail with a diagnostic.
5. Inspect effective source, relative path, selected key, action trace and fallback. Export/import the reusable component and verify point identity references are remapped; reactions on consumers outside the export must not be copied.
6. Count saved variables and scenarios in the copy after migration; compare to the baseline. Record the exact revision and before/after counts, and note any behavioral differences rather than estimating savings.

## Automated coverage

BehaviorExpressionTests: filtered Count, context compilation, lexical boundary, missing value.
PrototypeBehaviorSessionTests: SelectedItem, stable keys, draft reset.
DocumentPreviewTests: public reaction routing, independent instances, rename and removal validation.
ComponentPackageTests: exported public contract, remapped identity and exclusion of external consumer reactions.

The live RadioManager acceptance and post-migration counts are not yet verified. The connected MCP instance runs an earlier application build.

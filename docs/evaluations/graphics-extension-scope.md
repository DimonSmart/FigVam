# Graphics extensions — implementation scope

The graphics proposal is broad. The user asked to omit unnecessarily complex or workaround-based items. The implementation uses the existing node profile, shared renderer, inspector, resource tokens and node commands. It does not introduce parallel graphics trees, CSS in persisted data, or rasterized controls.

| Proposal | Delivered / deferred |
|---|---|
| 4. Multiple fills | Deferred: a proper ordered typed union with stable IDs, asset/token dependencies, variant overrides, import/export and per-entry mutation is a new document contract. Additional hidden decorative nodes or extra fixed fill slots are not equivalent. |
| 5. Gradients | Existing editable linear gradients remain. Radial/angular types, geometry and direct canvas handles deferred together with the common fill model; a second incompatible gradient property would make future migration harder. |
| 6. Shadows | Added one independently optional innerShadow, with existing Shadow geometry, RGBA and reusable token; existing drop shadow unchanged. Two effects may coexist. Arbitrary ordered lists and per-entry enable/reorder deferred until a proper effects collection with stable IDs exists. |
| 7. Blur | Added layerBlur and backgroundBlur, 0–256 document units and compatible radius tokens. Layer blur is applied to the node subtree; background blur is exposed for Frame/Ellipse with shape rounding. No hit/geometry changes. |
| 8. Borders | Existing uniform borders, independent corners and Path alignment retained. Independent side width/color/pattern, outer/center stroke on general shapes and custom dash lengths deferred: inherited border styles, native control metrics, layout and clipping need one side/stroke model; adding dozens of unrelated fields would complicate consistency. |
| 9. Images | Cover has independent normalized focalX/focalY, 0.5 defaults. Existing Contain/Cover/Stretch and clipping remain. Manual full-image crop handles, rotation/reflections within crop and Tile deferred: they need an explicit image-placement model rather than attaching transformations to the node or duplicating assets. |
| 10. Masks | Deferred: persistent references, cycle checks, mask editing, hit geometry and alpha compositing must be implemented together. A visual clip alone would leave incorrect hit targets. |
| 11. Blend modes | All ten requested modes supported at element level, using the existing subtree isolation. Fill-level blend and configurable group isolation deferred to proper fill/composition model. |
| 12. Boolean operations | Deferred: needs multi-contour Path with holes, exact curve Boolean algorithm and non-destructive ownership of operands. Flattening result to pixels or approximation using masks is not acceptable. |
| 13–15. Model and UI | New scalar/typed values integrate with existing property inspector, local/variant overrides, token resolution and compatible appearance clipboard. No new compound effect/graphics style type; those depend on the future stable fill/effect collections. |
| 16–18. MCP, portability, performance | New fields are discoverable and editable by existing get/set/batch operations; no separate tools per scalar. Shared render path and tests enforce unchanged bounds; no claim of collection-level editing or new performance budgets. |
| 19. Acceptance | Separate tests exercise real property round-trips, CSS and visible background blur with unchanged geometry. GFX-02 is covered for the supported shape; GFX-05 Cover focus is supported. Full multi-fill/boolean/mask/crop scenarios are not claimed. |

The next meaningful architectural milestone is a single explicit ordered fill/effect value model, with stable IDs and migration from existing values. Implement that as a deliberate separate change rather than multiplying independent fields.

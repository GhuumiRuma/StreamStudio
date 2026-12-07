# StorageBuddy visual system

## Thesis

StorageBuddy is a filing cabinet, not a cloud dashboard. The path, the current folder, the selected
item, and the active transfer always outrank charts or promotional content.

## Own world

- Porcelain light surfaces and a deep graphite dark scheme; deep teal is reserved for the current
  location, primary action, progress, and focus.
- One workhorse system sans face, ruled rows, small folder tabs, and no decorative gradients.
- Folder/file actions use one icon and button grammar on every surface.
- The desktop rail becomes a three-destination Material-style bottom navigation bar at compact width.

## Composition

Desktop starts with the narrow location rail, a breadcrumb-and-search line, and a full-width file
table. A selected item reveals an inline action strip; create, rename, and delete stay in the same task
flow instead of opening unrelated pages. The persistent transfer tray lives above bottom navigation on
Android and floats at the lower-right edge on Windows.

## States

Every operation has busy, complete, canceled, failed, empty, and disabled states. Errors name the
failed action and a recovery step. Delete always includes a visible, non-reversible consequence.
Animations only indicate real progress or state changes and stop under reduced-motion settings.

## Adaptation and accessibility

- Android controls are at least 48 by 48 dp-equivalent CSS pixels and honor safe-area and IME insets.
- Windows keeps a dense table, keyboard focus, F2 rename, Delete, Ctrl+U upload, Enter, and
  double-click actions.
- Color is never the only state indicator; icon, text, shape, and contrast are carried together.
- The system dark scheme is complete rather than inverted.

This world is specific to the standalone StorageBuddy product and does not restyle Stream Studio or
ReelForge.

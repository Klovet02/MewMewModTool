The Tiles panel lets you paint directly in the Room Editor.

![](tiles.png)

## Getting started

Select a visible tile layer with a tileset assigned to it. Double-click the layer to open Tiles, or open Mew Mew > Mew Mew Tools > Tiles. Click a tile or drag across a group of tiles in the tileset to choose a brush.

Select a drawing tool before painting inside the room. A preview shows where the brush will be placed.

## Tools

- **Select (Esc):** Stop using a tile tool.
- **Pencil:** Draw tiles using the current brush.
- **Eraser (RMB):** Remove tiles.
- **Pick (Alt+LMB):** Pick a tile from the room. Drag to pick a group of tiles for a multi-tile brush.
- **Flood fill (Ctrl+LMB):** Replace connected matching tiles. Hold Shift for a global fill.
- **Line:** Drag to draw a line of tiles.
- **Rectangle:** Drag to draw a filled rectangle. Hold Shift for an outline.

## Brushes

Adjust Size to change the size of the brush. With a tile tool active, Ctrl+Mouse Wheel in the room also changes its size.

- X mirrors the brush horizontally.
- Y flips the brush vertically.
- Q rotates the brush 90 degrees counter-clockwise.
- R rotates the brush 90 degrees clockwise.
- B toggles Tiling, which repeats a multi-tile brush as you paint.

Use Undo (Ctrl+Z) to undo a tile edit or Ctrl+Y / Ctrl+Shift+Z (if you really wanna) to redo it. Toggle Grid to see the tileset grid overlay.

## Tileset palette

- **Full:** Show the complete tileset sheet.
- **Used:** Show only the tile IDs used in the active layer.
- **Nearby:** Show tiles near the current brush.
- **Near on pick:** Switch from Used to Nearby after picking a tile.

Use the fit and reset-zoom buttons to change the view of the tileset.

## Brushes and Libraries

Open the Brushes tab and choose **Save Brush** to save the selected brush with a name.

Open Libraries and choose **New Library** to group brushes together. Use **+ Brush** to add your current brush to a library, or **+Lib** to add a saved brush from the Brushes tab.

Use Load to select a saved brush. Enable **All tilesets** to browse brushes or libraries belonging to other tilesets. Use brushes matching the tileset on the layer you're editing.

## Tileset editing

Open a tileset resource to preview its tiles and edit supported tile properties and tile animations. This is separate from painting tiles inside a room.

See [Room editing](room-editor).

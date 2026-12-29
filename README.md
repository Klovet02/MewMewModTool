# MewMewModTool

> *\* (Next to the shop was...)*

> *\* (A monitor with a magical staff shoved into the side...)*

Mew Mew is a fork of [UndertaleModTool](https://github.com/UnderminersTeam/UndertaleModTool), focused on providing a more GameMaker-like editing experience, additional tools for working with GameMaker projects, and plenty of customization options. Options! OPTIONS!!!

Version: 2.0.0  
Based on: UndertaleModTool v0.9.2.0

Mew Mew is unofficial and is not an UnderminersTeam release.



<sub>GameMaker-like this, GameMaker-like that...</sub>

![Mew Mew workspace](docs/readme-screenshots/workspace.png)

# Downloads

[Download the latest Mew Mew release for Windows](https://github.com/Klovet02/MewMewModTool/releases/latest). See [all releases](https://github.com/Klovet02/MewMewModTool/releases) for other versions.

# Quick Start

1. Download the Mew Mew Windows ZIP from [Releases](https://github.com/Klovet02/MewMewModTool/releases).
2. Extract the ZIP into a new folder.
3. Open `MewMewModTool` folder and run `MewMewModTool.exe`.
4. Open your game's data file through File → Open.

Aseprite, Audacity, and GMLive are only required for their respective optional Lock-On features.

For Linux users, please use [Wine](https://winehq.org/).

# Features

## Code Editor

Mew Mew expands UndertaleModTool's Code Editor in several ways. Such as...

- Customizable syntax highlighting and rainbow brackets.

  ![Syntax highlighting and rainbow brackets](docs/readme-screenshots/syntax-highlighting.png)
- Autocomplete with function parameters, resource info, local variables, macros, and instance variables in objects and scripts. Global variable suggestions can also be enabled.

  ![Autocomplete](assets/help/autocomplete.png)
- Code folding, indentation, operator formatting, and more word-based GML syntax such as `is`, `isnot`, and `and then`.

  ![Code folding and operator formatting](docs/readme-screenshots/code-formatting.png)
- Split View for working with multiple resources side by side, including scripts, object events, rooms, sprites, and sounds. Both sides can hold multiple tabs, each with its own navigation history. Tabs can be moved between views.

  ![Code Editor Split View](assets/help/split-view.png)

  ![Split View with code and sprite editing in MINDWAVE](docs/readme-screenshots/split-view-mindwave.png)
- A dropdown for navigating scripts containing multiple functions, and for navigating and creating object events.

  ![Function dropdown](docs/readme-screenshots/function-dropdown.png)

  ![Event dropdown](docs/readme-screenshots/event-dropdown.png)
- GML History (`Ctrl+Alt+H`) for comparing earlier versions of your code. Navigate previously visited code locations and bookmark lines with the Code Editor shortcuts.

  ![GML History](assets/help/code-history.png)

### Keeping your code

Your code doesn't have to look different when you compile it!

Mewsrc stores your original GML alongside the compiled code, allowing it to preserve things that aren't normally restored in compiled game data, including comments, macros, enums, and formatting. The Mewsrc settings let you control how your code is formatted and whether operators such as `and then` are visually converted. Mewsrc also preserves macro references and can keep multiline arrays, including their line breaks and indentation. Code exports and other tools also include Mewsrc data.  

![Mewsrc settings](docs/readme-screenshots/mewsrc.png)

When needed, adding a resource that is already referenced by code will recompile affected code. Renaming an object also updates its associated event names. You can optionally recompile all code when saving a standalone data file as well.

### Code Tooltips

Hover over functions, variables, resources, and expressions to see additional information directly in the code editor.

- Function parameters, expected types, and descriptions.
- Sprite details and animated previews.
- Color previews, including named colors, hexadecimal values, and merged colors.
- Global variable descriptions and inferred initial values, including assignments and their locations where they can be determined.
- Macro definitions, including the final expansion of chained macros.
- Argument descriptions for supported games, such as item names in DELTARUNE.
- Custom descriptions for functions, objects, and global variables.

There are also color conversion and editing options, a Held Colors panel for saving and reusing colors, and shortcuts for opening the GameMaker manual. With the Inspector setting enabled, middle-click or Alt+Click a resource to inspect it. Click it again to open its editor.

![Custom Code Tooltips](docs/readme-screenshots/code-tooltips.png)

![Weapon argument tooltip](assets/help/argument-tooltip-weapon.png)

![Character argument tooltip](assets/help/argument-tooltip-character.png)

![Global variable initialization tooltip](assets/help/global-tooltip.png)

![Color conversion](docs/readme-screenshots/color1.png)

![Color previews](docs/readme-screenshots/color2.png)

![Merged color preview](docs/readme-screenshots/color3.png)

### Feather Diagnostics

Feather Diagnostics identifies problems in your GML while you're editing it. It can report GameMaker diagnostics alongside some of Mew Mew's own, including missing function calls, unclosed INI files, and mistakes when renaming function parameters. Funny Feather comments on your mistakes on the screen until you fix them.

![Feather Diagnostics](assets/help/feather-diagnostics.png)

![Funny Feather](assets/help/funny-feather.png)


When incompatible functions are detected (such as `array_contains` in DELTARUNE), the tool will block compiling and warn you. Not every function available in a newer version of GameMaker is available in the version a game was compiled with. If you did so...

Then, uhhhhhh

![Abandon All Hope](assets/help/bricked-data.png)



### Search in Code and Search & Replace

- Search code now includes comments and localized comments from DELTARUNE Chapter 1.
- Limit a search or replacement to the current code scope, including objects, scripts, and room code.
- Rename functions, or rename a local variable or parameter within its own function. Perform multiple replacements at once.
- Dock Search in Code and its results throughout the workspace. Esc collapses the docked search, and Ctrl+Shift+F opens it again.
- Search & Replace keeps Mewsrc, too.

![Searching for DELTARUNE loc comments](assets/help/search-comment.png)

## Workspace

### Asset Browser

- Organize resources into folders and collections, including subcollections within the normal resource categories.
- Rearrange resource categories and collections by dragging them. Copy, cut, and paste resource shortcuts between collections.
- Open multiple Asset Browser tabs and use Favorites and Recents to access resources.
- Preview sprites and objects directly in the Asset Browser. Sprite thumbnails and previews can be cached between sessions.
- Create and import resources from the right-click menu. Creating a resource from a collection puts it into that collection. You can also drag supported files and folders into the Asset Browser, including individual GML files.
- Navigate functions within their parent scripts instead of opening individual function code entries.
- Keep technical resources and cleaned data separate from the resources you normally work with.

![Asset Browser collections](assets/help/collections.png)

### Inspector

The Inspector lets you view and edit resource properties without leaving whatever you're currently editing.

- Inspect objects, sprites, sounds, and other resources.
- Preview sprite frames and sounds, and edit parameters.
- Pin a resource to a second Inspector, resize it, and swap it with the active Inspector.
- Optionally preview rooms in the Inspector. Room previews can be disabled under Niche Tweaks.

![Inspector](assets/help/inspector.png)

### Dock Layout

Move the Asset Browser, Inspector, Search in Code, and output panel around the workspace. Panels can share a dock, collapse, or open in their own windows. Search in Code and its results can be docked too. F12 expands or collapses the docks while keeping their layout. You can also reset the layout if you've moved everything somewhere you don't want it to be.

![Dock layout](docs/readme-screenshots/dock-layout.png)

![Detached panels](docs/readme-screenshots/dock-popout.png)

## Resource Editors

### Object Editor

- A GameMaker-inspired object interface with event management and resource properties.
- Edit parent objects and assigned sprites using resource pickers with thumbnail previews.
- Open an object's sprite or referenced resources directly.
- Edit object physics properties, including a polygon editor for physics shapes with mouse-wheel zoom and middle-mouse panning.

![Object Editor](assets/help/object-editor.png)

![Sprite picker](docs/readme-screenshots/sprite-picker.png)

![Object picker](docs/readme-screenshots/object-picker.png)

### Room Editor

- Open an object's events without leaving the Room Editor.
- Work with only the active layer or use Solo layer to hide the other layers temporarily.
- Toggle grid visibility and snapping independently. Rooms zoom to fit when opened.
- Move, resize, rotate, and nudge object instances and supported sprite assets. Numeric fields can accept arithmetic expressions.
- Copy instances between rooms, or cut an instance and move it to another room while retaining its creation code. Undo can move it back.
- Paint objects and sprites into compatible layers by holding Alt and dragging with the left mouse button. Undo removes an entire painting stroke.
- Inspect resources, browse room elements or layers, and open Split View while working in a room.

![Room Editor](assets/help/room-editor.png)

![Object event editing in the ANTONBLAST Room Editor](docs/readme-screenshots/room-editor-antonblast.png)

### Tiles

Based on the tile editor from UTMT: CE, you can paint tiles directly in the Room Editor without opening a separate tile editor.

- Open the Tiles panel and select a tile layer with a tileset. Use a single tile or a multi-tile brush.
- Paint, erase, pick tiles from the room, flood fill, draw lines, and draw filled or outlined rectangles. Preview a brush before placing it.
- Mirror, flip, or rotate brushes, change their size, and toggle tiling for multi-tile patterns.
- Browse the entire tileset, tiles already used in the active layer, or tiles near the current brush.
- Save brushes for later and organize them into libraries. Undo and redo tile edits.

You can also preview tilesets and edit tile animations in the tileset editor, where supported by the game.

![Tiles panel](assets/help/tiles.png)

### Sprite Editor

The Sprite Editor from UTMT-WaddleTools is integrated directly into Mew Mew's sprite resource view rather than being a separate script you have to run.

- Edit frames, origins, sprite properties, and texture groups. Undo and redo changes to sprite frames.
- Draw and edit collision masks without having to create a separate image. Preview and play sprite animations while editing masks. Use the mouse wheel to zoom and middle-mouse drag to pan.
- Preview the original and replacement sprite during supported sprite replacements.
- Clear a sprite's texture data without deleting the sprite resource itself.
- Open sprites in Aseprite and import your edits back into Mew Mew (requires Aseprite to be installed).

![Sprite Editor](assets/help/sprite-editor.png)

![Collision Mask editor](assets/help/collision-mask.png)

### Sound Editor

View a sound's waveform, use playback controls, and edit its parameters through the Inspector. You can also open them directly in Audacity (requires Audacity to be installed).

![Sound Editor](docs/readme-screenshots/sound-editor.png)

## Collaboration

Collaboration is still in development and is not yet available in public releases.

Collaboration lets multiple people work on the same game through GitHub without constantly sending entire `data.win` files back and forth.

Mew Mew exports supported game resources into a GameMaker-style folder structure for Git, tracks changes, and lets you review what you're sending or receiving from other contributors.

- Create or join a Collaboration project and connect it to a GitHub repository.
- Review your local changes in Mine and other contributors' changes in Incoming.
- Compare changes to code and other resources, including side-by-side sprite previews.
- Commit changes individually or group multiple changes together under one commit.
- Push your changes, view resource revision history, and filter changes by resource type.
- Accept or reject incoming resources individually.
- Review conflicts before applying supported incoming changes to the open game.
- Synchronize supported custom Code Tooltip descriptions and folder layouts. Shared folder changes are published when the data file is saved.

Collaboration requires Git. Contributors should start with the same data when creating or joining a project. Mew Mew can initialize Git in the selected project folder, but you will need to create the GitHub repository yourself.

The Collaboration window includes a Guide for setting up and using the system.

![Collaboration code comparison](docs/readme-screenshots/collaboration.png)

![Collaboration sprite comparison](docs/readme-screenshots/collaboration-sprites.png)

## Resource Importing and Exporting

The Resource Importers and exporters were updated. Exporters now contain more information like metadata for sprites and objects, and Rooms can be imported too.

Collaboration uses the resource exporter to track supported changes in Git.

## Mew Mew Tools and Game-specific Features

**Mew Mew Tools** contains Clean, the Flag List, the Plot List, the Localization Editor, Held Colors, and Tiles. Tools are available depending on the loaded game and your settings.

- Clean removes unused string and texture data, emptying their contents and moving them to their own section.
- The Flag List provides flag descriptions for supported games (UNDERTALE, DELTARUNE), tempflags and filters for showing or hiding used and unused entries. Flag Search lets you find their usages.
- The Plot List provides descriptions for plot values in UNDERTALE and DELTARUNE.
- The Localization Editor lets you search, add, edit, rename, and delete entries in supported DELTARUNE and Pizza Tower localization files.
- Held Colors lets you keep a list of colors from your code for later use.
- Tiles opens the Room Editor's tiling panel.

Mew Mew also includes additional support for DELTARUNE and UNDERTALE:

- A dialogue expression picker.
- Game-specific Code Tooltips for supported functions, flags, items, and equipment.
- DELTARUNE item and equipment names.
- Additional navigation within supported DELTARUNE item and equipment scripts.
- An optional setting for numbering cutscene dialogue boxes.

Pizza Tower localization calls can also display their English text as comments in the Code Editor.

![Pizza Tower Localization Editor and localized code comments](docs/readme-screenshots/localization-pizza-tower.png)

![Flag List](docs/readme-screenshots/flag-list.png)

![Flag Search](assets/help/flag-search.png)

![Dialogue expression picker](docs/readme-screenshots/dialogue-picker.png)

## Testing and Recovery

- Playtesting runs the currently loaded game data without saving over the original file. The Output panel displays runtime logs from supported games, including DELTARUNE launched through Chapter Select.
- Playtest with Debug can enable `global.debug` in a temporary copy of DELTARUNE chapters.
- Create extensionless recovery copies of game data in case every .win file gets deleted by... certain. Programs.
- Configure rules to mirror saved game data to other locations.

### GMLive

GMLive can be used with Mew Mew to update code in a running playtest. Select your GMLive `.yymps` file in Settings, mark code with **Is Live?**, and start a playtest. Ctrl+Alt+Enter sends the current code to the live session.

You can also enable **Auto-hook all code for Live (Experimental)** to try hooking all code entries when starting a playtest. Compatibility can vary between games, depending on their GameMaker version.

GMLive is a separate tool by YellowAfterlife. Mew Mew injects the necessary code into the temp data, so GMLive isn't permanent.

## Customization

Options! More options!

- Multiple custom themes, with configurable colors and Code Editor syntax colors.
- Icon sizes, UI scaling, and dock layouts.
- Smooth scrolling, if you're into that.
- Customizable Welcome Screen images and backgrounds as part of theme presets.
- Theme presets that can be imported and exported as ZIP files.
- Use different themes depending on how many instances of Mew Mew are open.
- Optional background music and playlist settings, and Discord presence settings.

![Settings](assets/help/settings.png)

![Welcome Screen](docs/readme-screenshots/welcome-screen.png)

![Theme customization](docs/readme-screenshots/themes.png)

![OneShot appearance](assets/help/appearance-oneshot.png)

![UndertaleModTool appearance](assets/help/appearance-undertalemodtool.png)

![Background music controls](assets/help/background-music-menu.png)

![Now playing notification](assets/help/background-music-now-playing.png)

## Help

The Help section at the top of the Asset Browser contains instructions, controls, examples, and screenshots for various Mew Mew features, along with access to the GameMaker manual.

# Building

Mew Mew is based on the Windows GUI version of UndertaleModTool v0.9.2.0.

The source code for Mew Mew lives under [`native/`](native/). The Windows distribution uses .NET 10.

To build Mew Mew, use the .NET 10 SDK on Windows and open [`native/UndertaleModTool.sln`](native/UndertaleModTool.sln).

For more information about UndertaleModTool, see its [official repository](https://github.com/UnderminersTeam/UndertaleModTool).

# Credits

Mew Mew by Osmo, with testing by Team Twisted, December, Gooiff, An Egg, and SirIroncastle.

Original Mew Mew artwork by MiMi (Team Twisted). The two decorative tiles are by EvilJulia, via The Spriters Resource. DELTARUNE character sprites and Chapter 5 sound effects are from DELTARUNE by Toby Fox and the DELTARUNE team.

Based on UndertaleModTool by krzys_h and the Underminers team.

GameMaker IDE icons are from [GameMaker](https://gamemaker.io/), by YoYo Games. Mew Mew is not affiliated with GameMaker or YoYo Games.

The Sprite Editor is based on the Sprite Editor from [UTMT-WaddleTools](https://github.com/Poyoguy350/UTMT-WaddleTools), by Poyoguy350.

The Flag List for DELTARUNE was made with the descriptions from Tenna Editor.
The UNDERTALE Flag List was made with Flowey's Time Machine and the Undertale Wiki.

## License

Mew Mew Mod Tool's source code uses the GNU General Public License v3.0. Third-party artwork, icons, and audio remain subject to their respective rights.

See [`LICENSE.txt`](LICENSE.txt).




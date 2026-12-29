## Search tools

- **Search in Code:** Find code, resource references, strings, and comments. Press Shift+F1 on a symbol to search its usages.

- **Search & Replace:** Replace matching text across code entries.

- **Find Objects in Rooms:** Find instances of an object across rooms.

- **Find Objects with Sprite:** Find objects assigned to a sprite.

- **Flag Search:** Find flag usages in DELTARUNE.

Use **Current code scope only** to limit a search or replacement to the current object, script, or room code. Escape can cancel a running search and keep the results found so far, or cancel Search & Replace before changes are applied.

Search in Code and Search Results can be docked in the workspace. Escape collapses docked search panels and Ctrl+Shift+F opens them again. Reuse Search in Code window, under Niche Tweaks, refocuses the window instead of making a new one.

## Refactoring

Compile your code before using Rename (F2). Local variable and parameter renames target their own function scope, rather than every identifier with that name in the script.

Search & Replace preserves Mewsrc where possible and attempts to roll back changes if a replacement fails.

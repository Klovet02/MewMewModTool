GML is compiled when switching between code entries. Press Ctrl+Shift+Enter to compile manually. Your code may be reformatted according to your Mewsrc settings.

Ctrl+Alt+Enter forces a recompile, including when the code has not changed. During an active GMLive playtest, this shortcut sends code to Live instead if the current entry is hooked.

## Recompiling on save

In Settings, the Code Editor has two separate options.

- **Recompile all code on data file save** recompiles GML when saving a standalone data file.
- **Recompile all code on project save** recompiles GML when saving a project.

If Mew Mew blocks a standalone data file save because the file was previously saved with full recompilation, reopen the saved file before saving with recompilation disabled, or re-enable full recompilation.

## GameMaker compatibility

Mew Mew prevents compilation when certain functions require a newer version of GameMaker than the game uses. Not all newer functions work in older games.

See [Feather Diagnostics](feather-diagnostics) and [Mewsrc](source-preservation).

## Playtesting

See [Playtesting](playtesting) for running your loaded game data without saving over the original WIN and [GMLive](gmlive) for updating compatible code while the game is running.

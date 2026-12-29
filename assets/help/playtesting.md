Playtesting runs the currently loaded game data without saving over your original data.win. Press F5 or choose File > Playtest > Playtest.

## DELTARUNE

Mew Mew creates temporary copies of the selected chapter and Chapter Select, then launches the game through the DELTARUNE executable.

## Playtest with Debug

For supported DELTARUNE chapters, this option sets `global.debug` to 1 in the temporary chapter.

## Output

Runtime logs and Windows debugger output are displayed in the Output panel for supported games, including DELTARUNE playtests and transitions through the Chapter Select.

Output automatically scrolls if you were already at the bottom. Scroll up to read earlier messages without being taken back down by new output.

## GMLive

With a compatible GMLive package configured, Mew Mew can hook code in the temporary playtest and update it while the game is running. See [GMLive](gmlive) for setup and controls.

## Troubleshooting

Close any running DELTARUNE processes before starting another playtest. Mew Mew removes the temporary data after the game is closed.

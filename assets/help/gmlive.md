GMLive by YellowAfterlife can be used as a Lock-On tool with Mew Mew to update compatible GML while a playtest is running.

## Setup

- You need your own compatible GMLive package (`.yymps`).
- Open File > Settings > Tools & Media and select the package using GMLive path.
- Open the code you want to update during a playtest. Right-click inside the Code Editor and enable Is Live
- Start a playtest with F5. Mew Mew hooks the marked code in the temporary game data.

## Updating the running game

Edit hooked code and press Ctrl+Alt+Enter to send the current GML to Live.

 When you're done testing, compile and save your changes if you want to keep them.

## Auto-hook all code (Experimental)

In Settings, enable Auto-hook all code for Live (Experimental) to attempt to hook object events, room creation code, and scripts at the start of a playtest. You won't need to mark each entry individually.

Preparing a playtest will take longer with this option enabled. If an entry fails, GMLive can't effect it.

## Limitations

GMLive code is injected into the temporary playtest data. GMLive is a separate tool and its runtime compatibility varies by game and GameMaker version.

Marking code after launching a playtest does not hook it into the already running game. Restart the playtest if you need to hook different code.

See [Playtesting](playtesting) and [Compiling](compiling).

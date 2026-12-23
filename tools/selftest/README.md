# Restock Low self test

A throwaway BepInEx plugin that tests the Restock Low button in the real game
with nobody at the keyboard. It is never shipped and is not part of the plugin
build (`KitsunePricer.csproj` leaves `tools/` out).

## What it does

1. Presses Continue on the title screen, so the autosave loads.
2. Opens the game's own restock app and presses Restock Low (case A).
3. Copies the restock screen the way Enhanced Prefab Loader builds its shop
   screen: a copy of the GameObject, with the `RestockItemScreen` swapped for a
   subclass that lists its own items and resets the click of the buttons it
   knows. It does this twice:
   - case B: the Restock Low button comes along with the copy, and the shop
     keeps its items in a private `pageItems` list, as the loader's does;
   - case C: the copy has no button yet and no such list, so the button is
     made fresh and only the open page can be read.
4. Writes each cart to `RestockLowSelfTest.log` beside the DLL, then quits the
   game.

While a press runs, loose boxes are marked as racked, in memory only, so every
empty rack slot counts as low. Nothing is checked out.

**Every save call is blocked while this plugin is installed.** Take it out of
`BepInEx/plugins` as soon as the run is over.

## Running it

Steam must be running. `DebugLogging = true` in the plugin's config adds the
plugin's own lines to `KitsunePricer.diag.log`.

1. Build the plugin and this project, both in Release.
2. Keep a copy of the installed `BepInEx/plugins/KitsunePricer.dll`.
3. Copy the freshly built `KitsunePricer.dll` and `RestockLowSelfTest.dll` into
   `BepInEx/plugins`.
4. Start `Card Shop Simulator.exe`. It runs for about 40 seconds and closes.
5. Read the log, or run `python check.py RestockLowSelfTest.log`: it compares
   each cart with what the log's own rack list says is low.
6. Delete `RestockLowSelfTest.dll` and its log, and put the installed plugin
   back.

The stockers keep working while the save loads, so what is low differs a
little from run to run. `check.py` compares each run with its own rack list.

## What it cannot show

The stand-in shops sell base game items. A real content mod's items sit past
the end of the base game's restock list, and only a game with Enhanced Prefab
Loader, a host (QOL ShopOS or Phone Overhaul) and a content mod installed
shows that part working.

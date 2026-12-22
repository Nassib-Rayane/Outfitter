# Outfitter

Shows which outfits NPCs really get in a Mod Organizer 2 setup, from which mod, and why, and lets you add outfits or change their odds without touching the original mods.

Many mods hand out outfits with SPID, each with its own chance. SPID tries their lines in order and the first that passes wins, so a line's real share is often far from the chance written in it. Outfitter works out the real one.

It is for Skyrim Special Edition / Anniversary Edition with Mod Organizer 2, on Windows. This is a first version, tried on one large setup only: look at what a change comes to in the Changes tab before you apply it.

## Use

Build it (see below) and start `src\Outfitter.App\bin\Release\net10.0-windows\Outfitter.exe`, by itself or from MO2. From MO2, it opens again outside of it, so MO2 is not locked meanwhile. It asks for the MO2 folder when it cannot tell which one to read (the one with `ModOrganizer.ini` in it; `MO2 folder...` changes it), then reads the selected profile, in about 20 seconds with 3,700 mods.

| Tab | What it is for |
|---|---|
| Groups | What bandits, vampires, guards... wear, with the real share of each outfit. Add an outfit here. |
| NPCs | One NPC, named or not: every step that leads to its outfit. |
| Distributions | Every line handing out an outfit: chance written, real share, state. |
| Problems | Lines that are broken, have no effect or lose most of their NPCs to others, and why. |
| Changes | What you changed, what it does to each group, and the files it comes to. Apply, Discard, Undo. |
| In game | How the prediction compares with a recorded game. |

The panel on the right shows the outfit you picked: its mod and those of its pieces, with a link to their page when MO2 knows it, and how it looks in 3D. Drag to turn it, drag with the right button to move it, wheel to zoom, double-click to start over; `Another draw` picks again in its leveled lists, and `Another NPC` in those the NPC itself comes from.

Changes are written to one MO2 mod, `Outfitter Output`, only when you press Apply. Enable it once in MO2 and keep it at the bottom of the left pane, so that its copies of other mods' files win. Outfitter never edits `modlist.txt`, other mods or saves, and makes no plugin.

The command line does the same: `outfitter scan`, `explain <NPC>`, `give`, `chance`, `changes`, `undo`, `verify`, `render <outfit> <file.png>` (`src\Outfitter.Cli`).

## What is taken into account

In the order the game applies them: plugins, Dynamic NPCs (from its report), SkyPatcher, SPID. The rules below were checked in game:

- An NPC whose own outfit SkyPatcher changed is never dressed by SPID. The same is assumed for Dynamic NPCs.
- SPID leaves alone NPCs without an outfit of their own, and armors with no model for the NPC's race.
- Files are read in ordinal order, capitals first; `FinalOutfit` before `Outfit`.
- Each placed NPC draws its own outfit; keywords are drawn once for all copies of an NPC.
- Keywords are given in the order of what their filters name: first those that name no other keyword, last those that name the most.
- An NPC built on another single NPC copies it as the game loads. What SkyPatcher then changes on one no longer reaches the other.

Not taken into account: outfits changed by scripts during play, SPID filters on a location, and the level an encounter zone gives its NPCs.

## The 3D view

It is drawn from the files the game loads, those BodySlide built included, by the processor alone. As in game: the addon made for the NPC's race, one addon per part of the body, record textures over those of the mesh, the NPC's weight, skin tone and face. An outfit is shown on Ysolda or Mikael unless you pick an NPC.

What an outfit leaves bare on the trunk is drawn as a plain grey dummy, and children are never shown. Physics, shader effects and the game's lighting are not reproduced.

## In-game check

`native\OutfitterProbe` is a small read-only SKSE plugin. In the MO2 mod `Outfitter Probe`, it records what NPCs are given and wear in `SKSE\OutfitterProbe\*.jsonl`, next to the saves; nothing goes into the save. The In game tab compares that file, and SPID's own log, with the prediction. Compare before the next launch: SPID overwrites its log each time.

## Build

With the .NET 10 SDK:

```
dotnet build src\Outfitter.App -c Release
dotnet build src\Outfitter.Cli -c Release
dotnet test tests\Outfitter.Tests
```

The SKSE plugin is only needed for the in-game check: `native\OutfitterProbe\build.ps1`, with CMake, Ninja and the C++ tools of Visual Studio 2022. Its first build downloads CommonLibSSE-NG.

Settings and the undo history are kept in a `work` folder: next to the sources, or next to the program when it was moved elsewhere.

`src\Stt.Vfs` and `src\Stt.Nif` are copies of what Skyrim Stability Tester uses to read MO2 profiles and NIF files.

## License

GPL-3.0, as [Mutagen](https://github.com/Mutagen-Modding/Mutagen), which reads the plugins. See `LICENSE`.

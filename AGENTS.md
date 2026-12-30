# Working on Stage Tour ASIO

Technical notes for AI agents and developers. [README.md](README.md) is for players: it's shown on GitHub and packaged as the Thunderstore page.

ASIO output and microphones for STAGE TOUR, as a BepInEx 6 (IL2CPP) mod.

## Rules

- Keep README.md clear and short. It lists what this mod adds, not what it doesn't do or what the game does by itself. Technical details go here.
- When a setting changes, update its description in `Settings.cs` and the table in README.md together.
- If ASIO fails in any way, the game must still have sound.
- README.md shows the screenshots in `docs/` through full GitHub addresses, as Thunderstore needs. Published versions keep pointing there, so don't rename or delete them.
- Thunderstore requires the AI disclosure in README.md and in the DLLs (`Directory.Build.props`), and the "AI Generated" category.
- Don't say something works in the game unless a person has tested it there.

## Build and release

You need the .NET 8 SDK or newer. No game files are needed.

```
dotnet build Package.proj
```

This writes `dist/StageTourASIO.zip`, ready for r2modman (Settings > Import local mod) and for Thunderstore.

For a new version, change `version_number` in `thunderstore/manifest.json` (the only place it's written) and add a `## VERSION` section to `thunderstore/CHANGELOG.md`.

On Thunderstore, the files of an uploaded version can't be changed. Its README and changelog can be edited on the package's page: make the same change here. Never change `name` in the manifest, not even its capitals: another name is another package, and other capitals are refused.

To publish a version:

1. Push the changes to `main`.
2. A person starts the **Release** workflow on GitHub (Actions > Release > Run workflow), or pushes the tag `vVERSION`. It builds the zip and creates the release, with the changelog section as its notes.
3. A person downloads that zip from the release and uploads it to Thunderstore: community STAGE TOUR, categories Mods, Audio and AI Generated.

If Thunderstore rejects an upload with "Invalid submission", a moderator has to review it: ask on [their Discord](https://discord.thunderstore.io/).

## How it works

The game plays its sound with FMOD Studio 2.03, which has an ASIO mode the game never turns on. The mod turns it on, and changes what the game's own calls to FMOD do while it's active.

There are two DLLs, because of when they load:

- **`patcher/`** (StageTourASIO.dll) does the work. It's a preloader patcher, since plugins can load after the game has started FMOD.
- **`ui/`** (StageTourASIO.Settings.dll) is a normal plugin that adds the page in the Mod Settings mod, which can't see patchers. ASIO works without it, from the config file.

They don't reference each other. `Settings.cs` is compiled into both: the config file, and the names of the commands that the page sends to the patcher.

| File in `patcher/` | |
|---|---|
| `Patcher.cs` | Entry point: loads FMOD and installs the hooks |
| `ExportHook.cs` | Redirects FMOD's exported functions to ours |
| `Fmod.cs` | The FMOD functions and structs we use |
| `AsioSwitcher.cs` | Start and stop, together with the game's FMOD |
| `AsioSwitcher.Output.cs` | Choosing the output and input drivers |
| `AsioSwitcher.Hooks.cs` | What the game's calls to FMOD do now |
| `AsioSwitcher.Page.cs` | What the settings page can ask for |
| `AsioSwitcher.Reconnect.cs`, `DriverProbe.cs` | Lost drivers |
| `AsioInput.cs` | Our own ASIO host, for a separate input driver |
| `Microphones.cs` | Shows its inputs to the game as FMOD microphones |
| `FmodInputGain.cs` | Input Volume for microphones that FMOD records itself |
| `DriverWatch.cs` | Delay and real sample rate of the driver FMOD uses |
| `DriverPanel.cs`, `LevelMeter.cs`, `AudioTest.cs` | Control panels, live level, tests |

## What we learned about FMOD and ASIO

- Inline hooks on FMOD crash. IL2CPP finds FMOD's functions with GetProcAddress, so changing the export table is enough.
- While FMOD runs, its output, driver and ASIO channels can be changed; its buffer and sample rate can't.
- FMOD can report success and still have gone silent: check GetOutput after each change.
- Turning ASIO on while FMOD runs starts the *first* driver on the PC, before another can be chosen. If that one fails, ASIO stays out of reach until a restart.
- FMOD runs one ASIO driver at a time, which is why a separate input needs our own host.
- An ASIO driver drives FMOD's clock. When the clock stands still, the driver is gone.
- FMOD asks the driver for its own sample rate and doesn't notice a refusal.
- FMOD doesn't tell a driver's delay, or give access to its instance. All instances of a driver share one method table, so `DriverWatch` replaces `start` there.
- Unplugging a Behringer FLOW 8 crashes the game with heap corruption (0xc0000374), also without this mod. Probably the game's MIDI input: Minis uses RtMidi, which had such a bug before 6.1.0 (keijiro/jp.keijiro.rtmidi#27).
- The hooks are called by the game's native code, so no exception may leave them.
- `Fmod.AdvancedSettings` is laid out for FMOD 2.03. After a game update with another version, check it before changing the version test in `RouteOutputs`.

## Tests

`tests/run.sh` runs the real DLLs under Wine, with a real FMOD library, Mod Settings' real page code and two simulated ASIO drivers. Give it test names to run only those. It takes about 3 minutes and needs Linux with Wine, mingw-w64, the .NET SDK, and these:

| Variable | |
|---|---|
| `FMOD_DLL` | A 64-bit Windows `fmod.dll`. Tested with 2.00.22; for another version, also set `FMOD_VERSION`, such as `0x20106` |
| `BEPINEX` | The unpacked Windows BepInEx 6 IL2CPP pack |
| `WIN_DOTNET` | The unpacked Windows x64 .NET 6 runtime |
| `MODSETTINGS` | A checkout of [StageTour-ModSettings](https://github.com/sky0matic/StageTour-ModSettings) |

It registers the two simulated drivers in Wine's registry. The tests can't show how things look in the game, or what real drivers do.

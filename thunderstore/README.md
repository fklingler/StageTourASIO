# Stage Tour ASIO

Play STAGE TOUR through your audio interface's ASIO driver, for low delay, and sing through any of its inputs.

- **ASIO output** on the pair of outputs you choose.
- **ASIO microphones:** each input of your interface can be a microphone in the game. The input driver can be a different one from the output, for example Voicemeeter for the sound and your interface for the mics.
- **Set up in game:** test sound, live microphone level, volumes, and the delay your drivers report. Most changes need no restart.
- **Keeps the sound going:** if an ASIO driver stops, the game carries on through Windows audio and returns to ASIO when it can.

The mod doesn't touch scoring, saves or online features.

## You need

- Windows.
- An ASIO driver, preferably the one made for your audio interface. ASIO4ALL and virtual drivers such as Voicemeeter's can work too.

## Set up

1. Install with r2modman or the Thunderstore app, and start the game modded. Nothing changes until you choose a driver.
2. Go to **Main menu > Mods > ASIO**. Choose your **Output Device** and press **Test Output**. You should hear a guitar: left, right, then both.
3. For microphones on another driver, choose it as **Input Device**. Otherwise leave it on *Same as Output*.
4. Leave the screen, or press **Apply Changes**.
5. Choose your microphone in the game's own microphone settings. With a separate Input Device, each input has its own entry, such as "1: IN 1 (FLOW ASIO Driver)".
6. Back in Mods > ASIO, sing at your loudest and watch **Mic Level**: it should reach yellow, but not red. Set the gain on your interface first, then **Input Volume** if needed.
7. Run the game's audio calibration again.

## Settings

| Setting | What it does |
|---|---|
| Enabled | Turns the whole mod on or off |
| Output Device | ASIO driver for the game's sound. *Windows Audio* leaves the sound as it is |
| First Output Channel | 1 plays on outputs 1-2, 3 on outputs 3-4, and so on |
| Output Volume | 0% to 200%, on top of the game's own volumes. Only while the output is ASIO |
| Input Device | ASIO driver for microphones, or *Same as Output* |
| Input Volume | 0% to 400%, as the game hears the microphones |
| Input To Test | Which input Mic Level and Test Microphone use. *Loudest* finds the one your microphone is on |
| Input Buffer Size | Smaller means less delay, but can crackle. 0 uses the driver's own setting. Only for a separate Input Device |
| Output Buffer Size | The same for the output. 0 keeps the game's value. **Needs a game restart** |
| Output Sample Rate | 0 is the game's rate, normally 48000 Hz. The driver is switched to it, also for other programs. **Needs a game restart** |

**Test Microphone** records 4 seconds and plays them back, so you can hear crackling, hum or distortion. The **Open Driver Panel** buttons open the driver's own settings; the window can appear behind the game, so press Alt+Tab.

**Delay** is what the drivers report. It leaves out speakers, wireless links and the game itself, and virtual drivers only count their own part, so use it as a starting point for calibration.

## If something is wrong

Look at **Status** first: it says what is in use and what went wrong. The box under the list has the details.

- **No sound:** check First Output Channel. Some drivers only work with one program at a time, so close the others.
- **Crackling:** use a larger buffer. Many drivers only follow the buffer size set in their own panel.
- **Everything sounds too slow or too fast:** the driver is locked to another sample rate. Status says which one to choose.
- **The microphone is gone after changing Input Device:** choose it again in the game's microphone settings.
- **ASIO can't be turned on while the game runs:** restart the game. FMOD, the game's audio engine, first has to start the first ASIO driver on your PC, and that one may be unavailable.
- **The game crashes when you unplug your interface:** this can happen without this mod too, with interfaces that are also MIDI devices, such as the FLOW 8. Close the game before you unplug.
- **The game doesn't start, or has no sound at all:** disable the mod in r2modman, and report it.

When you report a problem, include `BepInEx/LogOutput.log`. In r2modman: Settings > Browse profile folder.

## Good to know

- While ASIO is active, the game's own output device choice is ignored.
- If the output driver comes back during a song, the mod waits for the microphones to be free before it switches back. If the driver keeps stopping, the mod stays on Windows audio until you press Apply Changes.
- With *Same as Output*, Mic Level and Test Microphone cover the first 32 inputs.
- This mod doesn't play your voice back while you sing. If you hear yourself, it's the game or your audio interface. For vocal effects, there's the MicPassthrough mod.
- A game update that changes its audio engine can break this mod until it's updated.
- Settings are saved in `BepInEx/config/community.stagetour.asio.cfg`.

**Manual install:** you need [BepInExPack IL2CPP](https://thunderstore.io/c/stage-tour/p/BepInEx/BepInExPack_IL2CPP/) and [ModSettings](https://thunderstore.io/c/stage-tour/p/sky0matic/ModSettings/). Copy the `patchers` and `plugins` folders from the zip into the game's `BepInEx` folder. `StageTourAsio.dll` only works from `patchers`.

## Tested with

One Windows PC, with a Behringer FLOW 8 as input and Voicemeeter as output, including full songs with vocals and closing Voicemeeter while the game runs. Reconnecting a lost input was only tested with simulated drivers. Reports about other interfaces are welcome.

## Built with AI

The code and documentation were written by Claude (Anthropic), directed by a person who tested the mod in the game. It is provided as is, without warranty.

ASIO is a trademark of Steinberg Media Technologies GmbH. This mod is not affiliated with Steinberg, Firelight Technologies or the makers of STAGE TOUR.

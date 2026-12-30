# Stage Tour ASIO

Play STAGE TOUR through your audio interface's ASIO driver, for low delay, and sing through any of its inputs.

- **ASIO output** on the pair of outputs you choose.
- **ASIO microphones:** each input of your interface can be a microphone in the game. Input and output can use different drivers.
- **Set up in game:** test sound, live microphone level, volumes, and the delay your drivers report. Most changes need no restart.
- **Automatic fallback:** if an ASIO driver stops, the game carries on through Windows audio and returns to ASIO when it can.

| Output | Input |
|---|---|
| ![Output settings with the test sound](https://raw.githubusercontent.com/fklingler/StageTourASIO/main/docs/output.png) | ![Input settings with the live microphone level](https://raw.githubusercontent.com/fklingler/StageTourASIO/main/docs/input.png) |

You need Windows and an ASIO driver, preferably the one made for your audio interface.

## Install

1. Open **r2modman** or the **Thunderstore app**, select **STAGE TOUR** and choose a profile.
2. Find **StageTourASIO** in the online list and download it with its dependencies.
3. Start the game with **Start modded**.

**Without a mod manager:** install [BepInExPack IL2CPP](https://thunderstore.io/c/stage-tour/p/BepInEx/BepInExPack_IL2CPP/) and [ModSettings](https://thunderstore.io/c/stage-tour/p/sky0matic/ModSettings/). Then download the zip from the [latest release](https://github.com/fklingler/StageTourASIO/releases/latest) and copy its `patchers` and `plugins` folders into the game's `BepInEx` folder.

## Set up

1. Go to **Main menu > Mods > ASIO**, choose your **Output Device** and press **Test Output**. You should hear a guitar: left, right, then both.
2. If your microphone is on another driver, choose it as **Input Device**.
3. Leave the screen, or press **Apply Changes**.
4. Choose your microphone in the game's microphone settings.
5. Back in Mods > ASIO, sing at your loudest and watch **Mic Level**: it should reach yellow, but not red. Adjust the gain on your interface, or **Input Volume**.
6. Run the game's audio calibration again.

## Settings

| Setting | What it does |
|---|---|
| Enabled | Turns the whole mod on or off |
| Output Device | ASIO driver for the game's sound, or *Windows Audio* |
| First Output Channel | 1 plays on outputs 1-2, 3 on outputs 3-4, and so on |
| Output Volume | 0% to 200% |
| Output Buffer Size | Smaller means less delay, but can crackle. 0 keeps the game's value. **Needs a game restart** |
| Output Sample Rate | 0 is the game's rate, normally 48000 Hz. Also changes it for other programs using the driver. **Needs a game restart** |
| Input Device | ASIO driver for microphones, or *Same as Output* |
| Input Volume | 0% to 400% |
| Input To Test | The input that Mic Level and Test Microphone use |
| Input Buffer Size | Smaller means less delay, but can crackle. 0 uses the driver's own setting. Only for a separate Input Device |

**Test Microphone** records you for 4 seconds and plays it back. The **Open Driver Panel** buttons open the driver's own settings, sometimes behind the game: press Alt+Tab.

## If something is wrong

**Status** says what is in use and what went wrong, with details in the box under the list.

- **No sound:** check First Output Channel, and close other programs that use the driver.
- **Crackling:** use a larger buffer. Many drivers only follow the size set in their own panel.
- **Sound too slow or too fast:** the driver is locked to another sample rate. Status says which one to choose.
- **No microphone after changing Input Device:** choose it again in the game's microphone settings.
- **ASIO doesn't turn on while the game runs:** restart the game.

[Report a problem on GitHub](https://github.com/fklingler/StageTourASIO/issues), with your `BepInEx/LogOutput.log`.

## About

Tested on one Windows PC with a Behringer FLOW 8 and Voicemeeter. Reports about other interfaces are welcome.

Built with AI: the code and documentation were written by Claude (Anthropic), directed and tested in the game by a person.

[Source code](https://github.com/fklingler/StageTourASIO), MIT license.

ASIO is a trademark of Steinberg Media Technologies GmbH.

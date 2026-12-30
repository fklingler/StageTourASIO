using System;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Preloader.Core.Patching;

namespace StageTourAsio;

/// <summary>
/// A preloader patcher rather than a plugin: plugins load at the first scene change, which can be
/// after the game has started FMOD. Patchers run before any game code.
/// </summary>
[PatcherPluginInfo(Settings.Guid, "Stage Tour ASIO", Settings.Version)]
public sealed class Patcher : BasePatcher
{
    public override void Initialize()
    {
        try
        {
            if (AppDomain.CurrentDomain.GetData(Settings.OutputSlot) != null)
            {
                Log.LogError("This mod is installed twice; this copy does nothing. Remove one of them");
                return;
            }
            var settings = new Settings(Config);
            AppDomain.CurrentDomain.SetData(Settings.OutputSlot, settings.OutputDevice.Value);
            AppDomain.CurrentDomain.SetData(Settings.InputSlot, settings.InputDevice.Value);
            if (!OperatingSystem.IsWindows()) { Log.LogWarning("ASIO only exists on Windows, so this mod does nothing here"); return; }

            string path = Path.Combine(Paths.GameDataPath, "Plugins", "x86_64", "fmodstudio.dll");
            if (!File.Exists(path)) { Log.LogError($"FMOD not found at {path}"); return; }
            var switcher = new AsioSwitcher(Log, Config, settings);
            Install(Fmod.LoadLibrary(path), switcher, Log);
            AppDomain.CurrentDomain.SetData(Settings.CommandSlot, (Action<string, string, Action<string, string>>)switcher.Command);
            Log.LogInfo("Ready, waiting for the game to start FMOD");
        }
        catch (Exception e) { Log.LogError($"ASIO support not installed: {e}"); }
    }

    private static unsafe void Install(IntPtr lib, AsioSwitcher s, ManualLogSource log)
    {
        var hook = new ExportHook(lib);
        s.OriginalSetOutput = hook.Add<SetIntFn>("FMOD5_System_SetOutput", s.SetOutput);
        s.OriginalSetDriver = hook.Add<SetIntFn>("FMOD5_System_SetDriver", s.SetDriver);
        s.OriginalRecordStart = hook.Add<RecordStartFn>("FMOD5_System_RecordStart", s.RecordStart);
        s.OriginalRecordStop = hook.Add<RecordStopFn>("FMOD5_System_RecordStop", s.RecordStop);
        s.OriginalRecordCount = hook.Add<RecordCountFn>("FMOD5_System_GetRecordNumDrivers", s.RecordCount);
        s.OriginalRecordInfo = hook.Add<RecordInfoFn>("FMOD5_System_GetRecordDriverInfo", s.RecordInfo);
        s.OriginalRecordPosition = hook.Add<RecordQueryFn>("FMOD5_System_GetRecordPosition", s.RecordPosition);
        s.OriginalIsRecording = hook.Add<RecordQueryFn>("FMOD5_System_IsRecording", s.IsRecording);
        s.OriginalSoundRelease = hook.Add<HandleFn>("FMOD5_Sound_Release", s.SoundRelease);
        s.OriginalStudioRelease = hook.Add<HandleFn>("FMOD_Studio_System_Release", s.StudioRelease);
        try { s.OriginalStudioUpdate = hook.Add<HandleFn>("FMOD_Studio_System_Update", s.StudioUpdate); }
        catch (EntryPointNotFoundException) { log.LogWarning("Drivers won't be reconnected automatically: unknown FMOD version"); }
        s.OriginalInitialize = hook.Add<InitializeFn>("FMOD_Studio_System_Initialize", s.Initialize);
        hook.Apply();
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace StageTourAsio;

/// <summary>
/// The optional API of the Mod Settings mod (buttons and extra rows), called by reflection: no
/// reference to its DLL is needed, and nothing breaks without it.
/// </summary>
internal sealed class ModSettingsPage
{
    public const string Guid = "community.stagetour.modsettings";

    private readonly Type _api;
    private readonly object _builder;
    private readonly ManualLogSource _log;
    private readonly Dictionary<string, (object Item, FieldInfo Field, string Original)> _rows = new();

    private ModSettingsPage(Type api, object builder, ManualLogSource log) { _api = api; _builder = builder; _log = log; }

    /// <summary>This mod's page, or null without a compatible Mod Settings.</summary>
    public static ModSettingsPage Find(string modGuid, ManualLogSource log)
    {
        try
        {
            Type api = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("ModSettings.ModSettingsApi")).FirstOrDefault(t => t != null);
            if (api == null) { log.LogInfo("Mod Settings is not installed: edit the config file instead"); return null; }
            return new ModSettingsPage(api, api.GetMethod("RegisterPage").Invoke(null, new object[] { modGuid, null }), log);
        }
        catch (Exception e) { log.LogWarning($"Mod Settings has changed, no buttons: {e.Message}"); return null; }
    }

    public void AddButton(string category, string name, Action onPress, string description, int order) =>
        Call("AddButton", category, name, onPress, description, order);

    public void AddEntry(ConfigEntryBase entry) => Call("AddEntry", entry);

    public void OnToggled(Action<bool> handler)
    {
        try { _api.GetEvent("ScreenToggled").AddEventHandler(null, handler); }
        catch (Exception e) { _log.LogWarning($"Mod Settings has changed, use Apply Changes: {e.Message}"); }
    }

    /// <summary>Replaces what the box under the list says about a row; null puts its own description back.</summary>
    public void Describe(string row, string text)
    {
        if (_rows.TryGetValue(row, out var r)) r.Field.SetValue(r.Item, text ?? r.Original);
    }

    private void Call(string method, params object[] args)
    {
        try
        {
            MethodInfo m = _builder.GetType().GetMethod(method);
            // Parameters after ours keep their default values.
            object[] all = args.Concat(m.GetParameters().Skip(args.Length).Select(p => p.DefaultValue is { } d && p.ParameterType.IsEnum ? Enum.ToObject(p.ParameterType, d) : p.DefaultValue)).ToArray();
            m.Invoke(_builder, all);

            // The row it just made: its description is what the box shows, read every frame.
            if (_builder.GetType().GetField("Extra", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(_builder) is not IList { Count: > 0 } rows) return;
            object row = rows[^1];
            FieldInfo description = row.GetType().GetField("Description");
            string name = args[0] is ConfigEntryBase entry ? entry.Definition.Key : (string)args[1];
            if (description?.GetValue(row) is string original) _rows[name] = (row, description, original);
        }
        catch (Exception e) { _log.LogWarning($"Mod Settings, {method}: {e.InnerException?.Message ?? e.Message}"); }
    }
}

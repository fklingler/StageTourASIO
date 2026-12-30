// Completes Mod Settings' own Api.cs and Catalog.cs, so that the tests see the real page without the game.
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace UnityEngine.InputSystem { public enum Key { None, F5 } }

namespace ModSettings
{
    internal static class Plugin
    {
        public const string Guid = "community.stagetour.modsettings";
        public static readonly ManualLogSource Logger = BepInEx.Logging.Logger.CreateLogSource("ModSettings");
        public static ConfigEntry<bool> ShowAdvanced = null, ShowExamples = null;
    }

    internal static class Examples { public static void AddTo(ModPage page) { } }

    public static class TestPage
    {
        public static ModPage Build(ConfigFile config)
        {
            var page = new ModPage { Guid = "community.stagetour.asio", Name = "ASIO", Config = config };
            foreach (var entry in config)
                if (Catalog.FromEntry(entry.Value) is { } item) page.Items.Add(item);
            Registry.AddTo(page);
            var sorted = page.Items.OrderByDescending(i => i.Order).ToList();
            page.Items.Clear();
            page.Items.AddRange(sorted);
            return page;
        }

        public static void Toggle(bool open) => ModSettingsApi.RaiseScreenToggled(open);
    }
}

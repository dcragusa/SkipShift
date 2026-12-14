using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace SkipShift
{
    public class PluginConfig
    {
        public ConfigEntry<double> SickDayPenaltyAmount { get; }
        public ConfigEntry<bool> EnableVoicelines { get; }
        public ConfigEntry<bool> SimpleRefresh { get; }

        public PluginConfig(ConfigFile config)
        {
            SickDayPenaltyAmount = config.Bind(
                "General",
                "SickDayPenaltyAmount",
                100000.0,
                "Flat credit fee charged on top of regular daily Hab/equipment/interest expenses when skipping a shift.");

            EnableVoicelines = config.Bind(
                "General",
                "EnableVoicelines",
                true,
                "Play a custom LYNX Concierge scolding voiceline when waking up after skipping a shift.");

            SimpleRefresh = config.Bind(
                "General",
                "SimpleRefresh",
                false,
                "If true, hides fee text on the button and immediately refreshes the Job Board upon confirmation without ending the shift or charging any fees.");
        }
    }

    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "dcragusa.skipshift";
        public const string PluginName = "SkipShift";
        public const string PluginVersion = "1.0.0";

        internal const string SickDayHeading = "Unauthorized Sick Day";
        internal const float DefaultVoiceVolume = 1.0f;

        internal static ManualLogSource Log { get; private set; }
        internal static PluginConfig ConfigSettings { get; private set; }

        private Harmony _harmony;

        private void Awake()
        {
            Log = Logger;
            ConfigSettings = new PluginConfig(Config);

            gameObject.AddComponent<SkipShiftManager>();
            _harmony = Harmony.CreateAndPatchAll(typeof(Plugin).Assembly, PluginGuid);

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded. Fee: ${ConfigSettings.SickDayPenaltyAmount.Value:N0} ({SickDayHeading})");
        }

        private void OnDestroy()
        {
            SickDayVoicePlayer.Stop();
            _harmony?.UnpatchSelf();
        }
    }
}

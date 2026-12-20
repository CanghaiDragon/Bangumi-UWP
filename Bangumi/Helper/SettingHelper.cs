using System.Runtime.CompilerServices;
using Windows.Storage;

namespace Bangumi.Helper
{
    internal static class SettingHelper
    {
        private static readonly ApplicationDataContainer LocalSettings = ApplicationData.Current.LocalSettings;
        public static event System.EventHandler BangumiNetworkModeChanged;
        public static event System.EventHandler EpisodeDetailsChanged;

        private static void SetEpisodeDetail(bool value, string key)
        {
            if (Get(key) == value) return;
            Set(value, key);
            EpisodeDetailsChanged?.Invoke(null, System.EventArgs.Empty);
        }

        public static bool EpisodeShowInfo { get => Get(); set => SetEpisodeDetail(value, nameof(EpisodeShowInfo)); }
        public static bool EpisodeShowSummary { get => Get(); set => SetEpisodeDetail(value, nameof(EpisodeShowSummary)); }
        public static bool EpisodeShowCharacters { get => Get(); set => SetEpisodeDetail(value, nameof(EpisodeShowCharacters)); }
        public static bool EpisodeShowRelations { get => Get(); set => SetEpisodeDetail(value, nameof(EpisodeShowRelations)); }


        private static bool Get([CallerMemberName]string key = null)
        {
            return LocalSettings.Values[key] as bool? == true;
        }

        private static void Set(bool value, [CallerMemberName]string key = null)
        {
            LocalSettings.Values[key] = value;
        }

        public static bool EpsBatch
        {
            set => Set(value);
            get => Get();
        }

        public static bool DynamicTilesEnabled
        {
            get => Get();
            set => Set(value);
        }

        public static bool UseAcrylicBackground
        {
            get => Get();
            set => Set(value);
        }

        public static bool SubjectComplete
        {
            set => Set(value);
            get => Get();
        }

        public static bool OrderByAirTime
        {
            set => Set(value);
            get => Get();
        }

        public static bool UseModernControls
        {
            set => Set(value);
            get => Get();
        }

        // Values match the settings selector: Legacy, Modern, Classic.
        public static int ControlsStyle
        {
            get
            {
                if (LocalSettings.Values[nameof(ControlsStyle)] is int value && value >= 0 && value <= 2)
                    return value;
                if (LocalSettings.Values[nameof(UseModernControls)] is bool legacyModernSetting)
                    return legacyModernSetting ? 1 : 0;
                return 1;
            }
            set => LocalSettings.Values[nameof(ControlsStyle)] = value >= 0 && value <= 2 ? value : 0;
        }

        public static bool UseEchForBangumiNetwork
        {
            set
            {
                Set(value, "UseEchForCalendar");
                BangumiNetworkModeChanged?.Invoke(null, System.EventArgs.Empty);
            }
            get => Get("UseEchForCalendar");
        }

        public static bool UseBangumiData
        {
            set => Set(value);
            get => Get();
        }

        public static bool UseBangumiDataAirSites
        {
            set => Set(value);
            get => UseBangumiData && Get();
        }

        public static bool UseBiliApp
        {
            set => Set(value);
            get => UseBangumiDataAirSites && Get();
        }

        public static bool UseBangumiDataAirTime
        {
            set => Set(value);
            get => UseBangumiData && Get();
        }

        public static bool EnableBangumiAirToast
        {
            set => Set(value);
            get => UseBangumiDataAirTime && Get();
        }

        public static bool UseActionCenterMode
        {
            set => Set(value);
            get => EnableBangumiAirToast && Get();
        }

    }
}

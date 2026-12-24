using Bangumi.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace Bangumi.Views
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class SettingsPage : Page
    {
        public SettingViewModel ViewModel { get; } = new SettingViewModel();
        private bool _controlsStyleInitialized;

        public SettingsPage()
        {
            InitializeComponent();
            ControlsStyleSelector.SelectedIndex = Bangumi.Helper.SettingHelper.ControlsStyle;
            AcrylicBackgroundToggle.IsOn = Bangumi.Helper.SettingHelper.UseAcrylicBackground;
            _controlsStyleInitialized = true;
            Loaded += SettingsPage_Loaded;
            Unloaded += SettingsPage_Unloaded;
        }

        private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
        {
            Bangumi.Helper.SettingHelper.BangumiNetworkModeChanged -= NetworkModeChanged;
            Bangumi.Helper.SettingHelper.BangumiNetworkModeChanged += NetworkModeChanged;
            ViewModel.RefreshNetworkMode();
        }

        private void SettingsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            Bangumi.Helper.SettingHelper.BangumiNetworkModeChanged -= NetworkModeChanged;
        }

        private void NetworkModeChanged(object sender, System.EventArgs e)
        {
            if (Dispatcher.HasThreadAccess) ViewModel.RefreshNetworkMode();
            else _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => ViewModel.RefreshNetworkMode());
        }

        private void ControlsStyleSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_controlsStyleInitialized && ControlsStyleSelector.SelectedIndex >= 0)
            {
                Bangumi.Helper.SettingHelper.ControlsStyle = ControlsStyleSelector.SelectedIndex;
            }
        }

        private async void ShowNsfwSubject_Toggled(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleSwitch toggle && ViewModel.IsNsfwPreferenceControlEnabled)
                await ViewModel.SaveShowNsfwSubjectAsync(toggle.IsOn);
        }

        private async void DynamicTiles_Toggled(object sender, RoutedEventArgs e)
        {
            if (_controlsStyleInitialized && sender is ToggleSwitch toggle && ViewModel.CanChangeDynamicTiles)
                await ViewModel.SetDynamicTilesEnabledAsync(toggle.IsOn);
        }

        private void AcrylicBackgroundToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_controlsStyleInitialized) return;
            Bangumi.Helper.SettingHelper.UseAcrylicBackground = AcrylicBackgroundToggle.IsOn;
            (Application.Current as App)?.ApplyAcrylicBackground();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (MainPage.RootPage?.IsRightContentFrame(Frame) != true)
                MainPage.RootPage?.SelectPlaceholderItem("设置");
        }

    }
}

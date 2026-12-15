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
            _controlsStyleInitialized = true;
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
            {
                await ViewModel.SaveShowNsfwSubjectAsync(toggle.IsOn);
            }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (MainPage.RootPage?.IsRightContentFrame(Frame) != true)
                MainPage.RootPage?.SelectPlaceholderItem("设置");
        }

    }
}

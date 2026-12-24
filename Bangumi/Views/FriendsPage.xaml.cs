using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Controls;
using Bangumi.Helper;
using Bangumi.ViewModels;
using System;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed partial class FriendsPage : Page, IPageStatus
    {
        public FriendsViewModel ViewModel { get; } = new FriendsViewModel();
        private bool _loaded;
        private string _userName;
        public bool IsLoading => ViewModel.IsLoading;

        public FriendsPage()
        {
            InitializeComponent();
            if ((Application.Current as App)?.UseModernControls == true)
            {
                FriendsGrid.ItemContainerStyle = (Style)Application.Current.Resources["ModernGridItemStyle"];
            }
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            var userName = e.Parameter as string;
            if (!string.Equals(_userName, userName, StringComparison.OrdinalIgnoreCase))
            {
                _userName = userName;
                _loaded = false;
                ViewModel.ResetForUser(userName);
            }
            base.OnNavigatedTo(e);
            if (IsLoaded) await LoadPageAsync();
        }

        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            await LoadPageAsync();
        }

        private async Task LoadPageAsync()
        {
            if (!BangumiApi.BgmOAuth.IsLogin)
            {
                await MainPage.RootPage.ShowLoginDialogAsync();
                return;
            }
            if (_loaded) return;
            _loaded = true;
            try
            {
                await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(FriendsPage), () => ViewModel.LoadAsync(_userName));
            }
            catch (Exception ex)
            {
                NotificationHelper.Notify("好友列表加载失败。", NotifyType.Error);
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Friends.Page] NOTIFICATION type={ex.GetType().Name}");
            }
            MainPage.RootPage.PageStatusChanged();
        }

        public async Task Refresh()
        {
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(FriendsPage), () => ViewModel.LoadAsync(_userName));
            MainPage.RootPage.PageStatusChanged();
        }

        private void FriendsGridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is UserFriend friend && !string.IsNullOrWhiteSpace(friend.UserId))
                Frame.Navigate(typeof(TimeMachinePage), friend.UserId, new DrillInNavigationTransitionInfo());
        }
    }
}

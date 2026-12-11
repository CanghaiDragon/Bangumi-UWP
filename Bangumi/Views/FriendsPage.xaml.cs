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

namespace Bangumi.Views
{
    public sealed partial class FriendsPage : Page, IPageStatus
    {
        public FriendsViewModel ViewModel { get; } = new FriendsViewModel();
        private bool _loaded;
        public bool IsLoading => ViewModel.IsLoading;

        public FriendsPage()
        {
            InitializeComponent();
        }

        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            if (!BangumiApi.BgmOAuth.IsLogin)
            {
                MainPage.RootPage.NavigateToPage(typeof(LoginTransportProbePage), null, new DrillInNavigationTransitionInfo());
                return;
            }
            if (_loaded) return;
            _loaded = true;
            try
            {
                await ViewModel.LoadAsync();
            }
            catch (Exception ex)
            {
                NotificationHelper.Notify("好友列表加载失败。", NotifyType.Error);
                System.Diagnostics.Debug.WriteLine($"[Friends.Page] NOTIFICATION type={ex.GetType().Name}");
            }
            MainPage.RootPage.PageStatusChanged();
        }

        public async Task Refresh()
        {
            await ViewModel.LoadAsync();
            MainPage.RootPage.PageStatusChanged();
        }

        private void FriendsGridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is UserFriend friend && !string.IsNullOrWhiteSpace(friend.UserId))
                Frame.Navigate(typeof(TimeMachinePage), friend.UserId, new DrillInNavigationTransitionInfo());
        }
    }
}

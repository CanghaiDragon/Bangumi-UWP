using Bangumi.Api;
using Bangumi.Controls;
using Bangumi.Helper;
using Bangumi.ViewModels;
using Bangumi.Api.Models;
using System;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed partial class MyBlogsPage : Page, IPageStatus
    {
        public MyBlogsViewModel ViewModel { get; } = new MyBlogsViewModel();
        private bool _loaded;
        private string _userName;
        public bool IsLoading => ViewModel.IsLoading;

        public MyBlogsPage() => InitializeComponent();

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            var user = e.Parameter as User;
            var userName = user?.UserName ?? e.Parameter as string;
            var nickName = user?.NickName;
            var userChanged = !string.Equals(_userName, userName, StringComparison.OrdinalIgnoreCase);
            _userName = userName;
            ViewModel.SetUser(userName, nickName);
            if (!userChanged) return;
            _loaded = false;
            if (!string.IsNullOrWhiteSpace(_userName))
            {
                _loaded = true;
                await LoadAsync(false);
            }
        }

        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_userName))
            {
                NotificationHelper.Notify("未提供要查看日志的用户名。", NotifyType.Error);
                return;
            }
            if (_loaded) return;
            _loaded = true;
            await LoadAsync(false);
        }

        private async Task LoadAsync(bool refresh)
        {
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(MyBlogsPage), async () =>
            {
                try { await ViewModel.LoadAsync(refresh); }
                catch (Exception ex)
                {
                    NotificationHelper.Notify("日志列表加载失败。", NotifyType.Error);
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[MyBlogs.Page] LOAD_FAILED type={ex.GetType().Name}");
                }
            });
            MainPage.RootPage?.PageStatusChanged();
        }

        private async void LoadMoreButton_Click(object sender, RoutedEventArgs e) => await LoadAsync(false);

        private void BlogCard_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is UserBlogEntry blog)
                MainPage.RootPage?.NavigateToSidePage(typeof(BlogDetailPage), blog.Id, preserveBackStack: true);
        }

        public async Task Refresh() => await LoadAsync(true);
    }
}

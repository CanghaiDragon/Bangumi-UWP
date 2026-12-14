using Bangumi.Api;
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
    public sealed partial class TimeMachinePage : Page, IPageStatus
    {
        public TimeMachineViewModel ViewModel { get; } = new TimeMachineViewModel();
        private bool _initialized;
        private string _requestedUserId;
        public bool IsLoading => ViewModel.IsLoading;

        public TimeMachinePage()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            var requestedUserId = e.Parameter as string;
            if (!string.Equals(_requestedUserId, requestedUserId, StringComparison.Ordinal))
            {
                _requestedUserId = requestedUserId;
                _initialized = false;
                ViewModel.ResetForNewUser();
            }
            base.OnNavigatedTo(e);
            if (IsLoaded)
                await InitializePageAsync();
        }

        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            await InitializePageAsync();
        }

        private async Task InitializePageAsync()
        {
            if (!BangumiApi.BgmOAuth.IsLogin)
            {
                await MainPage.RootPage.ShowLoginDialogAsync();
                return;
            }
            if (_initialized) return;
            _initialized = true;
            var requestedUserId = _requestedUserId;
            await ViewModel.InitializeAsync(_requestedUserId);
            if (!string.Equals(requestedUserId, _requestedUserId, StringComparison.Ordinal)) return;
            LoadIntroductionMarkup();
            MainPage.RootPage.PageStatusChanged();
        }

        public async Task Refresh()
        {
            await ViewModel.InitializeAsync(_requestedUserId);
            LoadIntroductionMarkup();
            MainPage.RootPage.PageStatusChanged();
        }

        private void LoadIntroductionMarkup()
        {
            // Only the fixed local document script is enabled for tappable spoiler text.
            IntroductionWebView.Settings.IsJavaScriptEnabled = true;
            IntroductionWebView.Height = Math.Max(220, Math.Min(1800, ViewModel.Introduction.Length * 0.38));
            IntroductionWebView.NavigateToString(ViewModel.IntroductionDocument);
        }

        private void IntroductionWebView_NavigationStarting(WebView sender, WebViewNavigationStartingEventArgs args)
        {
            if (args.Uri != null && !string.Equals(args.Uri.Scheme, "about", System.StringComparison.OrdinalIgnoreCase))
                args.Cancel = true;
        }

        private void CollectionsButton_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.User != null)
                Frame.Navigate(typeof(UserCollectionPage), ViewModel.User, new DrillInNavigationTransitionInfo());
        }

        private void BlogsButton_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.User != null)
                Frame.Navigate(typeof(MyBlogsPage), ViewModel.User, new DrillInNavigationTransitionInfo());
        }

        private void TimelineButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(ViewModel.User?.UserName)) return;
            try
            {
                Bangumi.Api.Common.DebugOutput.WriteLine("[Timeline.User.UI] NAVIGATE_START");
                MainPage.RootPage?.NavigateToSidePage(typeof(UserTimelinePage), ViewModel.User.UserName,
                    preserveBackStack: MainPage.RootPage.IsRightContentFrame(Frame));
                Bangumi.Api.Common.DebugOutput.WriteLine("[Timeline.User.UI] NAVIGATE_RETURNED");
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.User.UI] NAVIGATE_FAILED type={ex.GetType().Name} hresult=0x{ex.HResult:X8}");
                NotificationHelper.Notify("无法打开时间胶囊，请稍后重试。", Bangumi.Controls.NotifyType.Error);
            }
        }

        private void FriendsButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(ViewModel.User?.UserName))
                Frame.Navigate(typeof(FriendsPage), ViewModel.User.UserName, new DrillInNavigationTransitionInfo());
        }

    }
}

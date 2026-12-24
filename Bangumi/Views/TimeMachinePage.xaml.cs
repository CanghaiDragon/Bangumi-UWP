using Bangumi.Api;
using Bangumi.Helper;
using Bangumi.Networking;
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
        private Bangumi.Controls.PageShareBar PageShare;
        public TimeMachineViewModel ViewModel { get; } = new TimeMachineViewModel();
        private bool _initialized;
        private string _requestedUserId;
        private int _relationshipGeneration;
        private bool _addingFriend;
        public bool IsLoading => ViewModel.IsLoading;

        public TimeMachinePage()
        {
            InitializeComponent();
            PageShare = new Bangumi.Controls.PageShareBar(PageShareCommandBar);
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            var requestedUserId = e.Parameter as string;
            if (!string.Equals(_requestedUserId, requestedUserId, StringComparison.Ordinal))
            {
                _requestedUserId = requestedUserId;
                _initialized = false;
                _relationshipGeneration++;
                RelationshipText.Text = string.Empty;
                AddFriendButton.Visibility = Visibility.Collapsed;
                ViewModel.ResetForNewUser();
                PageShare.SetTarget(null, null, null, "用户");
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
            if (!BangumiApi.BgmOAuth.IsLogin && string.IsNullOrWhiteSpace(_requestedUserId))
            {
                await MainPage.RootPage.ShowLoginDialogAsync();
                return;
            }
            await PageLoadDeadline.RunAsync(nameof(TimeMachinePage), InitializePageCoreAsync);
        }

        private async Task InitializePageCoreAsync()
        {
            if (_initialized) return;
            _initialized = true;
            var requestedUserId = _requestedUserId;
            await ViewModel.InitializeAsync(_requestedUserId);
            if (!string.Equals(requestedUserId, _requestedUserId, StringComparison.Ordinal)) return;
            UpdateShareTarget();
            LoadIntroductionMarkup();
            await RefreshRelationshipAsync();
            MainPage.RootPage.PageStatusChanged();
        }

        public async Task Refresh()
        {
            await PageLoadDeadline.RunAsync(nameof(TimeMachinePage), RefreshCoreAsync);
        }

        private async Task RefreshCoreAsync()
        {
            var requestedUserId = _requestedUserId;
            await ViewModel.InitializeAsync(requestedUserId);
            if (!string.Equals(requestedUserId, _requestedUserId, StringComparison.Ordinal)) return;
            UpdateShareTarget();
            LoadIntroductionMarkup();
            await RefreshRelationshipAsync();
            MainPage.RootPage.PageStatusChanged();
        }

        private async Task RefreshRelationshipAsync()
        {
            var generation = ++_relationshipGeneration;
            var target = ViewModel.User;
            AddFriendButton.Visibility = Visibility.Collapsed;
            AddFriendButton.IsEnabled = true;
            if (!BangumiApi.BgmOAuth.IsLogin)
            {
                RelationshipText.Text = "登录后可查看好友关系";
                return;
            }
            if (target == null || target.Id <= 0)
            {
                RelationshipText.Text = "无法确定用户关系";
                return;
            }
            if (ViewModel.IsOwnProfile)
            {
                RelationshipText.Text = "这是我自己";
                return;
            }
            RelationshipText.Text = "正在查询用户关系…";
            try
            {
                await BangumiWebSession.Current.LoadAsync();
                if (!BangumiWebSession.Current.IsLoggedIn)
                    throw new InvalidOperationException("需要网站登录");
                var friends = await RadioNotificationService.GetCurrentFriendIdsAsync();
                if (generation != _relationshipGeneration || ViewModel.User?.Id != target.Id) return;
                if (friends.Contains(target.Id.ToString()) ||
                    (!string.IsNullOrWhiteSpace(target.UserName) && friends.Contains(target.UserName)))
                    RelationshipText.Text = "是我的好友";
                else
                {
                    RelationshipText.Text = "不是我的好友";
                    AddFriendButton.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                if (generation != _relationshipGeneration || ViewModel.User?.Id != target.Id) return;
                RelationshipText.Text = "用户关系暂不可用";
                Bangumi.Api.Common.DebugOutput.WriteLine("[TimeMachine.Relationship] LOAD_FAILED type=" + ex.GetType().Name);
            }
        }

        private async void AddFriendButton_Click(object sender, RoutedEventArgs e)
        {
            var target = ViewModel.User;
            if (_addingFriend || target == null || target.Id <= 0 || ViewModel.IsOwnProfile) return;
            var generation = _relationshipGeneration;
            _addingFriend = true;
            AddFriendButton.IsEnabled = false;
            try
            {
                var dialog = new ContentDialog
                {
                    Title = "添加好友",
                    Content = "确定向 " + (target.NickName ?? target.UserName) + " 发送好友申请吗？",
                    PrimaryButtonText = "发送",
                    CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Close
                };
                TimelineDialogStyle.Apply(dialog);
                if (await dialog.ShowAsync() != ContentDialogResult.Primary || generation != _relationshipGeneration || ViewModel.User?.Id != target.Id) return;
                var friends = await RadioNotificationService.GetCurrentFriendIdsAsync();
                if (generation != _relationshipGeneration || ViewModel.User?.Id != target.Id) return;
                if (friends.Contains(target.Id.ToString()) ||
                    (!string.IsNullOrWhiteSpace(target.UserName) && friends.Contains(target.UserName)))
                {
                    RelationshipText.Text = "是我的好友";
                    AddFriendButton.Visibility = Visibility.Collapsed;
                    return;
                }
                await RadioNotificationService.ConnectUserAsync(target.UserName);
                if (generation != _relationshipGeneration || ViewModel.User?.Id != target.Id) return;
                RelationshipText.Text = "已发送好友申请";
                AddFriendButton.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                if (generation == _relationshipGeneration && ViewModel.User?.Id == target.Id)
                    NotificationHelper.Notify("添加好友失败：" + ex.Message, Bangumi.Controls.NotifyType.Error);
            }
            finally
            {
                _addingFriend = false;
                if (generation == _relationshipGeneration) AddFriendButton.IsEnabled = true;
            }
        }

        private void UpdateShareTarget()
        {
            var username = ViewModel.User?.UserName;
            if (string.IsNullOrWhiteSpace(username))
            {
                PageShare.SetTarget(null, null, null, "用户");
                return;
            }
            PageShare.SetTarget("https://bgm.tv/user/" + Uri.EscapeDataString(username), username,
                ViewModel.UserTitle, "用户");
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

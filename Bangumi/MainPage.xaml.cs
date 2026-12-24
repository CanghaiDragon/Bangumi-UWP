using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Api.Services;
using Bangumi.Common;
using Bangumi.ContentDialogs;
using Bangumi.Data;
using Bangumi.Helper;
using Bangumi.Networking;
using Bangumi.Views;
using Microsoft.Toolkit.Uwp;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;

// https://go.microsoft.com/fwlink/?LinkId=402352&clcid=0x804 上介绍了“空白页”项模板

namespace Bangumi
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class MainPage : Page, INotifyPropertyChanged
    {
        #region INotifyPropertyChanged
        public event PropertyChangedEventHandler PropertyChanged;
        /// <summary>
        /// 属性变更通知
        /// </summary>
        /// <param name="propertyName">属性名</param>
        private void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        /// <summary>
        /// 检查属性值是否相同。
        /// 仅在不同时设置属性值。
        /// </summary>
        /// <typeparam name="T">属性类型。</typeparam>
        /// <param name="storage">可读写的属性。</param>
        /// <param name="value">属性值。</param>
        /// <param name="propertyName">属性名。可被支持 CallerMemberName 的编译器自动提供。</param>
        /// <returns>值改变则返回 true，未改变返回 false。</returns>
        private bool Set<T>(ref T storage, T value,
            [System.Runtime.CompilerServices.CallerMemberName] string propertyName = null)
        {
            if (Equals(storage, value))
            {
                return false;
            }

            storage = value;
            OnPropertyChanged(propertyName);
            return true;
        }
        #endregion

        public bool IsLoading
        {
            get => ActivePageStatus?.IsLoading ?? false;
        }

        private IPageStatus ActivePageStatus =>
            (HasRightContent ? RightContentFrame.Content : ContentFrame.Content) as IPageStatus;

        public void PageStatusChanged()
        {
            OnPropertyChanged(nameof(IsRefreshable));
            OnPropertyChanged(nameof(IsLoading));
            OnPropertyChanged(nameof(CanGoBack));
        }

        public bool IsOffline => NetworkHelper.IsOffline;

        private MenuFlyout AccountFlyout => (MenuFlyout)Resources["AccountFlyout"];

        private readonly DispatcherTimer _radioTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        private bool _radioChecking;
        private int _radioGeneration;
        private bool _canGoBack;
        private bool _useTwoPageLayout;
        public bool CanGoBack
        {
            get => _canGoBack;
            private set => Set(ref _canGoBack, value);
        }

        private bool CanGoBackWithinCurrentPage =>
            (ContentFrame.Content as CollectionPage)?.ViewModel.IsDetailView == true;

        private bool HasRightContent =>
            RightContentPane.Visibility == Visibility.Visible &&
            RightContentFrame.Visibility == Visibility.Visible &&
            RightContentFrame.Content != null;

        public bool IsRefreshable => ActivePageStatus != null;

        public static MainPage RootPage { get; private set; }
        public bool HasDialog = false;

        public MainPage()
        {
            this.InitializeComponent();
            if (Application.Current is App app && !app.UseModernControls)
            {
                var navigationStyle = (Style)Resources["ClassicTopNavigationItemStyle"];
                foreach (var menuItem in NavView.MenuItems)
                    if (menuItem is NavigationViewItem navigationItem) navigationItem.Style = navigationStyle;
                var actionStyle = (Style)Resources["ClassicTopActionStyle"];
                NetworkErrorButton.Style = actionStyle;
                RefreshButton.Style = actionStyle;
                SearchButton.Style = actionStyle;
                RadioButton.Style = actionStyle;
                LoginButton.Style = actionStyle;
                SettingButton.Style = actionStyle;
            }
            UpdateContentLayout(new Size(Window.Current.Bounds.Width, Window.Current.Bounds.Height));
#if DEBUG
            TitleBar.Text += " (Debug)";
#endif
            RootPage = this;
            // 设置窗口的最小大小
            ApplicationView.GetForCurrentView().SetPreferredMinSize(new Size(320, 200));
            // 标题栏后退按钮
            SystemNavigationManager.GetForCurrentView().BackRequested += (sender, e) =>
            {
                if (!e.Handled)
                {
                    e.Handled = TryGoBack();
                }
            };
            // 鼠标后退按钮
            Window.Current.CoreWindow.PointerPressed += (sender, args) =>
            {
                if (args.CurrentPoint.Properties.IsXButton1Pressed)
                {
                    args.Handled = TryGoBack();
                }
            };

            RefreshButton.Click += async (sender, e) =>
            {
                var activePage = ActivePageStatus;
                if (activePage != null)
                    await PageLoadDeadline.RunAsync(activePage.GetType().Name, activePage.Refresh);
            };
            _radioTimer.Tick += async (sender, e) => await RefreshRadioCountAsync();
            Unloaded += (sender, e) => _radioTimer.Stop();
            SearchButton.Click += (sender, e) => NavigateToSidePage(typeof(SearchPage));
            SettingButton.Click += (sender, e) => NavigateToSidePage(typeof(SettingsPage));

            var dispatcherQueue = DispatcherQueue.GetForCurrentThread();
            NetworkHelper.NetworkChanged += (sender, e) => dispatcherQueue.EnqueueAsync(() => OnPropertyChanged(nameof(IsOffline)));

            // 初始化 Api 对象
            BangumiApi.Init(
                Constants.ClientId,
                Constants.ClientSecret,
                Constants.RedirectUrl,
                ApplicationData.Current.LocalFolder.Path,
                ApplicationData.Current.LocalCacheFolder.Path,
                EncryptionHelper.EncryptionAsync,
                EncryptionHelper.DecryptionAsync,
                SendBangumiApiWithSelectedTransportAsync,
                () => SelectedNetworkTransport.IsEchEnabled,
                SendBangumiPublicPageWithSelectedTransportAsync,
                SendBangumiAuthenticatedPageWithSelectedTransportAsync);

            if (SettingHelper.UseBangumiData)
            {
                // 初始化 BangumiData 对象
                BangumiData.Init(Path.Combine(ApplicationData.Current.LocalFolder.Path, "bangumi-data"),
                                 SettingHelper.UseBiliApp,
                                 (message) => NotificationHelper.Notify(message),
                                 BangumiDataTransport.GetStringAsync);
            }

        }

        private void AdaptiveContentGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateContentLayout(e.NewSize);
        }

        private void UpdateContentLayout(Size availableSize)
        {
            var useTwoPageLayout = availableSize.Width >= availableSize.Height;
            _useTwoPageLayout = useTwoPageLayout;
            if (useTwoPageLayout)
            {
                LeftContentColumn.Width = new GridLength(4, GridUnitType.Star);
                RightContentColumn.Width = new GridLength(6, GridUnitType.Star);
                RightContentPane.Visibility = Visibility.Visible;
            }
            else
            {
                LeftContentColumn.Width = new GridLength(1, GridUnitType.Star);
                RightContentColumn.Width = new GridLength(0, GridUnitType.Pixel);
                RightContentPane.Visibility = Visibility.Collapsed;
            }

        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            _radioTimer.Start();
            ContentFrame.BackStack.Clear();
            UpdateBackButtonStatus();
        }

        private async void Page_Loading(FrameworkElement sender, object args)
        {
            await PageLoadDeadline.RunAsync(nameof(MainPage), async () =>
            {
                await BangumiWebSession.Current.LoadAsync();
                if (BangumiApi.BgmOAuth.IsLogin)
                {
                    NavigateToPage(typeof(ProgressPage), null, new SuppressNavigationTransitionInfo());
                }
                else
                {
                    NavigateToPage(typeof(CalendarPage), null, new SuppressNavigationTransitionInfo());
                }
                await UpdateAvatar();
                await RefreshRadioCountAsync();
            });
        }

        /// <summary>
        /// 页面向后导航
        /// </summary>
        /// <returns></returns>
        private bool TryGoBack()
        {
            // 有弹出框时不向后导航
            if (HasDialog)
            {
                return false;
            }
            // 处于登录页时不向后导航
            if (this.Frame.CurrentSourcePageType == typeof(LoginPage))
            {
                return false;
            }
            if (HasRightContent)
            {
                if (RightContentFrame.CanGoBack)
                    RightContentFrame.GoBack();
                else
                    ClearRightContent();
                return true;
            }
            if (CanGoBackWithinCurrentPage)
            {
                var collectionPage = (CollectionPage)ContentFrame.Content;
                if (!collectionPage.ReturnFromPageSelection()) collectionPage.ReturnToGroups();
                return true;
            }
            if (!ContentFrame.CanGoBack)
            {
                return false;
            }
            ContentFrame.GoBack();
            return true;
        }

        private void UpdateBackButtonStatus()
        {
            CanGoBack = (HasRightContent || ContentFrame.CanGoBack || CanGoBackWithinCurrentPage) && !(this.Frame.CurrentSourcePageType == typeof(LoginPage));
        }

        public void NavigateToDetailPage(object parameter)
        {
            if (_useTwoPageLayout && RightContentPane.Visibility == Visibility.Visible)
            {
                RightContentFrame.Visibility = Visibility.Visible;
                RightContentFrame.Navigate(typeof(DetailPage), parameter, new DrillInNavigationTransitionInfo());
                return;
            }

            NavigateToPage(typeof(DetailPage), parameter, new DrillInNavigationTransitionInfo());
        }

        public void NavigateToEpisodePage(object subjectId, Frame sourceFrame = null)
        {
            if (_useTwoPageLayout && RightContentPane.Visibility == Visibility.Visible)
            {
                if (!IsRightContentFrame(sourceFrame)) RightContentFrame.BackStack.Clear();
                RightContentFrame.Visibility = Visibility.Visible;
                RightContentFrame.Navigate(typeof(EpisodePage), subjectId, new DrillInNavigationTransitionInfo());
                return;
            }

            ContentFrame.Navigate(typeof(EpisodePage), subjectId, new DrillInNavigationTransitionInfo());
        }

        public void NavigateToSidePage(Type pageType, object parameter = null, bool preserveBackStack = false)
        {
            if (_useTwoPageLayout && RightContentPane.Visibility == Visibility.Visible)
            {
                RightContentFrame.Visibility = Visibility.Visible;
                RightContentFrame.Navigate(pageType, parameter, new DrillInNavigationTransitionInfo());
                if (!preserveBackStack)
                    RightContentFrame.BackStack.Clear();
                return;
            }

            ContentFrame.Navigate(pageType, parameter, new DrillInNavigationTransitionInfo());
        }

        public bool IsRightContentFrame(Frame frame) => ReferenceEquals(frame, RightContentFrame);

        private void ClearRightContent()
        {
            RightContentFrame.BackStack.Clear();
            RightContentFrame.Visibility = Visibility.Collapsed;
            RightContentWelcomeImage.Visibility = Visibility.Visible;
            UpdateBackButtonStatus();
        }

        private void RightContentFrame_Navigated(object sender, Windows.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            RightContentWelcomeImage.Visibility = Visibility.Collapsed;
            UpdateBackButtonStatus();
            PageStatusChanged();
        }

        private async void MyMonoMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (BangumiApi.BgmOAuth.IsLogin)
                NavigateToSidePage(typeof(MyMonoPage));
            else
                await ShowLoginDialogAsync();
        }

        private async void FriendsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (BangumiApi.BgmOAuth.IsLogin)
                NavigateToSidePage(typeof(FriendsPage));
            else
                await ShowLoginDialogAsync();
        }

        private async void TimeMachineMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (BangumiApi.BgmOAuth.IsLogin)
            {
                NavigateToSidePage(typeof(TimeMachinePage));
            }
            else
            {
                await ShowLoginDialogAsync();
            }
        }

        private async void MyBlogsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (BangumiApi.BgmOAuth.IsLogin)
            {
                try
                {
                    var user = await BangumiApi.BgmApi.User();
                    if (string.IsNullOrWhiteSpace(user?.UserName))
                    {
                        NotificationHelper.Notify("无法读取当前账号用户名。", Bangumi.Controls.NotifyType.Error);
                        return;
                    }
                    NavigateToSidePage(typeof(MyBlogsPage), user);
                }
                catch (Exception ex)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[MyBlogs.Navigation] USER_LOAD_FAILED type={ex.GetType().Name}");
                    NotificationHelper.Notify("无法打开我的日志。", Bangumi.Controls.NotifyType.Error);
                }
            }
            else
                await ShowLoginDialogAsync();
        }

        private void LoginButton_Click(object sender, RoutedEventArgs e)
        {
            var isLoggedIn = BangumiApi.BgmOAuth.IsLogin;
            foreach (var item in AccountFlyout.Items)
            {
                if (item.Tag as string == "logged-in")
                    item.Visibility = isLoggedIn ? Visibility.Visible : Visibility.Collapsed;
                else if (item.Tag as string == "logged-out")
                    item.Visibility = isLoggedIn ? Visibility.Collapsed : Visibility.Visible;
            }
            AccountFlyout.ShowAt(LoginButton);
        }

        private async void LogoutMenuItem_Click(object sender, RoutedEventArgs e)
        {
            await BangumiWebSession.Current.LoadAsync();
            if (!BangumiApi.BgmOAuth.IsLogin && !BangumiWebSession.Current.IsLoggedIn) return;

            var dialog = new ContentDialog
            {
                Title = "退出登录",
                Content = "确定退出当前 Bangumi 账号吗？",
                PrimaryButtonText = "退出",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            Bangumi.Views.TimelineDialogStyle.Apply(dialog);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            try { await LiveTileHelper.DisableAsync(); }
            catch (Exception ex) { Bangumi.Api.Common.DebugOutput.WriteLine("[LiveTile] LOGOUT_CLEANUP_FAILED type=" + ex.GetType().Name); }
            if (BangumiApi.BgmOAuth.IsLogin) BangumiApi.BgmOAuth.DeleteUserFiles();
            ++_radioGeneration;
            await BangumiWebSession.Current.ClearAsync();
            RadioUnreadDot.Visibility = Visibility.Collapsed;
            ToolTipService.SetToolTip(RadioButton, "电波提醒");
            NavigateToPage(typeof(CalendarPage), null, new SuppressNavigationTransitionInfo());
            await UpdateAvatar();
        }

        private async void TransportProbeMenuItem_Click(object sender, RoutedEventArgs e)
        {
            await ShowLoginDialogAsync();
        }

        internal async Task ShowLoginDialogAsync()
        {
            await new LoginDialog().ShowAsync();
        }

        private async Task UpdateAvatar()
        {
            await PageLoadDeadline.RunAsync(nameof(MainPage), UpdateAvatarCoreAsync);
        }

        private async Task UpdateAvatarCoreAsync()
        {
            AvaterImage.ImageSource = null;
            BitmapImage img;
            if (BangumiApi.BgmOAuth.IsLogin && !NetworkHelper.IsOffline)
            {
                try
                {
                    var user = await BangumiApi.BgmApi.User();
                    ToolTipService.SetToolTip(LoginButton, $"{user.NickName}({user.UserName}@{user.Id})");
                    img = await NetworkImageLoader.LoadBitmapAsync(new Uri(user.Avatar.Small));
                }
                catch (Exception)
                {
                    ToolTipService.SetToolTip(LoginButton, null);
                    img = new BitmapImage(new Uri(Constants.NoAvatarImgUri));
                }
            }
            else
            {
                ToolTipService.SetToolTip(LoginButton, null);
                img = new BitmapImage(new Uri(Constants.NoAvatarImgUri));
            }
            AvaterImage.ImageSource = img;
        }

        internal async Task OnIntegratedLoginCompletedAsync()
        {
            await PageLoadDeadline.RunAsync(nameof(MainPage), async () =>
            {
                if (Frame != null && Frame.CurrentSourcePageType != typeof(MainPage))
                {
                    Frame.Navigate(typeof(MainPage), null, new SuppressNavigationTransitionInfo());
                    return;
                }
                NavigateToPage(typeof(ProgressPage), null, new SuppressNavigationTransitionInfo());
                ++_radioGeneration;
                await UpdateAvatar();
                await RefreshRadioCountAsync();
            });
        }

        private async void RadioButton_Click(object sender, RoutedEventArgs e)
        {
            await PageLoadDeadline.RunAsync(nameof(MainPage), BangumiWebSession.Current.LoadAsync);
            if (!BangumiWebSession.Current.IsLoggedIn)
            {
                await ShowLoginDialogAsync();
                await PageLoadDeadline.RunAsync(nameof(MainPage), BangumiWebSession.Current.LoadAsync);
                if (!BangumiWebSession.Current.IsLoggedIn) return;
            }
            NavigateToSidePage(typeof(RadioNotificationsPage));
        }

        internal async Task RefreshRadioCountAsync()
        {
            await PageLoadDeadline.RunAsync(nameof(MainPage), RefreshRadioCountCoreAsync);
        }

        private async Task RefreshRadioCountCoreAsync()
        {
            if (_radioChecking) return;
            _radioChecking = true;
            var generation = _radioGeneration;
            try
            {
                await BangumiWebSession.Current.LoadAsync();
                if (!BangumiWebSession.Current.IsLoggedIn)
                {
                    RadioUnreadDot.Visibility = Visibility.Collapsed;
                    return;
                }
                var meta = await RadioNotificationService.GetMetaAsync();
                if (generation == _radioGeneration)
                {
                    RadioUnreadDot.Visibility = meta.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                    ToolTipService.SetToolTip(RadioButton, meta.Count > 0 ? $"电波提醒（{meta.Count} 条未读）" : "电波提醒");
                }
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine("[Radio] COUNT_FAILED type=" + ex.GetType().Name);
            }
            finally { _radioChecking = false; }
        }

        public void ResetFrameBackStack()
        {
            NavigateToPage(typeof(ProgressPage), null, null);
            ContentFrame.BackStack.Clear();
        }

        public void NavigateToPage(Type type, object parameter, NavigationTransitionInfo transitionInfo)
        {
            if (type == null || ContentFrame.CurrentSourcePageType == type)
            {
                return;
            }
            ContentFrame.Navigate(type, parameter, transitionInfo);
        }

        public void SelectPlaceholderItem(string title)
        {
            PlaceholderItem.Content = title;
            PlaceholderItem.Visibility = Visibility.Visible;
            NavView.SelectedItem = PlaceholderItem;
        }

        private async Task HidePlaceholderItem()
        {
            await Task.Delay(500);
            if (!PlaceholderItem.IsSelected)
            {
                PlaceholderItem.Visibility = Visibility.Collapsed;
            }
        }

        private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
        {
            Type type = args.InvokedItemContainer.Tag switch
            {
                "progress" => typeof(ProgressPage),
                "collection" => typeof(CollectionPage),
                "calendar" => typeof(CalendarPage),
                _ => null
            };
            NavigateToPage(type, null, args.RecommendedNavigationTransitionInfo);
        }

        private async void ContentFrame_Navigated(object sender, Windows.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            UpdateBackButtonStatus();
            PageStatusChanged();
            if (e.SourcePageType == typeof(ProgressPage))
            {
                NavView.SelectedItem = NavView.MenuItems[0];
                await HidePlaceholderItem();
            }
            else if (e.SourcePageType == typeof(CollectionPage))
            {
                NavView.SelectedItem = NavView.MenuItems[1];
                await HidePlaceholderItem();
            }
            else if (e.SourcePageType == typeof(CalendarPage))
            {
                NavView.SelectedItem = NavView.MenuItems[2];
                await HidePlaceholderItem();
            }
            else
            {
                NavView.SelectedItem = PlaceholderItem;
            }
        }

        internal static async Task<ApiTransportResponse> SendBangumiApiWithSelectedTransportAsync(
            Uri uri, string method, IDictionary<string, string> headers, byte[] body)
        {
            var response = await SelectedNetworkTransport.SendAsync(new NetworkRequest
            {
                Uri = uri,
                Method = method,
                Headers = headers,
                Body = body,
                Timeout = TimeSpan.FromSeconds(25),
                Category = NetworkRequestCategory.Api
            });
            return new ApiTransportResponse
            {
                StatusCode = response.StatusCode,
                Headers = response.Headers,
                Body = response.Body
            };
        }
        internal static async Task<ApiTransportResponse> SendBangumiPublicPageWithSelectedTransportAsync(
            Uri uri, string method, IDictionary<string, string> headers, byte[] body)
        {
            var response = await SelectedNetworkTransport.SendAsync(new NetworkRequest
            {
                Uri = uri,
                Method = method,
                Headers = headers,
                Body = body,
                Timeout = TimeSpan.FromSeconds(25),
                Category = NetworkRequestCategory.Api
            });
            return new ApiTransportResponse
            {
                StatusCode = response.StatusCode,
                Headers = response.Headers,
                Body = response.Body
            };
        }

        internal static async Task<ApiTransportResponse> SendBangumiAuthenticatedPageWithSelectedTransportAsync(
            Uri uri, string method, IDictionary<string, string> headers, byte[] body)
        {
            if (uri == null || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(uri.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Website-session cookies can only be sent to https://bgm.tv.");
            }

            var session = BangumiWebSession.Current;
            await session.LoadAsync();
            if (!session.IsLoggedIn || string.IsNullOrWhiteSpace(session.Cookie))
                throw new InvalidOperationException("请先在账户菜单的“登录并授权”页完成登录。");

            var requestHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in headers ?? new Dictionary<string, string>())
                requestHeaders[header.Key] = header.Value;
            requestHeaders["Cookie"] = session.Cookie;
            requestHeaders["User-Agent"] = string.IsNullOrWhiteSpace(session.UserAgent) ? "Bangumi UWP" : session.UserAgent;

            var response = await SelectedNetworkTransport.SendAsync(new NetworkRequest
            {
                Uri = uri,
                Method = method,
                Headers = requestHeaders,
                Body = body,
                Timeout = TimeSpan.FromSeconds(25),
                Category = NetworkRequestCategory.Api
            });
            await session.UpdateFromResponseHeadersAsync(response.Headers);
            return new ApiTransportResponse
            {
                StatusCode = response.StatusCode,
                Headers = response.Headers,
                Body = response.Body
            };
        }
    }

}

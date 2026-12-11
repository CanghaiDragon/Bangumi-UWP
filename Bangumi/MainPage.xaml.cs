using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Api.Services;
using Bangumi.Common;
using Bangumi.Data;
using Bangumi.Helper;
using Bangumi.Networking;
using Bangumi.Views;
using Microsoft.Toolkit.Uwp;
using System;
using System.Collections.Generic;
using System.ComponentModel;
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
            get => (ContentFrame.Content as IPageStatus)?.IsLoading ?? false;
        }
        public void PageStatusChanged()
        {
            OnPropertyChanged(nameof(IsRefreshable));
            OnPropertyChanged(nameof(IsLoading));
            OnPropertyChanged(nameof(CanGoBack));
        }

        public bool IsOffline => NetworkHelper.IsOffline;

        private MenuFlyout AccountFlyout => (MenuFlyout)Resources["AccountFlyout"];

        private bool _canGoBack;
        public bool CanGoBack
        {
            get => _canGoBack;
            private set => Set(ref _canGoBack, value);
        }

        private bool CanGoBackWithinCurrentPage =>
            (ContentFrame.Content as CollectionPage)?.ViewModel.IsDetailView == true;

        public bool IsRefreshable => ContentFrame.Content is IPageStatus;

        public static MainPage RootPage { get; private set; }
        public bool HasDialog = false;

        public MainPage()
        {
            this.InitializeComponent();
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

            RefreshButton.Click += (sender, e) => (ContentFrame.Content as IPageStatus)?.Refresh();
            SearchButton.Click += (sender, e) => NavigateToPage(typeof(SearchPage), null, new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
            SettingButton.Click += (sender, e) => NavigateToPage(typeof(SettingsPage), null, new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });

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
                                 (message) => NotificationHelper.Notify(message));
            }

        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            ContentFrame.BackStack.Clear();
            UpdateBackButtonStatus();
        }

        private async void Page_Loading(FrameworkElement sender, object args)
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
            CanGoBack = (ContentFrame.CanGoBack || CanGoBackWithinCurrentPage) && !(this.Frame.CurrentSourcePageType == typeof(LoginPage));
        }

        /// <summary>
        /// 点击登录按钮，根据登录状态执行不同操作。
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void TimeMachineMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (BangumiApi.BgmOAuth.IsLogin)
            {
                NavigateToPage(typeof(TimeMachinePage), null, new DrillInNavigationTransitionInfo());
            }
            else
            {
                NavigateToPage(typeof(LoginTransportProbePage), null, new DrillInNavigationTransitionInfo());
            }
        }

        private void LoginButton_Click(object sender, RoutedEventArgs e)
        {
            var isLoggedIn = BangumiApi.BgmOAuth.IsLogin;
            AccountFlyout.Items[0].Visibility = isLoggedIn ? Visibility.Visible : Visibility.Collapsed;
            AccountFlyout.Items[1].Visibility = isLoggedIn ? Visibility.Visible : Visibility.Collapsed;
            AccountFlyout.Items[2].Visibility = isLoggedIn ? Visibility.Collapsed : Visibility.Visible;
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
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            if (BangumiApi.BgmOAuth.IsLogin) BangumiApi.BgmOAuth.DeleteUserFiles();
            await BangumiWebSession.Current.ClearAsync();
            NavigateToPage(typeof(CalendarPage), null, new SuppressNavigationTransitionInfo());
            await UpdateAvatar();
        }

        private void TransportProbeMenuItem_Click(object sender, RoutedEventArgs e)
        {
            NavigateToPage(typeof(LoginTransportProbePage), null, new DrillInNavigationTransitionInfo());
        }

        private async Task UpdateAvatar()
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
            if (Frame != null && Frame.CurrentSourcePageType != typeof(MainPage))
            {
                Frame.Navigate(typeof(MainPage), null, new SuppressNavigationTransitionInfo());
                return;
            }
            NavigateToPage(typeof(ProgressPage), null, new SuppressNavigationTransitionInfo());
            await UpdateAvatar();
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
                Timeout = TimeSpan.FromSeconds(30),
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
                Timeout = TimeSpan.FromSeconds(30),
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
                Timeout = TimeSpan.FromSeconds(30),
                Category = NetworkRequestCategory.Api
            });
            await session.UpdateFromResponseHeadersAsync(response.Headers);
            System.Diagnostics.Debug.WriteLine("[Bangumi.AuthenticatedHtml] host=bgm.tv path=" + uri.AbsolutePath +
                " mode=" + (SelectedNetworkTransport.IsEchEnabled ? "ECH" : "System") +
                " status=" + response.StatusCode + " body_bytes=" + (response.Body?.Length ?? 0));
            return new ApiTransportResponse
            {
                StatusCode = response.StatusCode,
                Headers = response.Headers,
                Body = response.Body
            };
        }
    }

}

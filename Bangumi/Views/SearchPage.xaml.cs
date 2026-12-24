using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Controls;
using Bangumi.Helper;
using Bangumi.ViewModels;
using System;
using System.Collections.ObjectModel;
using System.Timers;
using Windows.Devices.Input;
using Windows.System;
using Windows.System.Profile;
using Windows.UI.Input;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace Bangumi.Views
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class SearchPage : Page
    {
        public SearchViewModel ViewModel { get; } = new SearchViewModel(DispatcherQueue.GetForCurrentThread());
        private readonly Timer delayTimer;
        private readonly ObservableCollection<WebsiteSearchItem>[] _websiteResults =
            { new ObservableCollection<WebsiteSearchItem>() };
        private readonly int[] _websitePages = new int[1];
        private readonly int[] _websiteVersions = new int[1];
        private readonly bool[] _websiteLoading = new bool[1];
        private readonly string[] _websiteKeywords = new string[1];

        public SearchPage()
        {
            InitializeComponent();
            MonoSearchGrid.ItemsSource = _websiteResults[0];
            if ((Application.Current as App)?.UseModernControls == true)
            {
                var style = (Style)Application.Current.Resources["ModernGridItemStyle"];
                MonoSearchGrid.ItemContainerStyle = style;
            }
            delayTimer = new Timer(1000);
            delayTimer.Elapsed += async (sender, e) => await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(SearchPage), ViewModel.GetSearchSuggestions);
            delayTimer.AutoReset = false;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (MainPage.RootPage?.IsRightContentFrame(Frame) != true)
                MainPage.RootPage?.SelectPlaceholderItem("搜索");
        }

        private void GridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var selectedItem = (SubjectForSearch)e.ClickedItem;
            MainPage.RootPage?.NavigateToEpisodePage(selectedItem.Id, Frame);
        }

        private void AutoSuggestBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (AnalyticsInfo.VersionInfo.DeviceFamily != "Windows.Mobile")
            {
                if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                {
                    delayTimer.Stop();
                    delayTimer.Start();
                }
            }
        }

        private void AutoSuggestBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            ViewModel.ResetSearchStatus();
            if (args.ChosenSuggestion != null)
            {
                // User selected an item from the suggestion list, take an action on it here.
                ViewModel.SearchText = args.ChosenSuggestion.ToString();
                if (!ViewModel.CheckIfSearched())
                {
                    ViewModel.Suggestions.Clear();
                    Search();
                }
            }
            else
            {
                // Use args.QueryText to determine what to do.
                int.TryParse(args.QueryText, out var result);
                if (result > 0 && ViewModel.SelectedIndex < 6)
                {
                    MainPage.RootPage?.NavigateToEpisodePage(result, Frame);
                }
                if (!ViewModel.CheckIfSearched())
                {
                    ViewModel.Suggestions.Clear();
                    Search();
                }
            }
            // 使系统关闭虚拟键盘
            SearchBox.IsEnabled = false;
            SearchBox.IsEnabled = true;
        }

        private void TypePivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ViewModel.SelectedIndex >= 6)
            {
                delayTimer?.Stop();
                ViewModel.Suggestions.Clear();
            }
            if (!ViewModel.CheckIfSearched())
            {
                ViewModel.Suggestions.Clear();
                Search();
            }
        }

        /// <summary>
        /// 执行搜索操作。
        /// </summary>
        private void Search()
        {
            if (NetworkHelper.IsOffline)
            {
                NotificationHelper.Notify("无网络连接！", NotifyType.Warn);
                return;
            }
            if (string.IsNullOrEmpty(ViewModel.SearchText))
            {
                return;
            }
            if (ViewModel.SelectedIndex >= 6)
            {
                int index = ViewModel.SelectedIndex;
                ViewModel.PreSearch[index] = ViewModel.SearchText;
                _ = LoadWebsiteSearchAsync(index, true);
                return;
            }
            string type;
            ViewModel.PreSearch[ViewModel.SelectedIndex] = ViewModel.SearchText;
            switch (ViewModel.SelectedIndex)
            {
                case 0:
                    type = "";
                    ViewModel.SearchResultCollection = new SearchResultIncrementalLoadingCollection(ViewModel.SearchText, type, ViewModel.SelectedIndex, DispatcherQueue.GetForCurrentThread());
                    AllGridView.ItemsSource = ViewModel.SearchResultCollection;
                    break;
                case 1:
                    type = "2";
                    ViewModel.SearchResultCollection = new SearchResultIncrementalLoadingCollection(ViewModel.SearchText, type, ViewModel.SelectedIndex, DispatcherQueue.GetForCurrentThread());
                    AnimeGridView.ItemsSource = ViewModel.SearchResultCollection;
                    break;
                case 2:
                    type = "1";
                    ViewModel.SearchResultCollection = new SearchResultIncrementalLoadingCollection(ViewModel.SearchText, type, ViewModel.SelectedIndex, DispatcherQueue.GetForCurrentThread());
                    BookGridView.ItemsSource = ViewModel.SearchResultCollection;
                    break;
                case 3:
                    type = "3";
                    ViewModel.SearchResultCollection = new SearchResultIncrementalLoadingCollection(ViewModel.SearchText, type, ViewModel.SelectedIndex, DispatcherQueue.GetForCurrentThread());
                    MusicGridView.ItemsSource = ViewModel.SearchResultCollection;
                    break;
                case 4:
                    type = "4";
                    ViewModel.SearchResultCollection = new SearchResultIncrementalLoadingCollection(ViewModel.SearchText, type, ViewModel.SelectedIndex, DispatcherQueue.GetForCurrentThread());
                    GameGridView.ItemsSource = ViewModel.SearchResultCollection;
                    break;
                case 5:
                    type = "6";
                    ViewModel.SearchResultCollection = new SearchResultIncrementalLoadingCollection(ViewModel.SearchText, type, ViewModel.SelectedIndex, DispatcherQueue.GetForCurrentThread());
                    RealGridView.ItemsSource = ViewModel.SearchResultCollection;
                    break;
                default:
                    break;
            }
            ViewModel.SearchResultCollection.OnLoadMoreStarted += ViewModel.OnLoadMoreStarted;
            ViewModel.SearchResultCollection.OnLoadMoreCompleted += ViewModel.OnLoadMoreCompleted;
        }

        private async System.Threading.Tasks.Task LoadWebsiteSearchAsync(int index, bool refresh)
        {
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(SearchPage), () => LoadWebsiteSearchCoreAsync(index, refresh));
        }

        private async System.Threading.Tasks.Task LoadWebsiteSearchCoreAsync(int index, bool refresh)
        {
            int slot = index - 6;
            if (slot != 0) return;
            string keyword = refresh ? ViewModel.SearchText?.Trim() : _websiteKeywords[slot];
            if (string.IsNullOrEmpty(keyword)) return;
            var status = MonoSearchStatus;
            var more = MonoSearchMore;
            if (refresh)
            {
                _websiteVersions[slot]++;
                _websiteKeywords[slot] = keyword;
                _websitePages[slot] = 0;
                _websiteLoading[slot] = false;
                _websiteResults[slot].Clear();
                more.Content = "加载更多";
                more.Visibility = Visibility.Collapsed;
            }
            if (_websiteLoading[slot]) return;
            int version = _websiteVersions[slot];
            int page = _websitePages[slot] + 1;
            _websiteLoading[slot] = true;
            more.IsEnabled = false;
            status.Text = "正在加载...";
            try
            {
                var result = await BangumiApi.BgmApi.SearchWebsite(keyword, page);
                if (version != _websiteVersions[slot]) return;
                foreach (var item in result.Items) _websiteResults[slot].Add(item);
                _websitePages[slot] = page;
                status.Text = _websiteResults[slot].Count == 0 ? "无搜索结果，请换个关键词再试" : result.HasMore ? "" : "没有更多了";
                more.Visibility = result.HasMore ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception exception)
            {
                if (version != _websiteVersions[slot]) return;
                status.Text = "搜索失败：" + exception.Message;
                more.Content = "重试";
                more.Visibility = Visibility.Visible;
            }
            finally
            {
                if (version == _websiteVersions[slot])
                {
                    _websiteLoading[slot] = false;
                    more.IsEnabled = true;
                }
            }
        }

        private async void WebsiteSearchMore_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && int.TryParse(button.Tag?.ToString(), out int index))
            {
                button.Content = "加载更多";
                await LoadWebsiteSearchAsync(index, false);
            }
        }

        private void WebsiteSearch_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (!(e.ClickedItem is WebsiteSearchItem item)) return;
            if (int.TryParse(item.Id, out int id))
                MainPage.RootPage?.NavigateToSidePage(typeof(MonoDetailPage), new MonoDetailPageArgs { Id = id, IsCharacter = item.IsCharacter },
                    preserveBackStack: MainPage.RootPage?.IsRightContentFrame(Frame) == true);
        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
        }

        // 鼠标右键弹出菜单
        private void GridView_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if (BangumiApi.BgmOAuth.IsLogin && e.PointerDeviceType == PointerDeviceType.Mouse)
            {
                FrameworkElement element = e.OriginalSource switch
                {
                    GridViewItem item => item.ContentTemplateRoot as FrameworkElement,
                    FrameworkElement el => el,
                    _ => null
                };
                if (element != null && element.DataContext is SubjectForSearch)
                {
                    e.Handled = true;
                    SetMenuFlyoutByType();
                    CollectionMenuFlyout.ShowAt(element, e.GetPosition(element));
                }
            }
        }

        // 触摸长按弹出菜单
        private void ItemRelativePanel_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (BangumiApi.BgmOAuth.IsLogin && e.HoldingState == HoldingState.Started)
            {
                SetMenuFlyoutByType();
                CollectionMenuFlyout.ShowAt((FrameworkElement)sender, e.GetPosition((FrameworkElement)sender));
            }
        }

        // 更新条目收藏状态
        private async void UpdateCollectionStatusMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuFlyoutItem item)
            {
                switch (item.Tag)
                {
                    case "Wish":
                        await ViewModel.UpdateCollectionStatus(item.DataContext as SubjectForSearch, CollectionStatusType.Wish);
                        break;
                    case "Collect":
                        await ViewModel.UpdateCollectionStatus(item.DataContext as SubjectForSearch, CollectionStatusType.Collect);
                        break;
                    case "Doing":
                        await ViewModel.UpdateCollectionStatus(item.DataContext as SubjectForSearch, CollectionStatusType.Do);
                        break;
                    case "OnHold":
                        await ViewModel.UpdateCollectionStatus(item.DataContext as SubjectForSearch, CollectionStatusType.OnHold);
                        break;
                    case "Dropped":
                        await ViewModel.UpdateCollectionStatus(item.DataContext as SubjectForSearch, CollectionStatusType.Dropped);
                        break;
                    default:
                        break;
                }
            }
        }

        // 根据作品类别调整菜单文字
        private void SetMenuFlyoutByType()
        {
            switch (ViewModel.SelectedIndex)
            {
                case 2:
                    WishMenuFlyoutItem.Text = "想读";
                    CollectMenuFlyoutItem.Text = "读过";
                    DoingMenuFlyoutItem.Text = "在读";
                    break;
                case 3:
                    WishMenuFlyoutItem.Text = "想听";
                    CollectMenuFlyoutItem.Text = "听过";
                    DoingMenuFlyoutItem.Text = "在听";
                    break;
                case 4:
                    WishMenuFlyoutItem.Text = "想玩";
                    CollectMenuFlyoutItem.Text = "玩过";
                    DoingMenuFlyoutItem.Text = "在玩";
                    break;
                case 0:
                case 1:
                case 5:
                    WishMenuFlyoutItem.Text = "想看";
                    CollectMenuFlyoutItem.Text = "看过";
                    DoingMenuFlyoutItem.Text = "在看";
                    break;
                default:
                    break;
            }
        }

    }
}

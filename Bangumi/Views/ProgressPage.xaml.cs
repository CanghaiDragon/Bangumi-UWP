using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Data;
using Bangumi.Helper;
using Bangumi.ViewModels;
using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Input;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Animation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace Bangumi.Views
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class ProgressPage : Page, IPageStatus
    {
        public ProgressViewModel ViewModel { get; } = new ProgressViewModel();
        public ObservableCollection<PublicTimelineEntry> TimelineEntries { get; } = new ObservableCollection<PublicTimelineEntry>();

        public bool IsLoading => ViewModel.IsLoading;
        private bool _timelineHasLoaded;
        private bool IsLoadingTimeline { get; set; }
        private int _timelinePage;
        private bool _timelineHasMore;
        private bool _updatingTimelineScope;
        private bool _isTimelineActionRunning;
        private PublicTimelineScope _timelineScope = PublicTimelineScope.All;

        public async Task Refresh()
        {
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(ProgressPage), RefreshCoreAsync);
        }

        private async Task RefreshCoreAsync()
        {
            if (BangumiApi.BgmOAuth.IsLogin)
                await ViewModel.PopulateWatchingListAsync();
            await LoadTimelineAsync(true);
        }

        public ProgressPage()
        {
            InitializeComponent();
            if ((Application.Current as App)?.UseModernControls == true)
            {
                MyGridView.ItemContainerStyle = (Style)Application.Current.Resources["ModernGridItemStyle"];
            }
        }

        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(ProgressPage), PageLoadedCoreAsync);
        }

        private async Task PageLoadedCoreAsync()
        {
            if (!BangumiApi.BgmOAuth.IsLogin && _timelineScope != PublicTimelineScope.All)
            {
                _timelineScope = PublicTimelineScope.All;
                _timelinePage = 0;
                _timelineHasLoaded = false;
                TimelineEntries.Clear();
            }
            UpdateProgressSection();
            if (BangumiApi.BgmOAuth.IsLogin && !ViewModel.IsLoading)
            {
                ViewModel.PopulateWatchingListFromCache();
                if (ViewModel.WatchingCollection.Count == 0)
                    await ViewModel.PopulateWatchingListAsync();
            }
            UpdateProgressSection();
            if (!_timelineHasLoaded)
                await LoadTimelineAsync(false);
        }

        private void UpdateProgressSection()
        {
            var loggedIn = BangumiApi.BgmOAuth.IsLogin;
            ProgressManagementPanel.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
            ProgressLoginPanel.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
            EmptyImage.Visibility = loggedIn && ViewModel.WatchingCollection.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TimelineScopeComboBox.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
            TimelineScopeTextBlock.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
            _updatingTimelineScope = true;
            TimelineScopeComboBox.SelectedIndex = (int)_timelineScope;
            _updatingTimelineScope = false;
        }

        private async void LoginButton_Click(object sender, RoutedEventArgs e)
        {
            await MainPage.RootPage.ShowLoginDialogAsync();
            UpdateProgressSection();
            if (BangumiApi.BgmOAuth.IsLogin)
            {
                ViewModel.PopulateWatchingListFromCache();
                if (ViewModel.WatchingCollection.Count == 0)
                    await ViewModel.PopulateWatchingListAsync();
            }
            UpdateProgressSection();
        }

        private async void NewTimelineSay_Click(object sender, RoutedEventArgs e)
        {
            if (_isTimelineActionRunning) return;
            if (!BangumiApi.BgmOAuth.IsLogin)
            {
                await MainPage.RootPage.ShowLoginDialogAsync();
                UpdateProgressSection();
                if (!BangumiApi.BgmOAuth.IsLogin) return;
            }

            var input = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                MinHeight = 120, PlaceholderText = "写下吐槽" };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(input);
            content.Children.Add(Bangumi.Controls.BangumiEmoji.CreatePicker(input));
            content.Children.Add(error);
            var dialog = new ContentDialog
            {
                Title = "新建吐槽", Content = content, PrimaryButtonText = "发送",
                CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot
            };
            TimelineDialogStyle.Apply(dialog);
            var sent = false;
            dialog.PrimaryButtonClick += async (senderDialog, args) =>
            {
                if (string.IsNullOrWhiteSpace(input.Text))
                {
                    args.Cancel = true;
                    error.Text = "请输入吐槽内容。";
                    return;
                }
                var deferral = args.GetDeferral();
                _isTimelineActionRunning = true;
                senderDialog.IsPrimaryButtonEnabled = false;
                error.Text = "正在发送…";
                try
                {
                    sent = await BangumiApi.BgmApi.CreateTimelineSay(input.Text);
                }
                catch (Exception ex)
                {
                    args.Cancel = true;
                    error.Text = ex.Message;
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Say] SEND_FAILED type={ex.GetType().Name}");
                }
                finally
                {
                    senderDialog.IsPrimaryButtonEnabled = true;
                    _isTimelineActionRunning = false;
                    deferral.Complete();
                }
            };
            await dialog.ShowAsync();
            if (sent) await LoadTimelineAsync(true);
        }

        private async void RefreshTimelineButton_Click(object sender, RoutedEventArgs e)
        {
            await LoadTimelineAsync(true);
        }

        private async void TimelineScopeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingTimelineScope || !IsLoaded || !(TimelineScopeComboBox.SelectedItem is ComboBoxItem item)) return;
            if (!Enum.TryParse(item.Tag?.ToString(), out PublicTimelineScope nextScope) || nextScope == _timelineScope) return;
            if (nextScope != PublicTimelineScope.All && !BangumiApi.BgmOAuth.IsLogin) return;

            _timelineScope = nextScope;
            _timelinePage = 0;
            _timelineHasLoaded = false;
            _timelineHasMore = false;
            TimelineEntries.Clear();
            await LoadTimelineAsync(true);
        }

        private async void TimelineLoadMoreButton_Click(object sender, RoutedEventArgs e)
        {
            await LoadTimelineAsync(false);
        }

        private async Task LoadTimelineAsync(bool refresh)
        {
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(ProgressPage), () => LoadTimelineCoreAsync(refresh));
        }

        private async Task LoadTimelineCoreAsync(bool refresh)
        {
            if (IsLoadingTimeline || (_timelineHasLoaded && !refresh && !_timelineHasMore)) return;
            IsLoadingTimeline = true;
            TimelineStatusText.Text = "正在加载时间胶囊…";
            RefreshTimelineButton.IsEnabled = false;
            TimelineLoadMoreButton.IsEnabled = false;
            var requestedPage = refresh ? 1 : _timelinePage + 1;
            try
            {
                var entries = await BangumiApi.BgmApi.PublicTimeline(_timelineScope, requestedPage);
                if (refresh) TimelineEntries.Clear();
                if (!refresh && entries.Count > 0 && TimelineEntries.Count > 0 &&
                    string.Equals(entries[0].Date, TimelineEntries[TimelineEntries.Count - 1].Date, StringComparison.Ordinal))
                    entries[0].ShowDateHeader = false;
                foreach (var entry in entries)
                    TimelineEntries.Add(entry);
                _timelineHasLoaded = true;
                _timelinePage = requestedPage;
                _timelineHasMore = _timelineScope != PublicTimelineScope.All && entries.Count > 0;
                TimelineLoadMoreButton.Visibility = _timelineHasMore ? Visibility.Visible : Visibility.Collapsed;
                TimelineStatusText.Text = TimelineEntries.Count == 0 ? "暂时没有动态" : string.Empty;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.{_timelineScope}.UI] LOAD_FAILED page={requestedPage} type={ex.GetType().Name}");
                TimelineStatusText.Text = TimelineEntries.Count == 0
                    ? "时间胶囊加载失败，请检查网站登录状态后刷新重试。"
                    : "加载失败，请点击刷新或加载更多重试。";
            }
            finally
            {
                IsLoadingTimeline = false;
                RefreshTimelineButton.IsEnabled = true;
                TimelineLoadMoreButton.IsEnabled = true;
            }
        }

        private void TimelineAvatarButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.DataContext is PublicTimelineEntry entry) ||
                !Uri.TryCreate(entry.UserUrl, UriKind.Absolute, out var uri) ||
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(uri.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase)) return;

            var segments = uri.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length != 2 || !string.Equals(segments[0], "user", StringComparison.OrdinalIgnoreCase)) return;
            var userId = Uri.UnescapeDataString(segments[1]);
            if (string.IsNullOrWhiteSpace(userId) || userId.IndexOfAny(new[] { '/', '\\' }) >= 0) return;

            MainPage.RootPage?.NavigateToSidePage(typeof(TimeMachinePage), userId);
        }

        private void TimelineFriendUserHyperlink_Click(Hyperlink hyperlink, HyperlinkClickEventArgs e)
        {
            if (hyperlink == null) return;
            if (!Uri.TryCreate(TimelineHyperlinkProperties.GetUserUrl(hyperlink), UriKind.Absolute, out var uri)) return;
            if (uri == null || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(uri.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase)) return;

            var segments = uri.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length != 2 || !string.Equals(segments[0], "user", StringComparison.OrdinalIgnoreCase)) return;
            var userId = Uri.UnescapeDataString(segments[1]);
            if (string.IsNullOrWhiteSpace(userId) || userId.IndexOfAny(new[] { '/', '\\' }) >= 0) return;

            MainPage.RootPage?.NavigateToSidePage(typeof(TimeMachinePage), userId);
        }

        private void TimelineSubjectButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is PublicTimelineEntry entry &&
                !string.IsNullOrWhiteSpace(entry.SubjectId))
            {
                MainPage.RootPage?.NavigateToEpisodePage(entry.SubjectId, Frame);
            }
        }

        private void TimelineSubjectItemButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is string subjectId &&
                !string.IsNullOrWhiteSpace(subjectId))
            {
                MainPage.RootPage?.NavigateToEpisodePage(subjectId, Frame);
            }
        }

        private void TimelineTargetButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.DataContext is PublicTimelineTarget target) || target.Id <= 0) return;
            if (target.Kind == "blog")
                MainPage.RootPage?.NavigateToSidePage(typeof(BlogDetailPage), target.Id);
            else if (target.Kind == "character" || target.Kind == "person")
                MainPage.RootPage?.NavigateToSidePage(typeof(MonoDetailPage),
                    new MonoDetailPageArgs { Id = target.Id, IsCharacter = target.Kind == "character" });
        }

        private async void TimelineLikeButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.DataContext is PublicTimelineEntry entry) || !entry.CanLike) return;
            if (!BangumiApi.BgmOAuth.IsLogin)
            {
                await ShowTimelineNoticeAsync("请先登录 Bangumi 账号，再对时间胶囊发表情。", "需要登录");
                return;
            }

            var flyout = new MenuFlyout();
            var reactions = new[]
            {
                new[] { "\uE043", "0" }, new[] { "\uE058", "104" }, new[] { "\uE026", "54" }, new[] { "\uE07C", "140" },
                new[] { "\uE06A", "122" }, new[] { "\uE04A", "90" }, new[] { "\uE048", "88" }, new[] { "\uE040", "80" }
            };
            foreach (var reaction in reactions)
            {
                var item = new MenuFlyoutItem
                {
                    Text = reaction[0],
                    Tag = reaction[1],
                    FontFamily = new Windows.UI.Xaml.Media.FontFamily("ms-appx:///Assets/Fonts/BgmV3_1.ttf#Bgm"),
                    FontSize = 20
                };
                item.Click += async (_, __) => await SendTimelineLikeAsync(entry, (string)item.Tag);
                flyout.Items.Add(item);
            }
            flyout.ShowAt(button);
        }

        private async Task SendTimelineLikeAsync(PublicTimelineEntry entry, string value)
        {
            if (_isTimelineActionRunning) return;
            _isTimelineActionRunning = true;
            try
            {
                await BangumiApi.BgmApi.LikeTimeline(entry, value);
                await LoadTimelineAsync(true);
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Action] LIKE_FAILED type={ex.GetType().Name}");
                await ShowTimelineNoticeAsync(ex.Message, "表情发送失败");
            }
            finally
            {
                _isTimelineActionRunning = false;
            }
        }

        private async void TimelineReactionChip_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.DataContext is PublicTimelineReaction reaction) || !reaction.CanInteract) return;
            if (!BangumiApi.BgmOAuth.IsLogin)
            {
                await ShowTimelineNoticeAsync("请先登录 Bangumi 账号，再对时间胶囊发表情。", "需要登录");
                return;
            }
            await ToggleTimelineReactionAsync(reaction);
        }

        private async Task ToggleTimelineReactionAsync(PublicTimelineReaction reaction)
        {
            if (_isTimelineActionRunning) return;
            _isTimelineActionRunning = true;
            var action = reaction.IsSelected ? "REMOVE" : "ADD";
            try
            {
                await BangumiApi.BgmApi.LikeTimeline(reaction);
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Action] REACTION_TOGGLED action={action} value={reaction.Value}");
                await LoadTimelineAsync(true);
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Action] REACTION_TOGGLE_FAILED action={action} type={ex.GetType().Name}");
                await ShowTimelineNoticeAsync(ex.Message, "表情操作失败");
            }
            finally
            {
                _isTimelineActionRunning = false;
            }
        }

        private async void TimelineDeleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isTimelineActionRunning || !(sender is Button button) || !(button.DataContext is PublicTimelineEntry entry) || !entry.CanDelete) return;
            var dialog = new ContentDialog { Title = "删除动态", Content = "确定删除这条时间胶囊动态吗？",
                PrimaryButtonText = "删除", CloseButtonText = "取消", XamlRoot = XamlRoot };
            TimelineDialogStyle.Apply(dialog);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            _isTimelineActionRunning = true;
            try { await BangumiApi.BgmApi.DeleteTimeline(entry); await LoadTimelineAsync(true); }
            catch (Exception ex) { await ShowTimelineNoticeAsync(ex.Message, "删除动态失败"); }
            finally { _isTimelineActionRunning = false; }
        }

        private async void TimelineReplyButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.DataContext is PublicTimelineEntry entry) || !entry.CanReply) return;
            if (!BangumiApi.BgmOAuth.IsLogin)
            {
                await ShowTimelineNoticeAsync("请先登录 Bangumi 账号，再评论时间胶囊。", "需要登录");
                return;
            }
            if (_isTimelineActionRunning) return;

            var input = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 96,
                PlaceholderText = "写下评论"
            };
            var dialog = new ContentDialog
            {
                Title = "评论时间胶囊",
                Content = input,
                PrimaryButtonText = "发送",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };
            TimelineDialogStyle.Apply(dialog);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(input.Text)) return;

            _isTimelineActionRunning = true;
            try
            {
                await BangumiApi.BgmApi.ReplyToTimeline(entry, input.Text);
                await LoadTimelineAsync(true);
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Action] REPLY_FAILED type={ex.GetType().Name}");
                await ShowTimelineNoticeAsync(ex.Message, "评论发送失败");
            }
            finally
            {
                _isTimelineActionRunning = false;
            }
        }

        private void TimelineOpenStatusButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is PublicTimelineEntry entry && entry.CanOpenStatus)
                MainPage.RootPage?.NavigateToSidePage(typeof(TimelineStatusPage), new TimelineStatusPageArgs { Url = entry.ReplyUrl, Entry = entry },
                    preserveBackStack: MainPage.RootPage.IsRightContentFrame(Frame));
        }

        private async void TimelineViewRepliesButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.DataContext is PublicTimelineEntry entry) || !entry.CanViewReplies) return;
            if (_isTimelineActionRunning) return;

            try
            {
                var replies = await BangumiApi.BgmApi.TimelineReplies(entry);
                var content = new StackPanel { Spacing = 8 };
                PublicTimelineReply replyTo = null;
                var replyInput = new TextBox
                {
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    MinHeight = 72,
                    PlaceholderText = "写下回复；点某条回复可提醒对方"
                };

                if (replies.Count == 0)
                {
                    content.Children.Add(new TextBlock
                    {
                        Text = "暂时没有解析到回复内容。",
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                else
                {
                    foreach (var reply in replies)
                    {
                        var row = new StackPanel { Spacing = 3, Margin = new Thickness(0, 2, 0, 6) };
                        row.Children.Add(new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(reply.UserName) ? "用户" : reply.UserName,
                            FontWeight = Windows.UI.Text.FontWeights.SemiBold
                        });
                        var replyText = new TextBlock { TextWrapping = TextWrapping.Wrap };
                        Bangumi.Controls.BangumiEmoji.SetText(replyText, reply.Content);
                        row.Children.Add(replyText);
                        if (!string.IsNullOrWhiteSpace(reply.UserId))
                        {
                            var replyButton = new Button
                            {
                                Content = "回复 " + (string.IsNullOrWhiteSpace(reply.UserName) ? "用户" : reply.UserName),
                                Tag = reply,
                                HorizontalAlignment = HorizontalAlignment.Left,
                                Padding = new Thickness(8, 3, 8, 3)
                            };
                            replyButton.Click += (_, __) =>
                            {
                                replyTo = replyButton.Tag as PublicTimelineReply;
                                replyInput.Text = "@" + reply.UserId + " ";
                                replyInput.SelectionStart = replyInput.Text.Length;
                                replyInput.Focus(FocusState.Programmatic);
                            };
                            row.Children.Add(replyButton);
                        }
                        content.Children.Add(row);
                        content.Children.Add(new Border
                        {
                            Height = 1,
                            Background = new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.Gray),
                            Opacity = 0.35
                        });
                    }
                }
                content.Children.Add(new TextBlock { Text = "回复动态", Margin = new Thickness(0, 8, 0, 0) });
                content.Children.Add(replyInput);

                var scroll = new ScrollViewer
                {
                    Content = content,
                    MaxHeight = 520,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                };
                var dialog = new ContentDialog
                {
                    Title = "查看回复（" + replies.Count + "）",
                    Content = scroll,
                    PrimaryButtonText = "发送回复",
                    CloseButtonText = "关闭",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = XamlRoot
                };
                TimelineDialogStyle.Apply(dialog);
                if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(replyInput.Text)) return;
                if (!BangumiApi.BgmOAuth.IsLogin)
                {
                    await ShowTimelineNoticeAsync("请先登录 Bangumi 账号，再回复时间胶囊。", "需要登录");
                    return;
                }

                _isTimelineActionRunning = true;
                await BangumiApi.BgmApi.ReplyToTimeline(entry, replyInput.Text, replyTo);
                await LoadTimelineAsync(true);
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Action] VIEW_REPLIES_FAILED type={ex.GetType().Name}");
                await ShowTimelineNoticeAsync(ex.Message, "回复操作失败");
            }
            finally
            {
                _isTimelineActionRunning = false;
            }
        }

        private async Task ShowTimelineNoticeAsync(string message, string title)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                CloseButtonText = "确定",
                XamlRoot = XamlRoot
            };
            TimelineDialogStyle.Apply(dialog);
            await dialog.ShowAsync();
        }

        private void GridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var selectedItem = (WatchProgress)e.ClickedItem;
            MainPage.RootPage?.NavigateToEpisodePage(selectedItem.SubjectId, Frame);
        }

        /// <summary>
        /// 将下一话标记为看过
        /// </summary>
        private async void NextEpButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is WatchProgress watch)
            {
                await ViewModel.MarkNextEpWatched(watch);
            }
        }

        /// <summary>
        /// 修改收藏状态
        /// </summary>
        private async void CollectionButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is WatchProgress watch)
            {
                await ViewModel.EditCollectionStatus(watch);
            }
        }

        /// <summary>
        /// 点击菜单项打开站点
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private async void SiteMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuFlyoutItem item)
            {
                var uri = item.DataContext as string;
                await Launcher.LaunchUriAsync(new Uri(uri));
            }
        }

        /// <summary>
        /// 初始化放送站点及拆分按钮
        /// </summary>
        /// <param name="id"></param>
        /// <returns></returns>
        private async Task InitAirSites(string id)
        {
            SitesMenuFlyout.Items.Clear();
            var airSites = await BangumiData.GetAirSitesByBangumiIdAsync(id);
            if (airSites.Count != 0)
            {
                foreach (var site in airSites)
                {
                    MenuFlyoutItem menuFlyoutItem = new MenuFlyoutItem
                    {
                        Text = site.SiteName,
                        DataContext = site.Url
                    };
                    menuFlyoutItem.Click += SiteMenuFlyoutItem_Click;
                    SitesMenuFlyout.Items.Add(menuFlyoutItem);
                }
            }
            else
            {
                MenuFlyoutItem menuFlyoutItem = new MenuFlyoutItem
                {
                    Text = "无放送站点"
                };
                SitesMenuFlyout.Items.Add(menuFlyoutItem);
            }
        }

        /// <summary>
        /// 显示右键菜单
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="point"></param>
        private async Task ShowSitesMenuFlyout(FrameworkElement sender, Point point)
        {
            if (sender.DataContext is WatchProgress watch)
            {
                await InitAirSites(watch.SubjectId.ToString());
                SitesMenuFlyout.ShowAt(sender, point);
            }
        }

        /// <summary>
        /// 鼠标右键
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private async void GridView_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if (SettingHelper.UseBangumiDataAirSites && e.PointerDeviceType == PointerDeviceType.Mouse)
            {
                object data = e.OriginalSource switch
                {
                    GridViewItem item => item.Content,
                    FrameworkElement element => element.DataContext,
                    _ => null
                };
                if (data is WatchProgress watch)
                {
                    e.Handled = true;
                    await InitAirSites(watch.SubjectId.ToString());
                    SitesMenuFlyout.ShowAt((FrameworkElement)e.OriginalSource, e.GetPosition((FrameworkElement)e.OriginalSource));
                }
            }
        }

        /// <summary>
        /// 触摸长按
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private async void RelativePanel_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (SettingHelper.UseBangumiDataAirSites && e.HoldingState == HoldingState.Started)
            {
                e.Handled = true;
                await ShowSitesMenuFlyout((FrameworkElement)sender, e.GetPosition((FrameworkElement)sender));
            }
        }
    }

    public sealed class ProgressDataTemplateSelector : DataTemplateSelector
    {
        protected override DataTemplate SelectTemplateCore(object item)
        {
            return SelectProgressTemplate(item);
        }

        protected override DataTemplate SelectTemplateCore(object item, DependencyObject container)
        {
            return SelectProgressTemplate(item);
        }

        private DataTemplate SelectProgressTemplate(object item)
        {
            if (item is WatchProgress progress)
            {
                if (progress.Type == Api.Models.SubjectType.Anime
                    || progress.Type == Api.Models.SubjectType.Real)
                {
                    return ProgressSubjectTemplate;
                }
                else if (progress.Type == Api.Models.SubjectType.Book)
                {
                    return ProgressBookSubjectTemplate;
                }
            }
            return ProgressSubjectTemplate;
        }


        public DataTemplate ProgressSubjectTemplate { get; set; }
        public DataTemplate ProgressBookSubjectTemplate { get; set; }
    }

    internal static class TimelineDialogStyle
    {
        public static void Apply(ContentDialog dialog)
        {
            if (!(Application.Current is App app) || !app.UseClassicControls) return;
            dialog.CornerRadius = new CornerRadius(0);
            foreach (var dictionary in app.Resources.MergedDictionaries)
            {
                if (dictionary.ContainsKey("ClassicDialogAccentButtonStyle"))
                {
                    var accentStyle = (Style)dictionary["ClassicDialogAccentButtonStyle"];
                    var buttonStyle = new Style(typeof(Button));
                    buttonStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(0)));
                    dialog.PrimaryButtonStyle = dialog.DefaultButton == ContentDialogButton.Primary ? accentStyle : buttonStyle;
                    dialog.SecondaryButtonStyle = dialog.DefaultButton == ContentDialogButton.Secondary ? accentStyle : buttonStyle;
                    dialog.CloseButtonStyle = dialog.DefaultButton == ContentDialogButton.Close ? accentStyle : buttonStyle;
                    dialog.Loaded += (sender, args) =>
                    {
                        var buttonName = dialog.DefaultButton == ContentDialogButton.Primary ? "PrimaryButton" :
                            dialog.DefaultButton == ContentDialogButton.Secondary ? "SecondaryButton" :
                            dialog.DefaultButton == ContentDialogButton.Close ? "CloseButton" : null;
                        if (buttonName == null) return;
                        var button = FindButton(dialog, buttonName);
                        if (button == null) return;
                        foreach (var setter in accentStyle.Setters)
                        {
                            if (setter is Setter value && value.Property == Control.TemplateProperty)
                                button.Template = (ControlTemplate)value.Value;
                        }
                    };
                    return;
                }
            }
        }

        private static Button FindButton(DependencyObject parent, string name)
        {
            var count = Windows.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (var i = 0; i < count; i++)
            {
                var child = Windows.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is Button button && button.Name == name) return button;
                var found = FindButton(child, name);
                if (found != null) return found;
            }
            return null;
        }
    }

    public static class TimelineHyperlinkProperties
    {
        public static readonly DependencyProperty UserUrlProperty = DependencyProperty.RegisterAttached(
            "UserUrl", typeof(string), typeof(TimelineHyperlinkProperties), new PropertyMetadata(string.Empty));

        public static string GetUserUrl(DependencyObject element) => (string)element.GetValue(UserUrlProperty);
        public static void SetUserUrl(DependencyObject element, string value) => element.SetValue(UserUrlProperty, value);
    }
}

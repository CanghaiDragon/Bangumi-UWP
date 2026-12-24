using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Networking;
using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed partial class UserTimelinePage : Page, IPageStatus
    {
        public ObservableCollection<PublicTimelineEntry> TimelineEntries { get; } = new ObservableCollection<PublicTimelineEntry>();
        private string _username;
        private int _page;
        private bool _hasMore;
        private bool _hasLoaded;
        private bool _isTimelineActionRunning;
        public bool IsLoading { get; private set; }

        public UserTimelinePage() => InitializeComponent();

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            var user = e.Parameter as User;
            _username = user?.UserName ?? e.Parameter as string;
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.User.UI] NAVIGATED has_username={!string.IsNullOrWhiteSpace(_username)}");
        }

        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_username))
            {
                TimelineStatusText.Text = "无法读取用户名。";
                return;
            }
            TitleText.Text = _username + " 的时间胶囊";
            Bangumi.Api.Common.DebugOutput.WriteLine("[Timeline.User.UI] PAGE_LOADED");
            await LoadTimelineAsync(true);
        }

        public Task Refresh() => LoadTimelineAsync(true);
        private async void RefreshTimelineButton_Click(object sender, RoutedEventArgs e) => await LoadTimelineAsync(true);
        private async void TimelineLoadMoreButton_Click(object sender, RoutedEventArgs e) => await LoadTimelineAsync(false);

        private async Task LoadTimelineAsync(bool refresh)
        {
            await PageLoadDeadline.RunAsync(nameof(UserTimelinePage), () => LoadTimelineCoreAsync(refresh));
        }

        private async Task LoadTimelineCoreAsync(bool refresh)
        {
            if (IsLoading || string.IsNullOrWhiteSpace(_username) || (_hasLoaded && !refresh && !_hasMore)) return;
            IsLoading = true;
            RefreshTimelineButton.IsEnabled = false;
            TimelineLoadMoreButton.IsEnabled = false;
            TimelineStatusText.Text = TimelineEntries.Count == 0 ? "正在加载时间胶囊…" : string.Empty;
            MainPage.RootPage?.PageStatusChanged();
            var page = refresh ? 1 : _page + 1;
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.User.UI] REQUEST page={page}");
            try
            {
                var entries = await BangumiApi.BgmApi.UserTimeline(_username, page);
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.User.UI] RECEIVED page={page} entries={entries.Count}");
                if (refresh) TimelineEntries.Clear();
                var seen = new HashSet<string>(TimelineEntries.Select(entry => entry.TimelineId), StringComparer.Ordinal);
                var added = 0;
                foreach (var entry in entries)
                {
                    if (!string.IsNullOrWhiteSpace(entry.TimelineId) && !seen.Add(entry.TimelineId)) continue;
                    if (TimelineEntries.Count > 0 &&
                        string.Equals(entry.Date, TimelineEntries[TimelineEntries.Count - 1].Date, StringComparison.Ordinal))
                        entry.ShowDateHeader = false;
                    TimelineEntries.Add(entry);
                    added++;
                }
                _page = page;
                _hasLoaded = true;
                _hasMore = entries.Count > 0 && added > 0;
                TimelineLoadMoreButton.Visibility = _hasMore ? Visibility.Visible : Visibility.Collapsed;
                TimelineStatusText.Text = TimelineEntries.Count == 0 ? "暂时没有动态" : string.Empty;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.User.UI] LOAD_FAILED page={page} type={ex.GetType().Name}");
                TimelineStatusText.Text = "时间胶囊加载失败，请刷新重试。";
            }
            finally
            {
                IsLoading = false;
                RefreshTimelineButton.IsEnabled = true;
                TimelineLoadMoreButton.IsEnabled = true;
                MainPage.RootPage?.PageStatusChanged();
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
                MainPage.RootPage?.NavigateToSidePage(typeof(BlogDetailPage), target.Id,
                    preserveBackStack: MainPage.RootPage.IsRightContentFrame(Frame));
            else if (target.Kind == "character" || target.Kind == "person")
                MainPage.RootPage?.NavigateToSidePage(typeof(MonoDetailPage),
                    new MonoDetailPageArgs { Id = target.Id, IsCharacter = target.Kind == "character" },
                    preserveBackStack: MainPage.RootPage.IsRightContentFrame(Frame));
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

    }
}

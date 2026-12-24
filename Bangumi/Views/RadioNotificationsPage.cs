using Bangumi.Networking;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed partial class RadioNotificationsPage : Page, IPageStatus
    {
        private readonly ListView _list = new ListView { SelectionMode = ListViewSelectionMode.None };
        private readonly Dictionary<string, string> _friendResults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private bool _handlingFriendRequest;
        private HashSet<string> _currentFriends;
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
        private readonly Button _clear = new Button { Content = "全部标为已读", Margin = new Thickness(12, 0, 0, 0), IsEnabled = false };
        private RadioMeta _meta;
        private bool _loaded;
        public bool IsLoading { get; private set; }

        public RadioNotificationsPage()
        {
            InitializeComponent();
            Background = (Brush)Application.Current.Resources["BangumiPageBackgroundBrush"];
            var grid = new Grid { Padding = new Thickness(20) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new TextBlock { Text = "电波提醒", FontSize = 24, VerticalAlignment = VerticalAlignment.Center });
            header.Children.Add(_clear);
            grid.Children.Add(header);
            Grid.SetRow(_status, 1); grid.Children.Add(_status);
            Grid.SetRow(_list, 2); grid.Children.Add(_list);
            Content = grid;
            _clear.Click += Clear_Click;
            Loaded += Page_Loaded;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (IsLoaded && !_loaded) await Refresh();
        }

        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_loaded) await Refresh();
        }

        public async Task Refresh()
        {
            await PageLoadDeadline.RunAsync(nameof(RadioNotificationsPage), RefreshCoreAsync);
        }

        private async Task RefreshCoreAsync()
        {
            if (IsLoading) return;
            IsLoading = true;
            MainPage.RootPage?.PageStatusChanged();
            _status.Text = "正在加载提醒…";
            _clear.IsEnabled = false;
            try
            {
                var meta = await RadioNotificationService.GetMetaAsync();
                var items = await RadioNotificationService.GetItemsAsync();
                _currentFriends = null;
                if (items.Exists(item => item.IsFriendRequest))
                {
                    try { _currentFriends = await RadioNotificationService.GetCurrentFriendIdsAsync(); }
                    catch (Exception ex) { Bangumi.Api.Common.DebugOutput.WriteLine("[Radio] FRIENDS_FAILED type=" + ex.GetType().Name); }
                }
                _meta = meta;
                _list.Items.Clear();
                foreach (var item in items)
                {
                    var row = new Grid();
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var message = item.Text;
                    if (!string.IsNullOrWhiteSpace(item.UserName) && !string.IsNullOrWhiteSpace(item.UserId))
                    {
                        var name = new HyperlinkButton { Content = item.UserName, Padding = new Thickness(8), VerticalAlignment = VerticalAlignment.Center };
                        name.Click += (sender, args) => MainPage.RootPage?.NavigateToSidePage(typeof(TimeMachinePage), item.UserId, preserveBackStack: true);
                        row.Children.Add(name);
                        if (message.StartsWith(item.UserName, StringComparison.Ordinal))
                            message = message.Substring(item.UserName.Length).TrimStart(' ', '：', ':');
                    }
                    if (item.IsFriendRequest && !string.IsNullOrWhiteSpace(item.UserId))
                    {
                        if (_currentFriends != null && _currentFriends.Contains(item.UserId)) message += "（已是好友）";
                        else if (_friendResults.TryGetValue(item.UserId, out var result)) message += "（" + result + "）";
                    }
                    var body = new Button
                    {
                        Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Background = new SolidColorBrush(Windows.UI.Colors.Transparent),
                        Padding = new Thickness(8)
                    };
                    body.Click += async (sender, args) => await OpenItemAsync(item, body);
                    Grid.SetColumn(body, 1);
                    row.Children.Add(body);
                    _list.Items.Add(new ListViewItem { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch });
                }
                _status.Text = items.Count == 0 ? "暂无提醒" : $"{meta.Count} 条未读";
                _clear.IsEnabled = meta.Count > 0 && !string.IsNullOrWhiteSpace(meta.ClearUrl);
                _loaded = true;
                await MainPage.RootPage.RefreshRadioCountAsync();
            }
            catch (Exception ex)
            {
                _status.Text = "加载提醒失败：" + ex.Message;
            }
            finally
            {
                IsLoading = false;
                MainPage.RootPage?.PageStatusChanged();
            }
        }

        private async void Clear_Click(object sender, RoutedEventArgs e)
        {
            if (IsLoading || _meta == null) return;
            _clear.IsEnabled = false;
            try
            {
                await RadioNotificationService.ClearAsync(_meta.ClearUrl);
                await Refresh();
            }
            catch (Exception ex)
            {
                _status.Text = "标记已读失败：" + ex.Message;
                _clear.IsEnabled = true;
            }
        }

        private async Task OpenItemAsync(RadioItem item, Button body)
        {
            if (item.IsFriendRequest)
            {
                if (_handlingFriendRequest) return;
                if (string.IsNullOrWhiteSpace(item.UserId)) { _status.Text = "无法确定申请人的账号。"; return; }
                if (_friendResults.TryGetValue(item.UserId, out var previous)) { _status.Text = previous; return; }
                _handlingFriendRequest = true;
                try
                {
                    if (_currentFriends == null) _currentFriends = await RadioNotificationService.GetCurrentFriendIdsAsync();
                    if (await RadioNotificationService.IsCurrentFriendAsync(item.UserId, _currentFriends))
                    {
                        _status.Text = "你们已经是好友，无需再次处理。";
                        _currentFriends.Add(item.UserId);
                        if (body.Content is TextBlock friendText && !friendText.Text.Contains("（已是好友）")) friendText.Text += "（已是好友）";
                        return;
                    }
                    var dialog = new ContentDialog
                    {
                        Title = "好友申请",
                        Content = $"{item.UserName} 请求与你成为好友。是否添加？\n\n忽略仅在本次打开的页面生效，不会向网站提交拒绝。",
                        PrimaryButtonText = "同意",
                        SecondaryButtonText = "忽略（仅本次）",
                        CloseButtonText = "取消",
                        DefaultButton = ContentDialogButton.Close
                    };
                    TimelineDialogStyle.Apply(dialog);
                    var choice = await dialog.ShowAsync();
                    if (choice == ContentDialogResult.Primary)
                    {
                        await RadioNotificationService.ConnectUserAsync(item.UserId);
                        _friendResults[item.UserId] = "已同意";
                        _currentFriends.Add(item.UserId);
                        _status.Text = "已同意好友申请。";
                        if (body.Content is TextBlock text) text.Text += "（已同意）";
                    }
                    else if (choice == ContentDialogResult.Secondary)
                    {
                        _friendResults[item.UserId] = "本次已忽略";
                        _status.Text = "已在本页面忽略，未向网站提交拒绝。";
                        if (body.Content is TextBlock text) text.Text += "（本次已忽略）";
                    }
                }
                catch (Exception ex) { _status.Text = "处理好友申请失败：" + ex.Message; }
                finally { _handlingFriendRequest = false; }
                return;
            }
            var uri = RadioNotificationService.SafeTarget(item?.Url);
            if (uri == null) { _status.Text = "此提醒没有可打开的链接。"; return; }
            if (Regex.IsMatch(uri.AbsolutePath, @"^/user/[^/]+/timeline/status/[0-9]+/?$", RegexOptions.IgnoreCase))
            {
                var statusUrl = "https://bgm.tv" + uri.PathAndQuery + uri.Fragment;
                MainPage.RootPage?.NavigateToSidePage(typeof(TimelineStatusPage), statusUrl,
                    preserveBackStack: MainPage.RootPage.IsRightContentFrame(Frame));
                return;
            }
            var blog = Regex.Match(uri.AbsolutePath, @"^/blog/(?<id>\d+)/?$", RegexOptions.IgnoreCase);
            var subject = Regex.Match(uri.AbsolutePath, @"^/subject/(?<id>\d+)/?$", RegexOptions.IgnoreCase);
            var mono = Regex.Match(uri.AbsolutePath, @"^/(?<kind>character|person)/(?<id>\d+)/?$", RegexOptions.IgnoreCase);
            if (!mono.Success)
                mono = Regex.Match(uri.AbsolutePath, @"^/rakuen/topic/(?<kind>crt|prsn)/(?<id>\d+)/?$", RegexOptions.IgnoreCase);
            var user = Regex.Match(uri.AbsolutePath, @"^/user/(?<id>[^/]+)/?$", RegexOptions.IgnoreCase);
            var preserveBackStack = MainPage.RootPage.IsRightContentFrame(Frame);
            if (blog.Success && int.TryParse(blog.Groups["id"].Value, out var blogId) && blogId > 0)
                MainPage.RootPage.NavigateToSidePage(typeof(BlogDetailPage), blogId, preserveBackStack);
            else if (mono.Success && int.TryParse(mono.Groups["id"].Value, out var monoId) && monoId > 0)
            {
                var kind = mono.Groups["kind"].Value;
                var isCharacter = string.Equals(kind, "character", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(kind, "crt", StringComparison.OrdinalIgnoreCase);
                MainPage.RootPage.NavigateToSidePage(typeof(MonoDetailPage),
                    new MonoDetailPageArgs { Id = monoId, IsCharacter = isCharacter }, preserveBackStack);
            }
            else if (subject.Success && long.TryParse(subject.Groups["id"].Value, out var subjectId) && subjectId > 0)
                MainPage.RootPage.NavigateToEpisodePage(subject.Groups["id"].Value, Frame);
            else if (user.Success)
            {
                var userId = Uri.UnescapeDataString(user.Groups["id"].Value);
                if (string.IsNullOrWhiteSpace(userId) || userId.IndexOfAny(new[] { '/', '\\' }) >= 0)
                {
                    _status.Text = "此提醒的用户链接无效。";
                    return;
                }
                MainPage.RootPage.NavigateToSidePage(typeof(TimeMachinePage), userId, preserveBackStack);
            }
            else await Launcher.LaunchUriAsync(uri);
        }
    }
}

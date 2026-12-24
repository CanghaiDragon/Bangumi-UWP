using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Controls;
using Bangumi.Networking;
using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed class TimelineStatusPageArgs
    {
        public string Url { get; set; }
        public PublicTimelineEntry Entry { get; set; }
    }

    public sealed partial class TimelineStatusPage : Page, IPageStatus
    {
        private readonly StackPanel _content = new StackPanel { Spacing = 12, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        private readonly TextBox _input = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80, PlaceholderText = "写下回复" };
        private readonly Button _send = new Button { Content = "发送回复", HorizontalAlignment = HorizontalAlignment.Right };
        private readonly Button _emojiPicker;
#if BANGUMI_DEBUG_OUTPUT
        private readonly string _layoutId = Guid.NewGuid().ToString("N").Substring(0, 8);
        private readonly Grid _layoutRoot;
        private readonly ScrollViewer _layoutScroll;
#endif
        private string _url;
        private TimelineStatusDetail _detail;
        private PublicTimelineEntry _sourceEntry;
        private bool _reactionActionRunning;
        private PublicTimelineReply _replyTo;
        private bool _sending;
        public bool IsLoading { get; private set; }

        public TimelineStatusPage()
        {
            InitializeComponent();
            Background = (Brush)Application.Current.Resources["BangumiPageBackgroundBrush"];
            var root = new Grid { Padding = new Thickness(20) };
            var scroll = new ScrollViewer
            {
                Content = _content,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            root.Children.Add(scroll);
            scroll.SizeChanged += (sender, args) =>
            {
                var width = Math.Min(_content.MaxWidth, Math.Max(0, args.NewSize.Width));
                if (width > 0 && (double.IsNaN(_content.Width) || Math.Abs(_content.Width - width) > 0.5))
                    _content.Width = width;
            };
#if BANGUMI_DEBUG_OUTPUT
            _layoutRoot = root;
            _layoutScroll = scroll;
            Loaded += (sender, args) => LogLayout("loaded");
            SizeChanged += (sender, args) => LogLayout("page-size");
            root.SizeChanged += (sender, args) => LogLayout("root-size");
            scroll.SizeChanged += (sender, args) => LogLayout("scroll-size");
            _content.SizeChanged += (sender, args) => LogLayout("content-size");
            _input.SizeChanged += (sender, args) => LogLayout("input-size");
            scroll.ViewChanged += (sender, args) => { if (!args.IsIntermediate) LogLayout("view-changed"); };
#endif
            Content = root;
            _emojiPicker = BangumiEmoji.CreatePicker(_input);
            _send.Click += Send_Click;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            var args = e.Parameter as TimelineStatusPageArgs;
            _url = args?.Url ?? e.Parameter as string;
            _sourceEntry = args?.Entry;
#if BANGUMI_DEBUG_OUTPUT
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Status.UI:{_layoutId}] NAVIGATED has_url={!string.IsNullOrWhiteSpace(_url)} frame={(MainPage.RootPage?.IsRightContentFrame(Frame) == true ? "right" : "left")}");
#endif
            await Refresh();
        }

        public async Task Refresh()
        {
            await PageLoadDeadline.RunAsync(nameof(TimelineStatusPage), RefreshCoreAsync);
        }

        private async Task RefreshCoreAsync()
        {
            if (IsLoading) return;
            IsLoading = true;
            MainPage.RootPage?.PageStatusChanged();
            (_send.Parent as Panel)?.Children.Remove(_send);
            (_emojiPicker.Parent as Panel)?.Children.Remove(_emojiPicker);
            _content.Children.Clear();
            _status.Text = "正在加载吐槽…";
            _content.Children.Add(_status);
            try
            {
                await BangumiWebSession.Current.LoadAsync();
                _detail = await BangumiApi.BgmApi.TimelineStatus(_url, BangumiWebSession.Current.IsLoggedIn);
                if (!_detail.Entry.CanLike)
                {
                    if (!MatchesStatus(_sourceEntry, _detail.Entry)) _sourceEntry = await FindSourceEntryAsync(_detail.Entry);
                    if (MatchesStatus(_sourceEntry, _detail.Entry)) CopyReactions(_sourceEntry, _detail.Entry);
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Status.Reaction] source=timeline matched={_detail.Entry.CanLike} count={_detail.Entry.Reactions.Count}");
                }
#if BANGUMI_DEBUG_OUTPUT
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Status.UI:{_layoutId}] RENDER replies={_detail.Replies.Count} can_reply={_detail.Entry.CanReply} has_avatar={!string.IsNullOrWhiteSpace(_detail.Entry.AvatarUrl)} message_chars={(_detail.Entry.Comment ?? string.Empty).Length}");
#endif
                Render();
#if BANGUMI_DEBUG_OUTPUT
                _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () => LogLayout("rendered"));
#endif
            }
            catch (Exception ex)
            {
#if BANGUMI_DEBUG_OUTPUT
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Status.UI:{_layoutId}] LOAD_FAILED type={ex.GetType().Name}");
#endif
                _detail = null;
                _content.Children.Clear();
                _status.Text = "加载吐槽失败：" + ex.Message;
                _content.Children.Add(_status);
            }
            finally
            {
                IsLoading = false;
                MainPage.RootPage?.PageStatusChanged();
            }
        }

        private void Render()
        {
            var entry = _detail.Entry;
            _content.Children.Clear();
            _content.Children.Add(new TextBlock { Text = "吐槽", FontSize = 24 });
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            if (!string.IsNullOrWhiteSpace(entry.AvatarUrl))
                header.Children.Add(new BangumiImageEx { Width = 48, Height = 48, Source = entry.AvatarUrl, ForceSelectedTransport = true, IsCacheEnabled = true, CornerRadius = new CornerRadius(24), Stretch = Stretch.UniformToFill });
            var heading = new StackPanel();
            var author = new HyperlinkButton { Content = string.IsNullOrWhiteSpace(entry.UserName) ? "用户" : entry.UserName, Padding = new Thickness(0) };
            author.Click += (sender, args) => OpenUser(entry.UserUrl);
            heading.Children.Add(author);
            heading.Children.Add(new TextBlock { Text = entry.TimeText ?? string.Empty, Opacity = 0.65, FontSize = 12 });
            header.Children.Add(heading);
            _content.Children.Add(header);
            var message = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 16, Margin = new Thickness(0, 4, 0, 8) };
            BangumiEmoji.SetText(message, entry.Comment);
            _content.Children.Add(message);
            if (entry.Reactions.Count > 0 || entry.CanLike)
            {
                var reactionPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                foreach (var reaction in entry.Reactions)
                {
                    var chip = new Button { Padding = new Thickness(8, 4, 8, 4), IsEnabled = reaction.CanInteract && new[] { "0", "104", "54", "140", "122", "90", "88", "80" }.Contains(reaction.Value) };
                    var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                    label.Children.Add(new TextBlock { Text = reaction.EmojiGlyph, FontFamily = new FontFamily("ms-appx:///Assets/Fonts/BgmV3_1.ttf#Bgm"), FontSize = 18 });
                    label.Children.Add(new TextBlock { Text = reaction.Total.ToString(), VerticalAlignment = VerticalAlignment.Center });
                    if (reaction.IsSelected) label.Children.Add(new TextBlock { Text = "✓", VerticalAlignment = VerticalAlignment.Center });
                    chip.Content = label;
                    chip.Click += async (sender, args) => await ToggleReactionAsync(reaction.Value);
                    reactionPanel.Children.Add(chip);
                }
                if (entry.CanLike)
                {
                    var add = new Button { Content = "贴贴", Padding = new Thickness(8, 4, 8, 4) };
                    var flyout = new MenuFlyout();
                    var choices = new[] { new[] { "\uE043", "0" }, new[] { "\uE058", "104" }, new[] { "\uE026", "54" }, new[] { "\uE07C", "140" }, new[] { "\uE06A", "122" }, new[] { "\uE04A", "90" }, new[] { "\uE048", "88" }, new[] { "\uE040", "80" } };
                    foreach (var choice in choices)
                    {
                        var option = new MenuFlyoutItem { Text = choice[0], Tag = choice[1], FontFamily = new FontFamily("ms-appx:///Assets/Fonts/BgmV3_1.ttf#Bgm"), FontSize = 20 };
                        option.Click += async (sender, args) => await ToggleReactionAsync((string)option.Tag);
                        flyout.Items.Add(option);
                    }
                    add.Click += (sender, args) => flyout.ShowAt(add);
                    reactionPanel.Children.Add(add);
                }
                _content.Children.Add(reactionPanel);
            }
            else _content.Children.Add(new TextBlock { Text = "暂时无法获取此吐槽的贴贴信息。", Opacity = 0.65 });
            var web = new HyperlinkButton { Content = "在网页中打开", Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left };
            web.Click += async (sender, args) => await Launcher.LaunchUriAsync(new Uri(entry.ReplyUrl));
            _content.Children.Add(web);
            _content.Children.Add(new TextBlock { Text = "回复（" + _detail.Replies.Count + "）", FontSize = 18, Margin = new Thickness(0, 12, 0, 0) });
            if (_detail.Replies.Count == 0) _content.Children.Add(new TextBlock { Text = "暂无回复", Opacity = 0.65 });
            foreach (var reply in _detail.Replies)
            {
                _content.Children.Add(new Border { Height = 1, Background = (Brush)Application.Current.Resources["SystemControlForegroundBaseLowBrush"] });
                var row = new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 0, 4) };
                var name = new HyperlinkButton { Content = string.IsNullOrWhiteSpace(reply.UserName) ? "用户" : reply.UserName, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left };
                name.IsEnabled = !string.IsNullOrWhiteSpace(reply.UserId);
                name.Click += (sender, args) => OpenUser("https://bgm.tv/user/" + Uri.EscapeDataString(reply.UserId));
                row.Children.Add(name);
                var text = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                BangumiEmoji.SetText(text, reply.Content);
                row.Children.Add(text);
                if (entry.CanReply && !string.IsNullOrWhiteSpace(reply.UserId))
                {
                    var replyButton = new Button { Content = "回复", Padding = new Thickness(8, 3, 8, 3), HorizontalAlignment = HorizontalAlignment.Left };
                    replyButton.Click += (sender, args) =>
                    {
                        _replyTo = reply;
                        _input.Text = "@" + reply.UserId + " ";
                        _input.SelectionStart = _input.Text.Length;
                        _input.Focus(FocusState.Programmatic);
                    };
                    row.Children.Add(replyButton);
                }
                _content.Children.Add(row);
            }
            if (entry.CanReply)
            {
                _content.Children.Add(new TextBlock { Text = "回复吐槽", Margin = new Thickness(0, 12, 0, 0) });
                _content.Children.Add(_input);
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                actions.Children.Add(_emojiPicker);
                actions.Children.Add(_send);
                _content.Children.Add(actions);
            }
            else _content.Children.Add(new TextBlock { Text = "此吐槽暂不可回复。", Opacity = 0.65 });
            _status.Text = string.Empty;
            _content.Children.Add(_status);
        }

        private static bool MatchesStatus(PublicTimelineEntry candidate, PublicTimelineEntry status)
        {
            return candidate != null && status != null && candidate.CanLike &&
                Uri.TryCreate(candidate.ReplyUrl, UriKind.Absolute, out var candidateUrl) &&
                Uri.TryCreate(status.ReplyUrl, UriKind.Absolute, out var statusUrl) &&
                string.Equals(candidateUrl.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(candidateUrl.AbsolutePath.TrimEnd('/'), statusUrl.AbsolutePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
        }

        private static void CopyReactions(PublicTimelineEntry source, PublicTimelineEntry target)
        {
            target.CanLike = source.CanLike;
            target.LikeMainId = source.LikeMainId;
            target.LikeRelatedId = source.LikeRelatedId;
            target.LikeType = source.LikeType;
            target.Reactions = source.Reactions.Select(r => new PublicTimelineReaction
            {
                LikeType = r.LikeType, MainId = r.MainId, RelatedId = r.RelatedId,
                Value = r.Value, Total = r.Total, IsSelected = r.IsSelected,
                CanInteract = r.CanInteract, EmojiIndex = r.EmojiIndex, EmojiGlyph = r.EmojiGlyph
            }).ToList();
        }

        private async Task<PublicTimelineEntry> FindSourceEntryAsync(PublicTimelineEntry status)
        {
            try
            {
                if (!Uri.TryCreate(status.UserUrl, UriKind.Absolute, out var userUri)) return null;
                var parts = userUri.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2 || !string.Equals(parts[0], "user", StringComparison.OrdinalIgnoreCase)) return null;
                var user = Uri.UnescapeDataString(parts[1]);
                for (var page = 1; page <= 3; page++)
                {
                    var entries = await BangumiApi.BgmApi.UserTimeline(user, page);
                    var match = entries.FirstOrDefault(entry => MatchesStatus(entry, status));
                    if (match != null) return match;
                    if (entries.Count == 0) break;
                }
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine("[Timeline.Status.Reaction] SOURCE_FAILED type=" + ex.GetType().Name);
            }
            return null;
        }

        private async Task ToggleReactionAsync(string value)
        {
            if (_reactionActionRunning || _detail?.Entry?.CanLike != true) return;
            if (!BangumiApi.BgmOAuth.IsLogin || !BangumiWebSession.Current.IsLoggedIn)
            {
                _status.Text = "请先登录后发送贴贴。";
                return;
            }
            _reactionActionRunning = true;
            try
            {
                var entry = _detail.Entry;
                await BangumiApi.BgmApi.LikeTimeline(entry, value);
                var selected = entry.Reactions.FirstOrDefault(r => r.Value == value);
                if (selected != null)
                {
                    selected.Total = Math.Max(0, selected.Total + (selected.IsSelected ? -1 : 1));
                    selected.IsSelected = !selected.IsSelected;
                    if (selected.Total == 0) entry.Reactions.Remove(selected);
                }
                else
                {
                    var glyphs = new Dictionary<string, string> { ["0"] = "\uE043", ["104"] = "\uE058", ["54"] = "\uE026", ["140"] = "\uE07C", ["122"] = "\uE06A", ["90"] = "\uE04A", ["88"] = "\uE048", ["80"] = "\uE040" };
                    if (glyphs.TryGetValue(value, out var glyph)) entry.Reactions.Add(new PublicTimelineReaction { Value = value, EmojiGlyph = glyph, Total = 1, IsSelected = true, CanInteract = true, MainId = entry.LikeMainId, RelatedId = entry.LikeRelatedId, LikeType = entry.LikeType });
                }
                if (_sourceEntry != null && MatchesStatus(_sourceEntry, entry)) CopyReactions(entry, _sourceEntry);
                await Refresh();
            }
            catch (Exception ex) { _status.Text = "贴贴操作失败：" + ex.Message; }
            finally { _reactionActionRunning = false; }
        }

#if BANGUMI_DEBUG_OUTPUT
        private void LogLayout(string stage)
        {
            try
            {
                var contentPosition = _content.TransformToVisual(this).TransformPoint(new Windows.Foundation.Point(0, 0));
                var scrollPosition = _layoutScroll.TransformToVisual(this).TransformPoint(new Windows.Foundation.Point(0, 0));
                var maxDesired = 0.0;
                var maxActual = 0.0;
                var widestIndex = -1;
                var widestType = "none";
                for (var i = 0; i < _content.Children.Count; i++)
                {
                    if (!(_content.Children[i] is FrameworkElement child)) continue;
                    if (child.DesiredSize.Width > maxDesired)
                    {
                        maxDesired = child.DesiredSize.Width;
                        widestIndex = i;
                        widestType = child.GetType().Name;
                    }
                    maxActual = Math.Max(maxActual, child.ActualWidth);
                }
                var window = Window.Current.Bounds;
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Timeline.Status.Layout:{_layoutId}] stage={stage} window={window.Width:F1}x{window.Height:F1} " +
                    $"page={ActualWidth:F1}x{ActualHeight:F1} frame={Frame?.ActualWidth ?? 0:F1} root={_layoutRoot.ActualWidth:F1}x{_layoutRoot.ActualHeight:F1} " +
                    $"scroll_x={scrollPosition.X:F1} scroll_width={_layoutScroll.ActualWidth:F1} viewport={_layoutScroll.ViewportWidth:F1} extent={_layoutScroll.ExtentWidth:F1} offset={_layoutScroll.HorizontalOffset:F1} " +
                    $"content_x={contentPosition.X:F1} content_width={_content.ActualWidth:F1} content_desired={_content.DesiredSize.Width:F1} content_max={_content.MaxWidth:F1} " +
                    $"input_width={_input.ActualWidth:F1} input_desired={_input.DesiredSize.Width:F1} children={_content.Children.Count} widest_index={widestIndex} widest_type={widestType} widest_desired={maxDesired:F1} max_child_width={maxActual:F1}");
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Status.Layout:{_layoutId}] stage={stage} unavailable={ex.GetType().Name}");
            }
        }
#endif

        private void OpenUser(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                !string.Equals(uri.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase)) return;
            var parts = uri.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && string.Equals(parts[0], "user", StringComparison.OrdinalIgnoreCase))
                MainPage.RootPage?.NavigateToSidePage(typeof(TimeMachinePage), Uri.UnescapeDataString(parts[1]), preserveBackStack: true);
        }

        private async void Send_Click(object sender, RoutedEventArgs e)
        {
            if (_sending || _detail?.Entry == null || string.IsNullOrWhiteSpace(_input.Text)) return;
            if (!BangumiApi.BgmOAuth.IsLogin) { _status.Text = "请先登录后回复。"; return; }
            _sending = true;
            _send.IsEnabled = false;
            try
            {
                await BangumiApi.BgmApi.ReplyToTimeline(_detail.Entry, _input.Text, _replyTo);
                _input.Text = string.Empty;
                _replyTo = null;
                await Refresh();
            }
            catch (Exception ex) { _status.Text = "回复失败：" + ex.Message; }
            finally { _sending = false; _send.IsEnabled = true; }
        }
    }
}

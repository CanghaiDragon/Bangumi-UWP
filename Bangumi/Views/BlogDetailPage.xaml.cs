using Bangumi.Controls;
using Bangumi.Helper;
using Bangumi.Networking;
using Bangumi.ViewModels;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Bangumi.Api.Models;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed partial class BlogDetailPage : Page, IPageStatus
    {
        private Bangumi.Controls.PageShareBar PageShare;
        public BlogDetailViewModel ViewModel { get; } = new BlogDetailViewModel();
        private int _blogId;
        private int _loadedBlogId;
        private bool _isActionRunning;
        public bool IsLoading => ViewModel.IsLoading;

        public BlogDetailPage()
        {
            InitializeComponent();
            PageShare = new Bangumi.Controls.PageShareBar(PageShareCommandBar);
            ReplyEmojiHost.Content = BangumiEmoji.CreatePicker(ReplyTextBox);
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (!int.TryParse(e.Parameter?.ToString(), out _blogId) || _blogId <= 0)
            {
                NotificationHelper.Notify("日志编号无效。", NotifyType.Error);
                return;
            }
            PageShare.SetTarget("https://bgm.tv/blog/" + _blogId, _blogId.ToString(), "Bangumi 日志", "日志");
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(BlogDetailPage), LoadAsync);
        }

        private async Task LoadAsync()
        {
            if (_loadedBlogId == _blogId) return;
            try
            {
                await ViewModel.LoadAsync(_blogId);
                PageShare.SetTarget("https://bgm.tv/blog/" + _blogId, _blogId.ToString(), ViewModel.Blog?.Title, "日志");
                _loadedBlogId = _blogId;
                await RenderBlogContentAsync();
            }
            catch (Exception ex)
            {
                NotificationHelper.Notify("日志详情加载失败。", NotifyType.Error);
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Blog.Detail] LOAD_FAILED id={_blogId} type={ex.GetType().Name}");
            }
            MainPage.RootPage?.PageStatusChanged();
        }

        public async Task Refresh()
        {
            _loadedBlogId = 0;
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(BlogDetailPage), LoadAsync);
        }

        private async Task RenderBlogContentAsync()
        {
            var blog = ViewModel.Blog;
            if (blog == null) return;

            var imageData = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var semaphore = new SemaphoreSlim(4))
            {
                var tasks = (blog.ImageUrls ?? new List<string>()).Select(async source =>
                {
                    if (!Uri.TryCreate(source, UriKind.Absolute, out var uri)) return;
                    await semaphore.WaitAsync();
                    try
                    {
                        var bytes = await NetworkImageLoader.LoadBytesViaSelectedTransportAsync(
                            uri, CancellationToken.None, "Blog.DetailImage");
                        var mime = DetectImageMimeType(bytes);
                        if (mime == null || bytes == null || bytes.Length == 0) return;
                        imageData[source] = "data:" + mime + ";base64," + Convert.ToBase64String(bytes);
                    }
                    catch (Exception ex)
                    {
                        Bangumi.Api.Common.DebugOutput.WriteLine(
                            $"[Blog.DetailImage] EMBED_FAILED host={uri.Host} type={ex.GetType().Name}");
                    }
                    finally { semaphore.Release(); }
                });
                await Task.WhenAll(tasks);
            }

            var content = Regex.Replace(blog.ContentHtml ?? string.Empty,
                @"<img\b[^>]*\bdata-bgm-source\s*=\s*(['""])(.*?)\1[^>]*>", match =>
                {
                    var source = WebUtility.HtmlDecode(match.Groups[2].Value);
                    if (imageData.TryGetValue(source, out var dataUri))
                    {
                        var altMatch = Regex.Match(match.Value, @"\balt\s*=\s*(['""])(.*?)\1",
                            RegexOptions.IgnoreCase | RegexOptions.Singleline);
                        var alt = altMatch.Success
                            ? " alt=\"" + WebUtility.HtmlEncode(WebUtility.HtmlDecode(altMatch.Groups[2].Value)) + "\""
                            : string.Empty;
                        return "<img src=\"" + dataUri + "\"" + alt + " />";
                    }
                    var fallback = Regex.Match(match.Value, @"\balt\s*=\s*(['""])(.*?)\1",
                        RegexOptions.IgnoreCase | RegexOptions.Singleline);
                    return fallback.Success ? WebUtility.HtmlEncode(WebUtility.HtmlDecode(fallback.Groups[2].Value)) : string.Empty;
                }, RegexOptions.IgnoreCase | RegexOptions.Singleline);

            var html = "<!DOCTYPE html><html><head><meta charset=\"utf-8\">" +
                "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
                "<style>body{font-family:'Segoe UI',sans-serif;font-size:18px;line-height:1.65;" +
                "color:#202020;overflow-wrap:anywhere;margin:0;padding:4px;} img{max-width:100%;height:auto;}" +
                "pre{white-space:pre-wrap;overflow-wrap:anywhere;} table{max-width:100%;}</style></head><body>" +
                content + "</body></html>";
            ContentWebView.NavigateToString(html);
        }

        private static string DetectImageMimeType(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 4) return null;
            if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
                return "image/png";
            if (bytes[0] == 0xFF && bytes[1] == 0xD8) return "image/jpeg";
            if (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46) return "image/gif";
            if (bytes.Length >= 12 && bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
                bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
                return "image/webp";
            return null;
        }

        private async void ContentWebView_NavigationCompleted(WebView sender, WebViewNavigationCompletedEventArgs args)
        {
            if (!args.IsSuccess) return;
            try
            {
                var heightText = await sender.InvokeScriptAsync("eval", new[] { "document.body.scrollHeight.toString()" });
                if (double.TryParse(heightText, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var height))
                    sender.Height = Math.Max(20, height + 8);
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Blog.Detail] WEBVIEW_SIZE_FAILED type={ex.GetType().Name}");
            }
        }

        private async void ReplyToBlog_Click(object sender, RoutedEventArgs e)
        {
            if (_isActionRunning || string.IsNullOrWhiteSpace(ReplyTextBox.Text)) return;
            await RunBlogActionAsync(async () =>
            {
                await ViewModel.ReplyAsync(ReplyTextBox.Text);
                ReplyTextBox.Text = string.Empty;
            }, "日志吐槽发送失败");
        }

        private void RelatedSubject_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is string subjectId && !string.IsNullOrWhiteSpace(subjectId))
                MainPage.RootPage?.NavigateToEpisodePage(subjectId, Frame);
        }

        private async void ReplyToBlogComment_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var reply = button?.DataContext as BlogReplyEntry;
            if (_isActionRunning || reply == null || !reply.CanReply) return;
            var input = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 96,
                PlaceholderText = "写下回复" };
            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(input);
            content.Children.Add(BangumiEmoji.CreatePicker(input));
            var dialog = new ContentDialog
            {
                Title = "回复 " + reply.UserName,
                Content = content,
                PrimaryButtonText = "发送",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };
            TimelineDialogStyle.Apply(dialog);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(input.Text)) return;
            await RunBlogActionAsync(() => ViewModel.ReplyAsync(input.Text, reply), "回复评论失败");
        }

        private async void EditBlogComment_Click(object sender, RoutedEventArgs e)
        {
            if (_isActionRunning || !(sender is Button button) || !(button.DataContext is BlogReplyEntry reply) || !reply.CanManage) return;
            _isActionRunning = true;
            string original;
            try { original = await Bangumi.Api.BangumiApi.BgmApi.GetBlogReplyEdit(_blogId, reply); }
            catch (Exception ex) { NotificationHelper.Notify(ex.Message, NotifyType.Error); return; }
            finally { _isActionRunning = false; }
            var input = new TextBox { Text = original, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120 };
            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(input);
            content.Children.Add(BangumiEmoji.CreatePicker(input));
            var dialog = new ContentDialog { Title = "编辑评论", Content = content, PrimaryButtonText = "保存", CloseButtonText = "取消", XamlRoot = XamlRoot };
            TimelineDialogStyle.Apply(dialog);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(input.Text)) return;
            await RunBlogActionAsync(async () => {
                await Bangumi.Api.BangumiApi.BgmApi.EditBlogReply(_blogId, reply, input.Text, ViewModel.Blog.FormHash);
                await ViewModel.LoadAsync(_blogId);
            }, "编辑评论失败");
        }

        private async void DeleteBlogComment_Click(object sender, RoutedEventArgs e)
        {
            if (_isActionRunning || !(sender is Button button) || !(button.DataContext is BlogReplyEntry reply) || !reply.CanManage) return;
            var dialog = new ContentDialog { Title = "删除评论", Content = "确定删除这条评论吗？", PrimaryButtonText = "删除", CloseButtonText = "取消", XamlRoot = XamlRoot };
            TimelineDialogStyle.Apply(dialog);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            await RunBlogActionAsync(async () => {
                await Bangumi.Api.BangumiApi.BgmApi.DeleteBlogReply(_blogId, reply);
                await ViewModel.LoadAsync(_blogId);
            }, "删除评论失败");
        }

        private async void BlogReaction_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.DataContext is PublicTimelineReaction reaction) || _isActionRunning)
                return;
            var blog = ViewModel.Blog;
            var reply = blog?.ArticleReaction?.LikeRelatedId == reaction.RelatedId
                ? blog.ArticleReaction
                : blog?.Replies?.FirstOrDefault(item => item.LikeRelatedId == reaction.RelatedId);
            if (reply == null) return;
            await RunBlogActionAsync(() => ViewModel.LikeReplyAsync(reply, reaction.Value), "表情操作失败");
        }

        private void AddBlogReaction_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var reply = button?.DataContext as BlogReplyEntry;
            if (button == null || reply == null || !reply.CanReact || _isActionRunning) return;
            var flyout = new MenuFlyout();
            var reactions = new[]
            {
                new[] { "\uE043", "0" }, new[] { "\uE03F", "79" }, new[] { "\uE026", "54" }, new[] { "\uE07C", "140" },
                new[] { "\uE02E", "62" }, new[] { "\uE06A", "122" }, new[] { "\uE058", "104" }, new[] { "\uE040", "80" },
                new[] { "\uE07D", "141" }, new[] { "\uE048", "88" }, new[] { "\uE045", "85" }, new[] { "\uE04A", "90" }
            };
            foreach (var reaction in reactions)
            {
                var item = new MenuFlyoutItem
                {
                    Text = reaction[0], Tag = reaction[1],
                    FontFamily = new Windows.UI.Xaml.Media.FontFamily("ms-appx:///Assets/Fonts/BgmV3_1.ttf#Bgm"),
                    FontSize = 20
                };
                item.Click += async (_, __) =>
                {
                    await RunBlogActionAsync(() => ViewModel.LikeReplyAsync(reply, (string)item.Tag), "表情操作失败");
                };
                flyout.Items.Add(item);
            }
            flyout.ShowAt(button);
        }

        private async Task RunBlogActionAsync(Func<Task> action, string failureTitle)
        {
            _isActionRunning = true;
            try
            {
                await action();
                _loadedBlogId = _blogId;
                await RenderBlogContentAsync();
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Blog.Action] FAILED operation={failureTitle} type={ex.GetType().Name}");
                NotificationHelper.Notify(ex.Message, NotifyType.Error);
            }
            finally { _isActionRunning = false; }
        }
    }
}

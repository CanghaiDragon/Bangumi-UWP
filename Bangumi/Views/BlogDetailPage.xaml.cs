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
        public BlogDetailViewModel ViewModel { get; } = new BlogDetailViewModel();
        private int _blogId;
        private int _loadedBlogId;
        private bool _isActionRunning;
        public bool IsLoading => ViewModel.IsLoading;

        public BlogDetailPage() => InitializeComponent();

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (!int.TryParse(e.Parameter?.ToString(), out _blogId) || _blogId <= 0)
            {
                NotificationHelper.Notify("日志编号无效。", NotifyType.Error);
                return;
            }
            await LoadAsync();
        }

        private async Task LoadAsync()
        {
            if (_loadedBlogId == _blogId) return;
            try
            {
                await ViewModel.LoadAsync(_blogId);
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
            await LoadAsync();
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

        private async void BlogReaction_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.DataContext is PublicTimelineReaction reaction) || _isActionRunning)
                return;
            await RunBlogActionAsync(() => ViewModel.LikeReplyAsync(reaction.RelatedId, reaction.Value), "表情操作失败");
        }

        private void AddBlogReaction_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.Tag is string floorId) || _isActionRunning) return;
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
                    Text = reaction[0], Tag = new[] { floorId, reaction[1] },
                    FontFamily = new Windows.UI.Xaml.Media.FontFamily("ms-appx:///Assets/Fonts/BgmV3_1.ttf#Bgm"),
                    FontSize = 20
                };
                item.Click += async (_, __) =>
                {
                    var values = (string[])item.Tag;
                    await RunBlogActionAsync(() => ViewModel.LikeReplyAsync(values[0], values[1]), "表情操作失败");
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

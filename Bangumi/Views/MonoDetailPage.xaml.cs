using Bangumi.Api;
using Bangumi.Api.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed class MonoDetailPageArgs
    {
        public int Id { get; set; }
        public bool IsCharacter { get; set; }
    }

    public sealed partial class MonoDetailPage : Page, IPageStatus
    {
        private Bangumi.Controls.PageShareBar PageShare;
        private MonoDetailPageArgs _args;
        private List<MonoRelatedPerson> _relatedCharacters = new List<MonoRelatedPerson>();
        private List<MonoRelatedSubject> _relatedSubjects = new List<MonoRelatedSubject>();
        private bool _subjectsWebsiteHasMore;
        private List<MonoComment> _comments = new List<MonoComment>();
        private bool? _isCollected;
        private bool _collectionBusy;
        public bool IsLoading { get; private set; }
        public MonoDetailPage()
        {
            InitializeComponent();
            PageShare = new Bangumi.Controls.PageShareBar(PageShareCommandBar);
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _args = e.Parameter as MonoDetailPageArgs;
            if (_args == null || _args.Id <= 0)
            {
                StatusText.Text = "人物编号无效。";
                return;
            }
            PageTitle.Text = _args.IsCharacter ? "角色" : "人物";
            PageShare.SetTarget("https://bgm.tv/" + (_args.IsCharacter ? "character/" : "person/") + _args.Id,
                _args.Id.ToString(), PageTitle.Text, PageTitle.Text);
            PeopleTitle.Text = _args.IsCharacter ? "配音演员" : "出演角色";
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(MonoDetailPage), LoadAsync);
        }

        public Task Refresh() => Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(MonoDetailPage), LoadAsync);

        private static async Task TraceMonoLoadAsync(string stage, Func<Task> operation)
        {
#if BANGUMI_DEBUG_OUTPUT
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Load] START stage={stage}");
            try
            {
                var task = operation();
                if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))) != task)
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Load] SLOW stage={stage} elapsed_ms={timer.ElapsedMilliseconds}");
                await task;
                // Individual loaders handle and log their own failures.
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Load] DONE stage={stage} elapsed_ms={timer.ElapsedMilliseconds}");
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Load] FAILED stage={stage} elapsed_ms={timer.ElapsedMilliseconds} type={ex.GetType().Name} hresult=0x{ex.HResult:X8}");
                throw;
            }
#else
            await operation();
#endif
        }

        private async Task LoadAsync()
        {
            if (_args == null || IsLoading) return;
            IsLoading = true;
            LoadingRing.IsActive = true;
            StatusText.Text = string.Empty;
            MainPage.RootPage?.PageStatusChanged();
            try
            {
                var detailTask = TraceMonoLoadAsync("detail", LoadDetailAsync);
                var subjectsTask = TraceMonoLoadAsync("subjects", LoadSubjectsAsync);
                var peopleTask = TraceMonoLoadAsync("people", LoadPeopleAsync);
                var commentsTask = TraceMonoLoadAsync("comments", LoadCommentsAsync);
                var collectionTask = TraceMonoLoadAsync("collection", LoadCollectionStatusAsync);
                await Task.WhenAll(detailTask, subjectsTask, peopleTask, commentsTask, collectionTask);
            }
            finally
            {
                IsLoading = false;
                LoadingRing.IsActive = false;
                MainPage.RootPage?.PageStatusChanged();
            }
        }

        private async Task LoadDetailAsync()
        {
            try
            {
                var item = await BangumiApi.BgmApi.MonoDetail(_args.Id, _args.IsCharacter);
                if (item == null) throw new InvalidOperationException("Empty detail response.");
                NameText.Text = WebUtility.HtmlDecode(item.Name ?? string.Empty);
                PageShare.SetTarget("https://bgm.tv/" + (_args.IsCharacter ? "character/" : "person/") + _args.Id,
                    _args.Id.ToString(), NameText.Text, PageTitle.Text);
                Portrait.Source = item.Images?.Large ?? item.Images?.Medium ?? item.Images?.Small;
                InfoText.Text = FormatInfobox(item.Infobox);
                SummaryText.Text = WebUtility.HtmlDecode(item.Summary ?? string.Empty);
                SummaryTitle.Visibility = string.IsNullOrWhiteSpace(SummaryText.Text) ? Visibility.Collapsed : Visibility.Visible;
            }
            catch (Exception ex)
            {
                StatusText.Text = "人物资料加载失败，请刷新重试。";
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Detail] LOAD_FAILED type={ex.GetType().Name} hresult=0x{ex.HResult:X8}");
            }
        }

        private async Task LoadSubjectsAsync()
        {
            try
            {
                var page = await BangumiApi.BgmApi.MonoSubjectsWithFallback(_args.Id, _args.IsCharacter);
                var items = page.Items;
                _relatedSubjects = items;
                _subjectsWebsiteHasMore = page.FromWebsite && page.HasMore && !_args.IsCharacter;
                SubjectsList.ItemsSource = items.Take(5).ToList();
                MoreSubjectsButton.Visibility = items.Count > 5 || _subjectsWebsiteHasMore ? Visibility.Visible : Visibility.Collapsed;
                SubjectsTitle.Text = "相关作品";
                SubjectsTitle.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            catch (Exception ex)
            {
                MoreSubjectsButton.Visibility = Visibility.Collapsed;
                SubjectsTitle.Text = "相关作品加载失败";
                SubjectsTitle.Visibility = Visibility.Visible;
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Subjects] LOAD_FAILED type={ex.GetType().Name}");
            }
        }

        private async Task LoadPeopleAsync()
        {
            try
            {
                var items = await BangumiApi.BgmApi.MonoPeople(_args.Id, _args.IsCharacter);
                _relatedCharacters = _args.IsCharacter ? new List<MonoRelatedPerson>() : items;
                PeopleList.ItemsSource = _args.IsCharacter ? items : items.Take(5).ToList();
                MoreCharactersButton.Visibility = !_args.IsCharacter && items.Count > 5 ? Visibility.Visible : Visibility.Collapsed;
                PeopleTitle.Text = _args.IsCharacter ? "配音演员" : "出演角色";
                PeopleTitle.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            catch (Exception ex)
            {
                MoreCharactersButton.Visibility = Visibility.Collapsed;
                PeopleTitle.Text = _args.IsCharacter ? "配音演员加载失败" : "出演角色加载失败";
                PeopleTitle.Visibility = Visibility.Visible;
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.People] LOAD_FAILED type={ex.GetType().Name}");
            }
        }

        private async Task LoadCollectionStatusAsync()
        {
            if (_collectionBusy) return;
            if (!BangumiApi.BgmOAuth.IsLogin)
            {
                _isCollected = null;
                CollectionButton.Content = "登录后收藏";
                CollectionButton.IsEnabled = true;
                CollectionStatusText.Text = string.Empty;
                return;
            }
            _collectionBusy = true;
            CollectionButton.IsEnabled = false;
            CollectionButton.Content = "读取收藏状态…";
            CollectionStatusText.Text = string.Empty;
            try
            {
                _isCollected = await BangumiApi.BgmApi.MonoIsCollected(_args.Id, _args.IsCharacter);
                CollectionButton.Content = _isCollected.Value ? "取消收藏" : "收藏";
                CollectionButton.IsEnabled = true;
            }
            catch (Exception ex)
            {
                _isCollected = null;
                CollectionButton.Content = "收藏状态未知";
                CollectionStatusText.Text = "请检查网站登录状态并刷新。";
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Collection] STATUS_FAILED type={ex.GetType().Name}");
            }
            finally { _collectionBusy = false; }
        }

        private async void CollectionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_collectionBusy) return;
            if (!BangumiApi.BgmOAuth.IsLogin)
            {
                await MainPage.RootPage.ShowLoginDialogAsync();
                await LoadCollectionStatusAsync();
                return;
            }
            if (!_isCollected.HasValue) return;
            var target = !_isCollected.Value;
            _collectionBusy = true;
            CollectionButton.IsEnabled = false;
            CollectionStatusText.Text = target ? "正在收藏…" : "正在取消收藏…";
            try
            {
                _isCollected = await BangumiApi.BgmApi.SetMonoCollected(_args.Id, _args.IsCharacter, target);
                CollectionButton.Content = _isCollected.Value ? "取消收藏" : "收藏";
                CollectionButton.IsEnabled = true;
                CollectionStatusText.Text = _isCollected.Value ? "已收藏" : "已取消收藏";
            }
            catch (Exception ex)
            {
                _isCollected = null;
                CollectionButton.Content = "收藏状态未知";
                CollectionStatusText.Text = "操作未能确认，请刷新后重试。";
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Collection] ACTION_FAILED type={ex.GetType().Name}");
            }
            finally { _collectionBusy = false; }
        }

        private async Task LoadCommentsAsync()
        {
            CommentsStatus.Text = "正在加载吐槽…";
            try
            {
                _comments = await BangumiApi.BgmApi.MonoComments(_args.Id, _args.IsCharacter);
                CommentsList.ItemsSource = _comments.Take(5).ToList();
                CommentsStatus.Text = _comments.Count == 0 ? "暂无吐槽" : string.Empty;
                MoreCommentsButton.Visibility = _comments.Count > 5 || _comments.Any(comment => comment.Replies.Count > 0)
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                CommentsStatus.Text = "吐槽加载失败，请刷新重试。";
                MoreCommentsButton.Visibility = Visibility.Collapsed;
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Comments] LOAD_FAILED type={ex.GetType().Name}");
            }
        }

        private async void EditComment_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is MonoComment comment)
                await MonoCommentActions.EditAsync(this, _args.Id, _args.IsCharacter, comment, LoadCommentsAsync);
        }

        private async void DeleteComment_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is MonoComment comment)
                await MonoCommentActions.DeleteAsync(this, _args.Id, _args.IsCharacter, comment, LoadCommentsAsync);
        }

        private void MoreComments_Click(object sender, RoutedEventArgs e)
        {
            if (_comments.Count > 0) Frame.Navigate(typeof(MonoCommentsPage), new MonoCommentsPageArgs { Items = _comments, Id = _args.Id, IsCharacter = _args.IsCharacter });
        }

        private static string FormatInfobox(JsonElement infobox)
        {
            if (infobox.ValueKind != JsonValueKind.Array) return string.Empty;
            var lines = new List<string>();
            foreach (var item in infobox.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("key", out var key) ||
                    !item.TryGetProperty("value", out var value)) continue;
                var label = key.ValueKind == JsonValueKind.String ? key.GetString() : string.Empty;
                var text = InfoboxValue(value);
                if (!string.IsNullOrWhiteSpace(label) && !string.IsNullOrWhiteSpace(text))
                    lines.Add(WebUtility.HtmlDecode(label) + "：" + WebUtility.HtmlDecode(text));
            }
            return string.Join(Environment.NewLine, lines);
        }

        private static string InfoboxValue(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.String) return value.GetString();
            if (value.ValueKind == JsonValueKind.Number) return value.ToString();
            if (value.ValueKind == JsonValueKind.Array)
                return string.Join("、", value.EnumerateArray().Select(InfoboxValue).Where(text => !string.IsNullOrWhiteSpace(text)));
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("v", out var nested)) return InfoboxValue(nested);
            return string.Empty;
        }

        private void MoreCharacters_Click(object sender, RoutedEventArgs e)
        {
            if (_relatedCharacters.Count > 5)
                Frame.Navigate(typeof(MonoCharactersPage), _relatedCharacters);
        }

        private void MoreSubjects_Click(object sender, RoutedEventArgs e)
        {
            if (_relatedSubjects.Count > 5 || _subjectsWebsiteHasMore)
                Frame.Navigate(typeof(MonoSubjectsPage), new MonoSubjectsPageArgs
                { Items = _relatedSubjects, PersonId = _args.Id, WebsiteHasMore = _subjectsWebsiteHasMore });
        }

        private void Subject_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is MonoRelatedSubject item && item.Id > 0)
                MainPage.RootPage?.NavigateToEpisodePage(item.Id.ToString(), Frame);
        }

        private void Person_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is MonoRelatedPerson item && item.Id > 0)
                Frame.Navigate(typeof(MonoDetailPage), new MonoDetailPageArgs { Id = item.Id, IsCharacter = !_args.IsCharacter });
        }
    }
}

using Bangumi.Api;
using Bangumi.Api.Models;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed class MonoSubjectsPageArgs
    {
        public IReadOnlyList<MonoRelatedSubject> Items { get; set; }
        public int PersonId { get; set; }
        public bool WebsiteHasMore { get; set; }
    }

    public sealed partial class MonoSubjectsPage : Page
    {
        private const int BatchSize = 20;
        private readonly ObservableCollection<MonoRelatedSubject> _displayed = new ObservableCollection<MonoRelatedSubject>();
        private readonly List<MonoRelatedSubject> _items = new List<MonoRelatedSubject>();
        private int _personId;
        private int _websitePage = 1;
        private bool _websiteHasMore;
        private bool _loading;

        public MonoSubjectsPage() => InitializeComponent();

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            var args = e.Parameter as MonoSubjectsPageArgs;
            _items.Clear();
            if (args?.Items != null) _items.AddRange(args.Items);
            _personId = args?.PersonId ?? 0;
            _websitePage = 1;
            _websiteHasMore = args?.WebsiteHasMore == true;
            _displayed.Clear();
            SubjectsList.ItemsSource = _displayed;
            AddBatch();
        }

        private void AddBatch()
        {
            var end = System.Math.Min(_items.Count, _displayed.Count + BatchSize);
            while (_displayed.Count < end) _displayed.Add(_items[_displayed.Count]);
            MoreButton.Visibility = _displayed.Count < _items.Count || _websiteHasMore ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            if (_displayed.Count < _items.Count) { AddBatch(); return; }
            if (!_websiteHasMore || _personId <= 0) return;
            _loading = true;
            MoreButton.IsEnabled = false;
            try
            {
                var page = await BangumiApi.BgmApi.MonoWebsiteSubjectsPage(_personId, _websitePage + 1);
                var existing = new HashSet<int>(_items.Select(item => item.Id));
                _items.AddRange(page.Items.Where(item => existing.Add(item.Id)));
                _websitePage++;
                _websiteHasMore = page.HasMore;
                AddBatch();
            }
            catch (System.Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Website.Works] PAGE_FAILED type={ex.GetType().Name}");
                MoreButton.Content = "加载失败，点击重试";
            }
            finally { _loading = false; MoreButton.IsEnabled = true; }
        }

        private void Subject_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is MonoRelatedSubject subject && subject.Id > 0)
                MainPage.RootPage?.NavigateToEpisodePage(subject.Id.ToString(), Frame);
        }
    }
}

using Bangumi.Api;
using Bangumi.Api.Models;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed partial class MyMonoPage : Page, IPageStatus
    {
        private const int WebsitePageSize = 44;
        private sealed class ListState
        {
            public ObservableCollection<UserMonoItem> Items { get; } = new ObservableCollection<UserMonoItem>();
            public int Page;
            public bool Loaded;
            public bool HasMore;
            public bool Loading;
            public string Error;
        }

        private readonly ListState _characters = new ListState();
        private readonly ListState _persons = new ListState();
        private string _userId;
        private bool _ready;
        private ListState Current => CategorySelector.SelectedIndex == 1 ? _persons : _characters;
        public bool IsLoading => _characters.Loading || _persons.Loading;

        public MyMonoPage()
        {
            InitializeComponent();
            if ((Application.Current as App)?.UseModernControls == true)
            {
                MonoGrid.ItemContainerStyle = (Style)Application.Current.Resources["ModernGridItemStyle"];
            }
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (!BangumiApi.BgmOAuth.IsLogin || BangumiApi.BgmOAuth.MyToken == null)
            {
                StatusText.Text = "请先登录后查看收藏。";
                return;
            }
            _ready = true;
            CategorySelector.SelectedIndex = 0;
            ShowCurrent();
            await LoadAsync(_characters, true, false);
        }

        public Task Refresh() => _ready ? LoadAsync(Current, ReferenceEquals(Current, _characters), true) : Task.CompletedTask;

        private async void CategorySelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready) return;
            var state = Current;
            ShowCurrent();
            if (!state.Loaded) await LoadAsync(state, ReferenceEquals(state, _characters), false);
        }

        private async Task LoadAsync(ListState state, bool isCharacter, bool refresh)
        {
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(MyMonoPage), () => LoadCoreAsync(state, isCharacter, refresh));
        }

        private async Task LoadCoreAsync(ListState state, bool isCharacter, bool refresh)
        {
            if (state.Loading || !_ready || (!refresh && state.Loaded && !state.HasMore)) return;
            state.Loading = true;
            state.Error = null;
            ShowCurrent();
            MainPage.RootPage?.PageStatusChanged();
            try
            {
                if (string.IsNullOrWhiteSpace(_userId))
                {
                    var user = await BangumiApi.BgmApi.User();
                    if (string.IsNullOrWhiteSpace(user?.UserName))
                        throw new InvalidOperationException("Unable to resolve the current username.");
                    _userId = user.UserName;
                }
                var page = refresh ? 1 : state.Page + 1;
                var items = await BangumiApi.BgmApi.UserMono(_userId, isCharacter, page);
                if (refresh) state.Items.Clear();
                var added = 0;
                foreach (var item in items)
                {
                    if (state.Items.Any(existing => existing.Id == item.Id)) continue;
                    state.Items.Add(item);
                    added++;
                }
                state.Page = page;
                state.Loaded = true;
                state.HasMore = items.Count >= WebsitePageSize && added > 0;
            }
            catch (Exception ex)
            {
                state.Error = "加载失败，请刷新重试。";
                Bangumi.Api.Common.DebugOutput.WriteLine($"[MyMono] LOAD_FAILED type={ex.GetType().Name}");
            }
            finally
            {
                state.Loading = false;
                ShowCurrent();
                MainPage.RootPage?.PageStatusChanged();
            }
        }

        private void ShowCurrent()
        {
            var state = Current;
            MonoGrid.ItemsSource = state.Items;
            LoadingRing.IsActive = state.Loading;
            MoreButton.IsEnabled = !state.Loading;
            MoreButton.Visibility = state.HasMore ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = state.Error ?? (state.Loading ? "正在加载…" : state.Loaded && state.Items.Count == 0 ? "暂无收藏" : string.Empty);
        }

        private async void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            var state = Current;
            await LoadAsync(state, ReferenceEquals(state, _characters), false);
        }

        private void MonoGrid_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is UserMonoItem item && item.Id > 0)
                Frame.Navigate(typeof(MonoDetailPage), new MonoDetailPageArgs { Id = item.Id, IsCharacter = item.IsCharacter });
        }
    }
}

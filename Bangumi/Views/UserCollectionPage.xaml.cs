using Bangumi.Api.Models;
using Bangumi.Networking;
using Bangumi.ViewModels;
using System;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed partial class UserCollectionPage : Page, IPageStatus
    {
        public UserCollectionViewModel ViewModel { get; } = new UserCollectionViewModel();
        private bool _initialized;
        public bool IsLoading => ViewModel.IsLoading;

        public UserCollectionPage()
        {
            InitializeComponent();
            if ((Application.Current as App)?.UseModernControls == true)
            {
                MyGridView.ItemContainerStyle = (Style)Application.Current.Resources["ModernGridItemStyle"];
            }
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (e.Parameter is User user && !_initialized)
            {
                _initialized = true;
                await PageLoadDeadline.RunAsync(nameof(UserCollectionPage), () => ViewModel.InitializeAsync(user));
                UpdateZoomedOutItems();
            }
        }

        public Task Refresh() => PageLoadDeadline.RunAsync(nameof(UserCollectionPage), ViewModel.RefreshAsync);

        private void UpdateZoomedOutItems()
        {
            if (ViewModel.IsDetailView)
            {
                ZoomedOutListView.ItemsSource = ViewModel.PageNumbers;
                ZoomedOutListView.ItemTemplate = (DataTemplate)Resources["PageNumberTemplate"];
            }
            else
            {
                ZoomedOutListView.ItemsSource = cvsGroups.View.CollectionGroups;
                ZoomedOutListView.ItemTemplate = (DataTemplate)Resources["ZoomedOutGroupTemplate"];
            }
        }

        private void GridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is SubjectBaseE subject)
                MainPage.RootPage?.NavigateToEpisodePage(subject.SubjectId, Frame);
        }

        private async void CollectionGroupAction_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is CollectionStatusType status)
            {
                await ViewModel.ToggleGroupViewAsync(status);
                UpdateZoomedOutItems();
                MainPage.RootPage?.PageStatusChanged();
            }
        }

        private void CollectionGroupAction_Tapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

        private void PageSelectionRow_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (ViewModel.IsDetailView) CollectionSemanticZoom.IsZoomedInViewActive = false;
        }

        private async void CollectionSemanticZoom_ViewChangeStarted(object sender, SemanticZoomViewChangedEventArgs e)
        {
            if (e.IsSourceZoomedInView || !ViewModel.IsDetailView) return;
            var pageNumber = e.SourceItem?.Item is int sourcePage
                ? sourcePage
                : ZoomedOutListView.SelectedItem is int selectedPage ? selectedPage : 0;
            if (pageNumber < 1 || pageNumber > ViewModel.PageCount) return;

            var firstItem = ViewModel.PagedSubjectCollection.Count > 0
                ? ViewModel.PagedSubjectCollection[0].Items?.Count > 0 ? ViewModel.PagedSubjectCollection[0].Items[0] : null
                : null;
            if (firstItem != null && e.DestinationItem != null) e.DestinationItem.Item = firstItem;
            await ViewModel.GoToPageAsync(pageNumber);
            MainPage.RootPage?.PageStatusChanged();
        }

        private async void PreviousPage_Click(object sender, RoutedEventArgs e) => await ViewModel.ChangePageAsync(-1);
        private async void NextPage_Click(object sender, RoutedEventArgs e) => await ViewModel.ChangePageAsync(1);

        private async void DirectGoToPage_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(DirectPageNumberTextBox.Text, out var page) || page < 1 || page > ViewModel.PageCount)
            {
                DirectPageNumberTextBox.SelectAll();
                DirectPageNumberTextBox.Focus(FocusState.Programmatic);
                return;
            }
            await ViewModel.GoToPageAsync(page);
            DirectPageNumberTextBox.Text = string.Empty;
        }

        private async void DetailSearchBox_TextChanged(object sender, TextChangedEventArgs e) => await ApplyDetailOptionsAsync();
        private async void DetailOptions_SelectionChanged(object sender, SelectionChangedEventArgs e) => await ApplyDetailOptionsAsync();

        private async Task ApplyDetailOptionsAsync()
        {
            if (DetailSearchBox == null || DetailFilterComboBox == null || DetailSortComboBox == null) return;
            await ViewModel.ApplyDetailOptionsAsync(DetailSearchBox.Text, DetailFilterComboBox.SelectedIndex, DetailSortComboBox.SelectedIndex);
        }
    }
}

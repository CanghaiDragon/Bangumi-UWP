using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.ViewModels;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Windows.Devices.Input;
using Windows.UI.Input;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Animation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace Bangumi.Views
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class CollectionPage : Page, IPageStatus
    {
        public CollectionViewModel ViewModel { get; } = new CollectionViewModel();

        public bool IsLoading => ViewModel.IsLoading;

        public async Task Refresh()
        {
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(CollectionPage), ViewModel.PopulateSubjectCollectionAsync);
        }

        public CollectionPage()
        {
            InitializeComponent();
            if ((Application.Current as App)?.UseModernControls == true)
            {
                MyGridView.ItemContainerStyle = (Style)Application.Current.Resources["ModernGridItemStyle"];
            }
        }

        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            if (!BangumiApi.BgmOAuth.IsLogin)
            {
                await MainPage.RootPage.ShowLoginDialogAsync();
                return;
            }
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(CollectionPage), async () =>
            {
                if (ViewModel.SubjectCollection.Count == 0 && !ViewModel.IsLoading)
                {
                    ViewModel.PopulateSubjectCollectionFromCache();
                    await ViewModel.PopulateSubjectCollectionAsync();
                }
                UpdateZoomedOutItems();
            });
        }

        private void UpdateZoomedOutItems()
        {
            if (ViewModel.IsDetailView)
            {
                ZoomedOutListView.ItemsSource = ViewModel.PageNumbers;
                ZoomedOutListView.ItemTemplate = (DataTemplate)Resources["PageNumberZoomedOutTemplate"];
            }
            else
            {
                ZoomedOutListView.ItemsSource = cvsGroups.View.CollectionGroups;
                ZoomedOutListView.ItemTemplate = (DataTemplate)Resources["ZoomedOutTemplate"];
            }
        }

        private void GridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var selectedItem = (SubjectBaseE)e.ClickedItem;
            MainPage.RootPage?.NavigateToEpisodePage(selectedItem.SubjectId, Frame);
        }

        private async void PreviousPage_Click(object sender, RoutedEventArgs e) => await ViewModel.ChangePageAsync(-1);

        private async void NextPage_Click(object sender, RoutedEventArgs e) => await ViewModel.ChangePageAsync(1);

        private async void DirectGoToPage_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(DirectPageNumberTextBox.Text, out var pageNumber) || pageNumber < 1 || pageNumber > ViewModel.PageCount)
            {
                DirectPageNumberTextBox.SelectAll();
                DirectPageNumberTextBox.Focus(FocusState.Programmatic);
                return;
            }
            await ViewModel.GoToPageAsync(pageNumber);
            DirectPageNumberTextBox.Text = string.Empty;
            MainPage.RootPage.PageStatusChanged();
        }

        private async void CollectionSemanticZoom_ViewChangeStarted(object sender, SemanticZoomViewChangedEventArgs e)
        {
            var sourceItem = e.SourceItem?.Item;
            if (e.IsSourceZoomedInView || !ViewModel.IsDetailView) return;

            var pageNumber = sourceItem is int sourcePageNumber
                ? sourcePageNumber
                : ZoomedOutListView.SelectedItem is int selectedPageNumber ? selectedPageNumber : 0;
            if (pageNumber < 1 || pageNumber > ViewModel.PageCount)
            {
                return;
            }

            var visibleCollection = ViewModel.PagedSubjectCollection.Count == 0 ? null : ViewModel.PagedSubjectCollection[0];
            var firstVisibleItem = visibleCollection?.Items?.Count > 0 ? visibleCollection.Items[0] : null;
            if (firstVisibleItem != null && e.DestinationItem != null)
                e.DestinationItem.Item = firstVisibleItem;

            var pageNavigation = ViewModel.GoToPageAsync(pageNumber);
            await pageNavigation;
            MainPage.RootPage.PageStatusChanged();
        }

        private void PageSelectionRow_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (ViewModel.IsDetailView)
                CollectionSemanticZoom.IsZoomedInViewActive = false;
        }

        private void CollectionGroupAction_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
        }

        private async void DetailSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            await ApplyDetailOptionsAsync();
        }

        private async void DetailOptions_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            await ApplyDetailOptionsAsync();
        }

        private async Task ApplyDetailOptionsAsync()
        {
            if (!ViewModel.IsDetailView || DetailSearchBox == null || DetailFilterComboBox == null || DetailSortComboBox == null)
            {
                return;
            }

            await ViewModel.ApplyDetailOptionsAsync(
                DetailSearchBox.Text,
                DetailFilterComboBox.SelectedIndex,
                DetailSortComboBox.SelectedIndex);
        }

        private async void CollectionGroupAction_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is CollectionStatusType status)
            {
                await ViewModel.ToggleGroupViewAsync(status);
                UpdateZoomedOutItems();
                MainPage.RootPage.PageStatusChanged();
            }
        }

        public void ReturnToGroups()
        {
            if (!ViewModel.IsDetailView) return;
            ViewModel.ReturnToGroups();
            UpdateZoomedOutItems();
            MainPage.RootPage.PageStatusChanged();
        }

        public bool ReturnFromPageSelection()
        {
            if (!ViewModel.IsDetailView || CollectionSemanticZoom.IsZoomedInViewActive) return false;
            CollectionSemanticZoom.IsZoomedInViewActive = true;
            return true;
        }

        // 更新条目收藏状态
        private async void UpdateCollectionStatusMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuFlyoutItem item)
            {
                var sub = item.DataContext as SubjectBaseE;
                switch (item.Tag)
                {
                    case "Wish":
                        await ViewModel.UpdateCollectionStatus(sub, CollectionStatusType.Wish);
                        break;
                    case "Collect":
                        await ViewModel.UpdateCollectionStatus(sub, CollectionStatusType.Collect);
                        break;
                    case "Doing":
                        await ViewModel.UpdateCollectionStatus(sub, CollectionStatusType.Do);
                        break;
                    case "OnHold":
                        await ViewModel.UpdateCollectionStatus(sub, CollectionStatusType.OnHold);
                        break;
                    case "Dropped":
                        await ViewModel.UpdateCollectionStatus(sub, CollectionStatusType.Dropped);
                        break;
                    default:
                        break;
                }
            }
        }

        // 鼠标右键弹出菜单
        private void GridView_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if (BangumiApi.BgmOAuth.IsLogin
                && !ViewModel.IsLoading
                && e.PointerDeviceType == PointerDeviceType.Mouse)
            {
                FrameworkElement element = e.OriginalSource switch
                {
                    GridViewItem item => item.ContentTemplateRoot as FrameworkElement,
                    FrameworkElement el => el,
                    _ => null
                };
                if (element != null && element.DataContext is SubjectBaseE)
                {
                    e.Handled = true;
                    SetMenuFlyoutByType();
                    CollectionMenuFlyout.ShowAt(element, e.GetPosition(element));
                }
            }
        }

        // 触摸长按弹出菜单
        private void ItemRelativePanel_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (BangumiApi.BgmOAuth.IsLogin
                && !ViewModel.IsLoading
                && e.HoldingState == HoldingState.Started)
            {
                e.Handled = true;
                SetMenuFlyoutByType();
                CollectionMenuFlyout.ShowAt((FrameworkElement)sender, e.GetPosition((FrameworkElement)sender));
            }
        }

        // 根据作品类别调整菜单文字
        private void SetMenuFlyoutByType()
        {
            switch (TypeCombobox.SelectedIndex)
            {
                case 1:
                    WishMenuFlyoutItem.Text = "想读";
                    CollectMenuFlyoutItem.Text = "读过";
                    DoingMenuFlyoutItem.Text = "在读";
                    break;
                case 2:
                    WishMenuFlyoutItem.Text = "想听";
                    CollectMenuFlyoutItem.Text = "听过";
                    DoingMenuFlyoutItem.Text = "在听";
                    break;
                case 3:
                    WishMenuFlyoutItem.Text = "想玩";
                    CollectMenuFlyoutItem.Text = "玩过";
                    DoingMenuFlyoutItem.Text = "在玩";
                    break;
                case 0:
                case 4:
                    WishMenuFlyoutItem.Text = "想看";
                    CollectMenuFlyoutItem.Text = "看过";
                    DoingMenuFlyoutItem.Text = "在看";
                    break;
                default:
                    WishMenuFlyoutItem.Text = "想做";
                    CollectMenuFlyoutItem.Text = "做过";
                    DoingMenuFlyoutItem.Text = "在做";
                    break;
            }
        }

    }
}

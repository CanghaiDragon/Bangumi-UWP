using Bangumi.Helper;
using Bangumi.Controls;
using Bangumi.Api.Models;
using System.ComponentModel;
using Bangumi.ViewModels;
using System;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace Bangumi.Views
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class EpisodePage : Page, IPageStatus
    {
        private Windows.UI.Xaml.Controls.Primitives.FlyoutBase _modernShareFlyout;
        private readonly EpisodeDetailsPreview _detailsPreview = new EpisodeDetailsPreview();
        private ContentControl _previewHost;
        public EpisodeViewModel ViewModel { get; private set; } = new EpisodeViewModel();

        public bool IsLoading => ViewModel.IsLoading;

        public async Task Refresh()
        {
            if (string.IsNullOrEmpty(ViewModel.SubjectId))
            {
                return;
            }
            await LoadDetailsWithDeadlineAsync();
        }

        private Task LoadDetailsWithDeadlineAsync()
        {
            var id = ViewModel.SubjectId;
            var generation = -1;
            return Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(EpisodePage), async () =>
            {
                var task = ViewModel.LoadDetails();
                generation = ViewModel.LoadGeneration;
                await task;
            }, () => ViewModel.TimeoutLoadIfCurrent(generation, id));
        }

        public EpisodePage()
        {
            InitializeComponent();
            _detailsPreview.ViewModel = ViewModel;
            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
            AttachDetailsPreview();
            if ((Application.Current as App)?.UseModernControls == true)
            {
                // The built-in Flyout property makes AppBarButton reserve space for a chevron.
                _modernShareFlyout = ShareButton.Flyout;
                ShareButton.Flyout = null;
                ShareButton.Click += ModernShareButton_Click;
                var buttonStyle = (Style)Resources["ModernCommandBarButtonStyle"];
                foreach (var command in MyCommandBar.PrimaryCommands)
                {
                    if (command is AppBarButton button)
                    {
                        button.Style = buttonStyle;
                    }
                }
            }
            else if (Application.Current is App app && !app.UseClassicControls)
            {
                foreach (var command in MyCommandBar.PrimaryCommands)
                    if (command is AppBarButton button) button.CornerRadius = new CornerRadius(4);
            }
        }

        private void ViewModel_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ViewModel.SubjectType)) AttachDetailsPreview();
        }

        private void AttachDetailsPreview()
        {
            ContentControl host;
            switch (ViewModel.SubjectType)
            {
                case SubjectType.Anime:
                case SubjectType.Real: host = MyAnimeEpisode.PreviewHost; break;
                case SubjectType.Book: host = MyBookChapter.PreviewHost; break;
                case SubjectType.Music: host = MyMusicDisk.PreviewHost; break;
                case SubjectType.Game: host = MyGameSubject.PreviewHost; break;
                default: host = null; break;
            }
            if (ReferenceEquals(host, _previewHost)) return;
            if (_previewHost != null) _previewHost.Content = null;
            _previewHost = host;
            if (_previewHost != null) _previewHost.Content = _detailsPreview;
        }

        private void ModernShareButton_Click(object sender, RoutedEventArgs e)
        {
            _modernShareFlyout?.ShowAt(ShareButton);
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (MainPage.RootPage?.IsRightContentFrame(Frame) != true)
                MainPage.RootPage?.SelectPlaceholderItem("章节");

            if (int.TryParse(e.Parameter.ToString(), out _))
            {
                ViewModel.SubjectId = e.Parameter.ToString();
                ViewModel.InitViewModel();
                await LoadDetailsWithDeadlineAsync();
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            if (e.SourcePageType != typeof(DetailPage)) ViewModel.CancelPendingLoads();
            base.OnNavigatedFrom(e);
        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {

        }

        private void NavigateToDetailPage_Click(object sender, RoutedEventArgs e)
        {
            MainPage.RootPage?.NavigateToDetailPage(ViewModel.Detail);
        }

        private void ShareMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuFlyoutItem item)
            {
                DataPackage dataPackage = new DataPackage();
                dataPackage.RequestedOperation = DataPackageOperation.Copy;
                dataPackage.Properties.Title = ViewModel.Name;
                dataPackage.Properties.Description = "——分享自 Bangumi UWP";
                switch (item.Tag)
                {
                    case "link":
                        dataPackage.SetText($"https://bgm.tv/subject/{ViewModel.SubjectId}");
                        Clipboard.SetContent(dataPackage);
                        NotificationHelper.Notify("条目链接已复制到剪贴板");
                        break;
                    case "id":
                        dataPackage.SetText(ViewModel.SubjectId);
                        Clipboard.SetContent(dataPackage);
                        NotificationHelper.Notify("条目ID已复制到剪贴板");
                        break;
                    case "system":
                        dataPackage.SetWebLink(new Uri($"https://bgm.tv/subject/{ViewModel.SubjectId}"));
                        var dataTransferManager = DataTransferManager.GetForCurrentView();
                        dataTransferManager.DataRequested += (s, args) =>
                          {
                              DataRequest request = args.Request;
                              request.Data = dataPackage;
                          };
                        DataTransferManager.ShowShareUI();
                        break;
                    default:
                        break;
                }
            }
        }

        private async void LaunchWebPage_Click(object sender, RoutedEventArgs e)
        {
            await Launcher.LaunchUriAsync(new Uri($"https://bgm.tv/subject/{ViewModel.SubjectId}"));
        }
    }
}

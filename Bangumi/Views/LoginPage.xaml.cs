using Bangumi.Api;
using Bangumi.Api.Services;
using Bangumi.ContentDialogs;
using Bangumi.Networking;
using System;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace Bangumi.Views
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class LoginPage : Page
    {
        public LoginPage()
        {
            InitializeComponent();
        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (e?.Parameter is string uri)
            {
                await PageLoadDeadline.RunAsync(nameof(LoginPage), async () =>
                {
                    if (!Uri.TryCreate(uri, UriKind.Absolute, out var imageUri)) return;
                    if (imageUri.Scheme == Uri.UriSchemeHttp || imageUri.Scheme == Uri.UriSchemeHttps)
                        WelcomeImage.Source = await NetworkImageLoader.LoadBitmapAsync(imageUri);
                    else
                        WelcomeImage.Source = new BitmapImage { UriSource = imageUri };
                });
            }
        }

        private async void LoginButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new LoginDialog();
            dialog.LoginCompleted += (s, args) =>
            {
                if (Frame != null && Frame.CurrentSourcePageType != typeof(MainPage))
                    Frame.Navigate(typeof(MainPage));
            };
            await dialog.ShowAsync();
        }

        private void EnterButton_Click(object sender, RoutedEventArgs e)
        {
            this.Frame.Navigate(typeof(MainPage), null, new DrillInNavigationTransitionInfo());
        }

    }
}

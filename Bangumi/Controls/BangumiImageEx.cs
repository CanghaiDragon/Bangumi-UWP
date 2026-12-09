using Bangumi.Networking;
using Bangumi.Helper;
using Microsoft.Toolkit.Uwp.UI.Controls;
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Media;

namespace Bangumi.Controls
{
    /// <summary>ImageEx that uses the selected Bangumi transport for remote images.</summary>
    public sealed class BangumiImageEx : ImageEx
    {
        public BangumiImageEx()
        {
            // Keep the Toolkit ImageEx template when using this transport-aware subclass.
            DefaultStyleKey = typeof(ImageEx);
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        protected override async Task<ImageSource> ProvideCachedResourceAsync(Uri imageUri, CancellationToken token)
        {
            if (!SelectedNetworkTransport.IsEchEnabled)
                return await base.ProvideCachedResourceAsync(imageUri, token);

            return await NetworkImageLoader.LoadBitmapAsync(imageUri, token);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            SettingHelper.BangumiNetworkModeChanged -= OnBangumiNetworkModeChanged;
            SettingHelper.BangumiNetworkModeChanged += OnBangumiNetworkModeChanged;
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            SettingHelper.BangumiNetworkModeChanged -= OnBangumiNetworkModeChanged;
        }

        private void OnBangumiNetworkModeChanged(object sender, EventArgs e)
        {
            var uriSource = (Source as BitmapImage)?.UriSource;
            if (uriSource == null)
                return;

            Source = null;
            Source = new BitmapImage { UriSource = uriSource };
        }
    }
}

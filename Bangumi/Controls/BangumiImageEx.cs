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
        public static readonly DependencyProperty ForceSelectedTransportProperty = DependencyProperty.Register(
            nameof(ForceSelectedTransport), typeof(bool), typeof(BangumiImageEx), new PropertyMetadata(false));
        public static readonly DependencyProperty DiagnosticTagProperty = DependencyProperty.Register(
            nameof(DiagnosticTag), typeof(string), typeof(BangumiImageEx), new PropertyMetadata(string.Empty));

        public bool ForceSelectedTransport
        {
            get => (bool)GetValue(ForceSelectedTransportProperty);
            set => SetValue(ForceSelectedTransportProperty, value);
        }

        public string DiagnosticTag
        {
            get => (string)GetValue(DiagnosticTagProperty);
            set => SetValue(DiagnosticTagProperty, value);
        }

        public BangumiImageEx()
        {
            // Keep the Toolkit ImageEx template when using this transport-aware subclass.
            DefaultStyleKey = typeof(ImageEx);
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        protected override async Task<ImageSource> ProvideCachedResourceAsync(Uri imageUri, CancellationToken token)
        {
            var route = ForceSelectedTransport
                ? imageUri != null && imageUri.IsAbsoluteUri &&
                    (imageUri.Scheme == Uri.UriSchemeHttp || imageUri.Scheme == Uri.UriSchemeHttps)
                    ? "forced-selected"
                    : imageUri != null && imageUri.IsAbsoluteUri &&
                        (imageUri.Scheme == "ms-appx" || imageUri.Scheme == "ms-appdata")
                        ? "local-resource"
                        : "invalid-source"
                : SelectedNetworkTransport.IsEchEnabled ? "shared-selected" : "system-imageex";
            LogRoute(imageUri, route);

            if (ForceSelectedTransport)
            {
                if (imageUri == null || !imageUri.IsAbsoluteUri)
                    return null;

                if (imageUri.Scheme == Uri.UriSchemeHttp || imageUri.Scheme == Uri.UriSchemeHttps)
                    return await NetworkImageLoader.LoadBitmapViaSelectedTransportAsync(imageUri, token, DiagnosticTag);

                // App packaged placeholders are local resources and must bypass the network transport.
                if (imageUri.Scheme == "ms-appx" || imageUri.Scheme == "ms-appdata")
                    return await base.ProvideCachedResourceAsync(imageUri, token);

                return null;
            }

            if (!SelectedNetworkTransport.IsEchEnabled)
                return await base.ProvideCachedResourceAsync(imageUri, token);

            return await NetworkImageLoader.LoadBitmapAsync(imageUri, token, DiagnosticTag);
        }

        private void LogRoute(Uri uri, string route)
        {
            if (string.IsNullOrWhiteSpace(DiagnosticTag)) return;
            var scheme = uri != null && uri.IsAbsoluteUri ? uri.Scheme : "relative";
            var host = uri != null && uri.IsAbsoluteUri ? uri.Host : string.Empty;
            System.Diagnostics.Debug.WriteLine($"[{DiagnosticTag}] ROUTE route={route} scheme={scheme} host={host}");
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
            if (ForceSelectedTransport) return;
            var uriSource = (Source as BitmapImage)?.UriSource;
            if (uriSource == null)
                return;

            Source = null;
            Source = new BitmapImage { UriSource = uriSource };
        }
    }
}

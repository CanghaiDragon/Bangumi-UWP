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
    /// <summary>ImageEx that uses the selected Bangumi transport for remote images in both network modes.</summary>
    public sealed class BangumiImageEx : ImageEx
    {
#if BANGUMI_DEBUG_OUTPUT
        private readonly string _controlDiagnosticId = Guid.NewGuid().ToString("N").Substring(0, 8);
#endif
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
#if BANGUMI_DEBUG_OUTPUT
            RegisterPropertyChangedCallback(SourceProperty, (sender, property) => LogTimelineSource("SOURCE_CHANGED"));
            ImageExOpened += (sender, args) => LogTimelineSource("OPENED");
            ImageExFailed += (sender, args) =>
            {
                if (DiagnosticTag != "Timeline.Avatar") return;
                var error = args.ErrorException;
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Avatar.Control:{_controlDiagnosticId}] FAILED type={error?.GetType().Name ?? "unknown"} hresult=0x{(error?.HResult ?? 0):X8}");
                LogTimelineSource("FAILED_SOURCE");
            };
#endif
        }

#if BANGUMI_DEBUG_OUTPUT
        private void LogTimelineSource(string stage)
        {
            if (DiagnosticTag != "Timeline.Avatar") return;
            object source = Source;
            var bitmap = source as BitmapImage;
            var uri = bitmap?.UriSource;
            var uriKind = uri == null ? "none" : !uri.IsAbsoluteUri ? "relative" : uri.Scheme;
            var host = uri != null && uri.IsAbsoluteUri ? uri.Host : "none";
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Avatar.Control:{_controlDiagnosticId}] {stage} source_type={source?.GetType().Name ?? "null"} uri_kind={uriKind} host={host} force={ForceSelectedTransport} cache={IsCacheEnabled} lazy={EnableLazyLoading} visible={Visibility}");
        }
#endif

        protected override async Task<ImageSource> ProvideCachedResourceAsync(Uri imageUri, CancellationToken token)
        {
#if BANGUMI_DEBUG_OUTPUT
            LogTimelineSource("PROVIDER_ENTER");
#endif
            if (ForceSelectedTransport)
            {
                if (DiagnosticTag == "Timeline.Avatar")
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Avatar] CONTROL_SOURCE kind={(imageUri == null ? "null" : !imageUri.IsAbsoluteUri ? "relative" : imageUri.Scheme)}");
                if (imageUri == null || !imageUri.IsAbsoluteUri)
                    return null;

                if (imageUri.Scheme == Uri.UriSchemeHttp || imageUri.Scheme == Uri.UriSchemeHttps)
                    return await NetworkImageLoader.LoadBitmapViaSelectedTransportAsync(imageUri, token, DiagnosticTag);

                // App packaged placeholders are local resources and must bypass the network transport.
                if (imageUri.Scheme == "ms-appx" || imageUri.Scheme == "ms-appdata")
                    return await base.ProvideCachedResourceAsync(imageUri, token);

                return null;
            }

            if (imageUri != null && (imageUri.Scheme == Uri.UriSchemeHttp || imageUri.Scheme == Uri.UriSchemeHttps))
                return await NetworkImageLoader.LoadBitmapAsync(imageUri, token, DiagnosticTag);

            // App packaged and other local resources remain on ImageEx's normal path.
            return await base.ProvideCachedResourceAsync(imageUri, token);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
#if BANGUMI_DEBUG_OUTPUT
            LogTimelineSource("LOADED");
#endif
            SettingHelper.BangumiNetworkModeChanged -= OnBangumiNetworkModeChanged;
            SettingHelper.BangumiNetworkModeChanged += OnBangumiNetworkModeChanged;
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
#if BANGUMI_DEBUG_OUTPUT
            LogTimelineSource("UNLOADED");
#endif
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

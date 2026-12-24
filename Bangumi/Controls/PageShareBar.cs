using Bangumi.Helper;
using System;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace Bangumi.Controls
{
    public sealed class PageShareBar
    {
        private readonly AppBarButton _share;
        private readonly AppBarButton _open;
        private readonly DataTransferManager _transfer;
        private string _url;
        private string _id;
        private string _title;
        private string _kind;

        public PageShareBar(CommandBar bar)
        {
            _share = new AppBarButton { Label = "分享", Icon = new SymbolIcon(Symbol.Share), IsEnabled = false };
            _open = new AppBarButton { Label = "访问网页", Icon = new SymbolIcon(Symbol.PreviewLink), IsEnabled = false };
            var flyout = new MenuFlyout();
            AddMenuItem(flyout, "复制链接", "link");
            AddMenuItem(flyout, "复制 ID", "id");
            AddMenuItem(flyout, "其它分享方式...", "system");
            if ((Application.Current as App)?.UseModernControls == true)
            {
                var style = new Style(typeof(AppBarButton));
                style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(4)));
                _share.Style = style;
                _open.Style = style;
                _share.Click += (sender, args) => flyout.ShowAt(_share);
            }
            else
            {
                if (Application.Current is App app && !app.UseClassicControls)
                {
                    _share.CornerRadius = new CornerRadius(4);
                    _open.CornerRadius = new CornerRadius(4);
                }
                _share.Flyout = flyout;
            }
            _open.Click += async (sender, args) =>
            {
                if (Uri.TryCreate(_url, UriKind.Absolute, out var uri)) await Launcher.LaunchUriAsync(uri);
            };
            bar.PrimaryCommands.Add(_share);
            bar.PrimaryCommands.Add(_open);
            _transfer = DataTransferManager.GetForCurrentView();
            bar.Unloaded += (sender, args) => _transfer.DataRequested -= OnDataRequested;
        }

        public void SetTarget(string url, string id, string title, string kind)
        {
            _url = url;
            _id = id;
            _title = title;
            _kind = kind;
            _share.IsEnabled = _open.IsEnabled = Uri.TryCreate(url, UriKind.Absolute, out _);
        }

        private void AddMenuItem(MenuFlyout flyout, string text, string action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (sender, args) =>
            {
                if (!Uri.TryCreate(_url, UriKind.Absolute, out var uri)) return;
                if (action == "system")
                {
                    _transfer.DataRequested -= OnDataRequested;
                    _transfer.DataRequested += OnDataRequested;
                    try { DataTransferManager.ShowShareUI(); }
                    catch { _transfer.DataRequested -= OnDataRequested; throw; }
                    return;
                }
                var package = new DataPackage();
                package.SetText(action == "id" ? _id : uri.AbsoluteUri);
                Clipboard.SetContent(package);
                NotificationHelper.Notify(_kind + (action == "id" ? " ID" : "链接") + "已复制到剪贴板");
            };
            flyout.Items.Add(item);
        }

        private void OnDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
        {
            sender.DataRequested -= OnDataRequested;
            if (!Uri.TryCreate(_url, UriKind.Absolute, out var uri)) return;
            args.Request.Data.Properties.Title = string.IsNullOrWhiteSpace(_title) ? _kind : _title;
            args.Request.Data.Properties.Description = "——分享自 Bangumi UWP";
            args.Request.Data.SetWebLink(uri);
        }
    }
}

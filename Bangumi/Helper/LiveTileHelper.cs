using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Common;
using Bangumi.Networking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.Background;
using Windows.Data.Xml.Dom;
using Windows.Storage;
using Windows.UI.Notifications;

namespace Bangumi.Helper
{
    internal static class LiveTileHelper
    {
        private const string FolderName = "LiveTileCovers";
        private static readonly SemaphoreSlim UpdateLock = new SemaphoreSlim(1, 1);

        public static async Task EnableAsync()
        {
            var access = await BackgroundExecutionManager.RequestAccessAsync();
            if (access == BackgroundAccessStatus.DeniedBySystemPolicy || access == BackgroundAccessStatus.DeniedByUser ||
                access == BackgroundAccessStatus.Unspecified)
                throw new InvalidOperationException("系统未允许后台运行，请在 Windows 设置中允许应用后台活动。");

            if (!BackgroundTaskRegistration.AllTasks.Values.Any(task => task.Name == Constants.LiveTileBackgroundTask))
            {
                var builder = new BackgroundTaskBuilder { Name = Constants.LiveTileBackgroundTask };
                builder.SetTrigger(new TimeTrigger(30, false));
                builder.AddCondition(new SystemCondition(SystemConditionType.InternetAvailable));
                builder.CancelOnConditionLoss = true;
                builder.Register();
            }
            SettingHelper.DynamicTilesEnabled = true;
        }

        public static async Task DisableAsync()
        {
            SettingHelper.DynamicTilesEnabled = false;
            foreach (var task in BackgroundTaskRegistration.AllTasks.Values.Where(task => task.Name == Constants.LiveTileBackgroundTask).ToList())
                task.Unregister(true);
            await UpdateLock.WaitAsync();
            try
            {
                var updater = TileUpdateManager.CreateTileUpdaterForApplication();
                updater.Clear();
                updater.EnableNotificationQueue(false);
                var folder = await ApplicationData.Current.LocalFolder.TryGetItemAsync(FolderName) as StorageFolder;
                if (folder != null)
                    foreach (var file in await folder.GetFilesAsync())
                        await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            finally { UpdateLock.Release(); }
        }

        public static async Task RefreshAsync(IList<Watching> watchings = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (!SettingHelper.DynamicTilesEnabled || !BangumiApi.BgmOAuth.IsLogin) return;
            await UpdateLock.WaitAsync(cancellationToken);
            var createdFiles = new List<StorageFile>();
            bool published = false;
            try
            {
                if (!SettingHelper.DynamicTilesEnabled) return;
                if (watchings == null) watchings = await BangumiApi.BgmApi.Watching();
                cancellationToken.ThrowIfCancellationRequested();
                var candidates = watchings.Where(item => item?.Subject != null &&
                    (item.Subject.Type == SubjectType.Anime || item.Subject.Type == SubjectType.Book || item.Subject.Type == SubjectType.Real))
                    .Where(item => !string.IsNullOrWhiteSpace(item.Subject.Images?.Common))
                    .GroupBy(item => item.SubjectId).Select(group => group.First())
                    .OrderBy(item => Guid.NewGuid()).Take(10).ToList();

                if (candidates.Count == 0)
                {
                    if (SettingHelper.DynamicTilesEnabled) TileUpdateManager.CreateTileUpdaterForApplication().Clear();
                    return;
                }

                var folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(FolderName, CreationCollisionOption.OpenIfExists);
                foreach (var item in candidates)
                {
                    if (createdFiles.Count == 5) break;
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!SettingHelper.DynamicTilesEnabled) return;
                    StorageFile file = null;
                    try
                    {
                        if (!Uri.TryCreate(item.Subject.Images.Common, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) continue;
                        var bytes = await NetworkImageLoader.LoadBytesViaSelectedTransportAsync(uri, cancellationToken, "LiveTile.Cover");
                        string extension = bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4e && bytes[3] == 0x47
                            ? ".png" : bytes.Length >= 3 && bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff ? ".jpg" : null;
                        if (extension == null) continue;
                        file = await folder.CreateFileAsync(Guid.NewGuid().ToString("N") + extension, CreationCollisionOption.FailIfExists);
                        await FileIO.WriteBytesAsync(file, bytes);
                        createdFiles.Add(file);
                    }
                    catch (Exception ex)
                    {
                        if (file != null) try { await file.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
                        if (ex is OperationCanceledException) throw;
                        Bangumi.Api.Common.DebugOutput.WriteLine("[LiveTile] COVER_FAILED type=" + ex.GetType().Name);
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (!SettingHelper.DynamicTilesEnabled || createdFiles.Count == 0) return;

                var updater = TileUpdateManager.CreateTileUpdaterForApplication();
                updater.EnableNotificationQueue(true);
                updater.Clear();
                // Once publication starts, retain the files even if a later update fails.
                published = true;
                foreach (var file in createdFiles)
                {
                    string imageUri = "ms-appdata:///local/" + FolderName + "/" + file.Name;
                    var xml = new XmlDocument();
                    xml.LoadXml("<tile><visual>" +
                        "<binding template=\"TileSmall\"><image placement=\"background\" src=\"" + imageUri + "\"/></binding>" +
                        "<binding template=\"TileMedium\"><image placement=\"background\" src=\"" + imageUri + "\"/></binding>" +
                        "<binding template=\"TileWide\"><image placement=\"background\" src=\"" + imageUri + "\"/></binding>" +
                        "<binding template=\"TileLarge\"><image placement=\"background\" src=\"" + imageUri + "\"/></binding>" +
                        "</visual></tile>");
                    updater.Update(new TileNotification(xml));
                }
                var current = new HashSet<string>(createdFiles.Select(file => file.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var old in await folder.GetFilesAsync())
                    if (!current.Contains(old.Name)) await old.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            finally
            {
                if (!published)
                    foreach (var file in createdFiles)
                        try { await file.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
                UpdateLock.Release();
            }
        }

        public static async Task RefreshFromProgressAsync(IList<Watching> watchings)
        {
            try { await RefreshAsync(watchings); }
            catch (Exception ex) { Bangumi.Api.Common.DebugOutput.WriteLine("[LiveTile] PROGRESS_REFRESH_FAILED type=" + ex.GetType().Name); }
        }

        public static async void RunBackground(IBackgroundTaskInstance instance)
        {
            var deferral = instance.GetDeferral();
            using (var cancellation = new CancellationTokenSource())
            {
                BackgroundTaskCanceledEventHandler handler = (sender, reason) => cancellation.Cancel();
                instance.Canceled += handler;
                try
                {
                    if (!SettingHelper.DynamicTilesEnabled) return;
                    BangumiApi.Init(Constants.ClientId, Constants.ClientSecret, Constants.RedirectUrl,
                        ApplicationData.Current.LocalFolder.Path, ApplicationData.Current.LocalCacheFolder.Path,
                        EncryptionHelper.EncryptionAsync, EncryptionHelper.DecryptionAsync,
                        MainPage.SendBangumiApiWithSelectedTransportAsync, () => SelectedNetworkTransport.IsEchEnabled);
                    if (BangumiApi.BgmOAuth.IsLogin)
                    {
                        await BangumiApi.BgmOAuth.CheckToken();
                        await RefreshAsync(null, cancellation.Token);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Bangumi.Api.Common.DebugOutput.WriteLine("[LiveTile] BACKGROUND_FAILED type=" + ex.GetType().Name); }
                finally { instance.Canceled -= handler; deferral.Complete(); }
            }
        }
    }
}

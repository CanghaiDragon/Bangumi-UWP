using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Bangumi.Helper;
using Windows.Data.Json;
using Windows.Foundation;
using Windows.Security.Cryptography;
using Windows.Storage.Streams;
using Windows.Web.Http;
using Windows.Web.Http.Filters;
using Windows.Web.Http.Headers;
using Windows.UI.Xaml.Media.Imaging;

namespace Bangumi.Networking
{
    public enum NetworkTransportMode
    {
        System = 0,
        Ech = 1
    }

    public enum NetworkRequestCategory
    {
        Api = 0,
        Image = 1
    }

    public sealed class NetworkRequest
    {
        public Uri Uri { get; set; }
        public string Method { get; set; } = "GET";
        public IDictionary<string, string> Headers { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public byte[] Body { get; set; }
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
        public NetworkTransportMode Mode { get; set; } = NetworkTransportMode.System;
        public NetworkRequestCategory Category { get; set; } = NetworkRequestCategory.Api;
        public string DiagnosticId { get; set; }
    }

    public sealed class NetworkResponse
    {
        public int StatusCode { get; internal set; }
        public IDictionary<string, string> Headers { get; internal set; }
        public byte[] Body { get; internal set; }
        public bool IsSuccessStatusCode => StatusCode >= 200 && StatusCode <= 299;
    }

    public interface INetworkTransport
    {
        Task<NetworkResponse> SendAsync(NetworkRequest request, CancellationToken cancellationToken = default(CancellationToken));
    }

    /// <summary>Selects the configured Bangumi request path without automatic fallback.</summary>
    public static class SelectedNetworkTransport
    {
        public static bool IsEchEnabled
        {
            get
            {
#if BANGUMI_ECH_SUPPORTED
                return SettingHelper.UseEchForBangumiNetwork;
#else
                return false;
#endif
            }
        }

        public static Task<NetworkResponse> SendAsync(NetworkRequest request, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            request.Mode = IsEchEnabled ? NetworkTransportMode.Ech : NetworkTransportMode.System;
#if BANGUMI_ECH_SUPPORTED
            if (request.Mode == NetworkTransportMode.Ech)
                return new EchNetworkTransport().SendAsync(request, cancellationToken);
#endif
            return new SystemNetworkTransport().SendAsync(request, cancellationToken);
        }
    }

    internal static class EchCache
    {
        private static readonly string[] FileNames =
        {
            "Bangumi-ech-config-cache-v1.json", "Bangumi-ech-config-cache-v1.json.tmp",
            "Bangumi-target-ip-cache-v1.json", "Bangumi-target-ip-cache-v1.json.tmp"
        };

        public static long GetPersistedSize()
        {
            long size = 0;
            foreach (var name in FileNames)
            {
                string path = System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, name);
                try
                {
                    if (System.IO.File.Exists(path)) size += new System.IO.FileInfo(path).Length;
                }
                catch (System.IO.IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return size;
        }

        public static async Task ClearAsync()
        {
#if BANGUMI_ECH_SUPPORTED
            await new Bangumi.Network.Native.EchHttpClient().ClearCacheAsync();
#else
            foreach (var name in FileNames)
            {
                string path = System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, name);
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
            await Task.CompletedTask;
#endif
        }
    }

    internal static class BangumiDataTransport
    {
        public static async Task<string> GetStringAsync(Uri uri)
        {
            if (uri == null || uri.Scheme != Uri.UriSchemeHttps ||
                !(string.Equals(uri.Host, "cdn.jsdelivr.net", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(uri.Host, "api.bilibili.com", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("不支持的 bangumi-data 请求地址。");

            // Bilibili is an independent service; the Bangumi ECH configuration is not its ECH configuration.
            bool useBilibili = string.Equals(uri.Host, "api.bilibili.com", StringComparison.OrdinalIgnoreCase);
            string originalHost = uri.Host;
            for (int redirect = 0; redirect <= 4; redirect++)
            {
                var request = new NetworkRequest
                {
                    Uri = uri,
                    Method = "GET",
                    Headers = new Dictionary<string, string> { ["Accept"] = "application/json", ["User-Agent"] = "Bangumi UWP" },
                    Timeout = TimeSpan.FromSeconds(60),
                    Category = NetworkRequestCategory.Api
                };
                var response = useBilibili
                    ? await new SystemNetworkTransport().SendAsync(request)
                    : await SelectedNetworkTransport.SendAsync(request);
                if (response.IsSuccessStatusCode)
                    return System.Text.Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
                if (response.StatusCode < 300 || response.StatusCode >= 400 || redirect == 4 ||
                    response.Headers == null || !response.Headers.TryGetValue("Location", out var location) ||
                    !Uri.TryCreate(uri, location, out var next) || next.Scheme != Uri.UriSchemeHttps ||
                    !string.Equals(next.Host, originalHost, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"bangumi-data 请求失败（HTTP {response.StatusCode}）。");
                uri = next;
            }
            throw new InvalidOperationException("bangumi-data 请求重定向次数过多。");
        }
    }

    public static class NetworkImageLoader
    {
        private static int _invalidImageSourceLogged;

        private sealed class SharedImageDownload
        {
            public CancellationTokenSource Cancellation { get; } = new CancellationTokenSource();
            public Task<byte[]> Task { get; set; }
            public int Subscribers { get; set; }
            public int FailureLogged;
        }

        private static readonly object DownloadsLock = new object();
        private static readonly Dictionary<string, SharedImageDownload> Downloads = new Dictionary<string, SharedImageDownload>(StringComparer.Ordinal);

        public static async Task<BitmapImage> LoadBitmapAsync(Uri uri, CancellationToken cancellationToken = default(CancellationToken), string diagnosticTag = null)
        {
            if (uri == null) throw new ArgumentNullException(nameof(uri));
            if (!SelectedNetworkTransport.IsEchEnabled)
            {
                return new BitmapImage { UriSource = uri };
            }

            cancellationToken.ThrowIfCancellationRequested();
            var key = uri.AbsoluteUri;
            SharedImageDownload download;
            lock (DownloadsLock)
            {
                if (Downloads.TryGetValue(key, out download) && download.Cancellation.IsCancellationRequested)
                {
                    Downloads.Remove(key);
                    download = null;
                }
                if (download == null)
                {
                    download = new SharedImageDownload();
                    var captured = download;
                    captured.Task = DownloadImageBytesAsync(uri, captured.Cancellation.Token);
                    Downloads[key] = captured;
                }
                download.Subscribers++;
            }

            try
            {
                var bytes = await AwaitWithCancellation(download.Task, cancellationToken);
                var image = await CreateBitmapAsync(bytes);
                return image;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (System.Threading.Interlocked.Exchange(ref download.FailureLogged, 1) == 0 && !string.IsNullOrWhiteSpace(diagnosticTag))
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[{diagnosticTag}] IMAGE_REQUEST_FAILED host={uri.Host} type={ex.GetType().Name}");
                throw;
            }
            finally
            {
                lock (DownloadsLock)
                {
                    download.Subscribers--;
                    if (download.Subscribers == 0)
                    {
                        if (!download.Task.IsCompleted) download.Cancellation.Cancel();
                        SharedImageDownload current;
                        if (download.Task.IsCompleted && Downloads.TryGetValue(key, out current) && ReferenceEquals(current, download))
                            Downloads.Remove(key);
                    }
                }
            }
        }

        public static async Task<BitmapImage> LoadBitmapViaSelectedTransportAsync(Uri uri, CancellationToken cancellationToken = default(CancellationToken), string diagnosticTag = null)
        {
            var isTimelineAvatar = diagnosticTag == "Timeline.Avatar";
            var diagnosticId = isTimelineAvatar ? Guid.NewGuid().ToString("N").Substring(0, 8) : null;
            var timer = isTimelineAvatar ? Stopwatch.StartNew() : null;
            var invalidReason = GetInvalidImageUriReason(uri);
            if (invalidReason != null)
            {
                if (isTimelineAvatar)
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Avatar:{diagnosticId}] SOURCE_INVALID reason={invalidReason}");
                if (System.Threading.Interlocked.Exchange(ref _invalidImageSourceLogged, 1) == 0)
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Image.Transport] SOURCE_INVALID reason={invalidReason}; further invalid avatar sources are suppressed.");
                return null;
            }
            try
            {
                if (isTimelineAvatar)
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Avatar:{diagnosticId}] START host={uri.Host} mode={(SelectedNetworkTransport.IsEchEnabled ? "ECH" : "System")}");
                cancellationToken.ThrowIfCancellationRequested();
                var bytes = await DownloadImageBytesAsync(uri, cancellationToken, diagnosticId);
                cancellationToken.ThrowIfCancellationRequested();
                if (isTimelineAvatar)
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Avatar:{diagnosticId}] DECODE_START bytes={bytes.Length} elapsed_ms={timer.ElapsedMilliseconds}");
                var image = await CreateBitmapAsync(bytes);
                if (isTimelineAvatar)
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Avatar:{diagnosticId}] DECODE_OK width={image.PixelWidth} height={image.PixelHeight} elapsed_ms={timer.ElapsedMilliseconds}");
                return image;
            }
            catch (OperationCanceledException)
            {
                if (isTimelineAvatar)
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Avatar:{diagnosticId}] CANCELED elapsed_ms={timer.ElapsedMilliseconds}");
                throw;
            }
            catch (Exception ex)
            {
                if (isTimelineAvatar)
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Avatar:{diagnosticId}] FAILED type={ex.GetType().Name} hresult=0x{ex.HResult:X8} elapsed_ms={timer.ElapsedMilliseconds}");
                if (!string.IsNullOrWhiteSpace(diagnosticTag))
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[{diagnosticTag}] IMAGE_REQUEST_FAILED host={uri.Host} type={ex.GetType().Name}");
                else
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Image.Transport] IMAGE_REQUEST_FAILED host={uri.Host} type={ex.GetType().Name}");
                throw;
            }
        }

        /// <summary>Loads image bytes through the selected transport for local HTML rendering.</summary>
        public static async Task<byte[]> LoadBytesViaSelectedTransportAsync(
            Uri uri, CancellationToken cancellationToken = default(CancellationToken), string diagnosticTag = null)
        {
            var invalidReason = GetInvalidImageUriReason(uri);
            if (invalidReason != null)
                throw new ArgumentException("Unsupported image source: " + invalidReason, nameof(uri));
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var bytes = await DownloadImageBytesAsync(uri, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return bytes;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[{(string.IsNullOrWhiteSpace(diagnosticTag) ? "Image.Transport" : diagnosticTag)}] IMAGE_BYTES_FAILED host={uri.Host} type={ex.GetType().Name}");
                throw;
            }
        }

        private static string GetInvalidImageUriReason(Uri uri)
        {
            if (uri == null) return "null";
            if (!uri.IsAbsoluteUri) return "relative";
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return $"unsupported_scheme:{uri.Scheme}";
            if (string.IsNullOrWhiteSpace(uri.Host)) return "missing_host";
            return null;
        }

        private static async Task<BitmapImage> CreateBitmapAsync(byte[] bytes)
        {
            var image = new BitmapImage();
            using (var stream = new InMemoryRandomAccessStream())
            {
                await stream.WriteAsync(CryptographicBuffer.CreateFromByteArray(bytes));
                stream.Seek(0);
                await image.SetSourceAsync(stream);
            }
            return image;
        }

        private static async Task<byte[]> DownloadImageBytesAsync(Uri uri, CancellationToken cancellationToken, string diagnosticId = null)
        {
            var response = await SelectedNetworkTransport.SendAsync(new NetworkRequest
            {
                Uri = uri,
                Method = "GET",
                Headers = new Dictionary<string, string> { ["Accept"] = "image/*" },
                Timeout = TimeSpan.FromSeconds(30),
                Category = NetworkRequestCategory.Image,
                DiagnosticId = diagnosticId
            }, cancellationToken).ConfigureAwait(false);
            if (diagnosticId != null)
            {
                string contentType = null;
                response.Headers?.TryGetValue("Content-Type", out contentType);
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Avatar:{diagnosticId}] RESPONSE status={response.StatusCode} content_type={contentType ?? "unknown"} bytes={response.Body?.Length ?? 0}");
            }
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Image request failed with HTTP {response.StatusCode}.");
            return response.Body ?? Array.Empty<byte>();
        }

        private static async Task<T> AwaitWithCancellation<T>(Task<T> task, CancellationToken cancellationToken)
        {
            if (!cancellationToken.CanBeCanceled) return await task.ConfigureAwait(false);
            var canceled = new TaskCompletionSource<bool>();
            using (cancellationToken.Register(() => canceled.TrySetResult(true)))
            {
                if (await Task.WhenAny(task, canceled.Task).ConfigureAwait(false) != task)
                    throw new OperationCanceledException(cancellationToken);
            }
            return await task.ConfigureAwait(false);
        }
    }

    /// <summary>System UWP HTTP stack implementation retained for normal TLS and unsupported architectures.</summary>
    public sealed class SystemNetworkTransport : INetworkTransport
    {
        private static byte[] BufferToBytes(IBuffer buffer)
        {
            byte[] bytes;
            CryptographicBuffer.CopyToByteArray(buffer, out bytes);
            return bytes;
        }

        public async Task<NetworkResponse> SendAsync(NetworkRequest request, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.Uri == null) throw new ArgumentException("A request URI is required.", nameof(request));
            var logLogin = request.DiagnosticId?.StartsWith("web-login:", StringComparison.Ordinal) == true;
            if (logLogin) Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.WebLogin.System] phase=create request={request.DiagnosticId}");
            var filter = new HttpBaseProtocolFilter { AllowAutoRedirect = false, AutomaticDecompression = false };
            if (logLogin)
            {
                // The login flow supplies Cookie headers and consumes Set-Cookie itself.
                // Keep the WinRT cookie jar from also modifying that login session.
                filter.CookieUsageBehavior = HttpCookieUsageBehavior.NoCookies;
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.WebLogin.System] cookies=manual request={request.DiagnosticId}");
            }
            filter.CacheControl.ReadBehavior = HttpCacheReadBehavior.NoCache;
            filter.CacheControl.WriteBehavior = HttpCacheWriteBehavior.NoCache;
            using (var client = new HttpClient(filter))
            using (var message = new HttpRequestMessage(new HttpMethod(request.Method ?? "GET"), request.Uri))
            {
                if (logLogin) Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.WebLogin.System] phase=headers request={request.DiagnosticId}");
                string contentType = null;
                foreach (var pair in request.Headers ?? new Dictionary<string, string>())
                {
                    if (string.Equals(pair.Key, "Cookie", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var cookiePair in (pair.Value ?? string.Empty).Split(';'))
                        {
                            var separator = cookiePair.IndexOf('=');
                            if (separator <= 0) continue;
                            var name = cookiePair.Substring(0, separator).Trim();
                            var value = cookiePair.Substring(separator + 1).Trim();
                            if (name.Length != 0) message.Headers.Cookie.Add(new HttpCookiePairHeaderValue(name, value));
                        }
                        continue;
                    }
                    if (string.Equals(pair.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                    {
                        contentType = pair.Value;
                        continue;
                    }
                    if (!message.Headers.TryAppendWithoutValidation(pair.Key, pair.Value ?? string.Empty))
                        throw new ArgumentException("Invalid request header: " + pair.Key, nameof(request));
                }
                if (request.Body != null && request.Body.Length != 0)
                {
                    var buffer = CryptographicBuffer.CreateFromByteArray(request.Body);
                    message.Content = new HttpBufferContent(buffer);
                }
                if (contentType != null)
                {
                    if (message.Content == null) message.Content = new HttpBufferContent(CryptographicBuffer.CreateFromByteArray(Array.Empty<byte>()));
                    if (!message.Content.Headers.TryAppendWithoutValidation("Content-Type", contentType))
                        throw new ArgumentException("Invalid request header: Content-Type", nameof(request));
                }

                if (logLogin) Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.WebLogin.System] phase=send request={request.DiagnosticId}");
                var timeoutTask = request.Timeout > TimeSpan.Zero ? Task.Delay(request.Timeout) : Task.Delay(Timeout.Infinite);
                var sendTask = client.SendRequestAsync(message, HttpCompletionOption.ResponseContentRead).AsTask(cancellationToken);
                var completed = await Task.WhenAny(sendTask, timeoutTask).ConfigureAwait(false);
                if (completed != sendTask)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    client.Dispose();
                    throw new TimeoutException("HTTP request timed out.");
                }
                using (var response = await sendTask.ConfigureAwait(false))
                {
                    if (logLogin) Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.WebLogin.System] phase=read_response request={request.DiagnosticId} status={(int)response.StatusCode}");
                    var content = await response.Content.ReadAsBufferAsync().AsTask(cancellationToken).ConfigureAwait(false);
                    var bytes = BufferToBytes(content);
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var pair in response.Headers) headers[pair.Key] = pair.Value;
                    foreach (var pair in response.Content.Headers) headers[pair.Key] = pair.Value;
                    if (logLogin) Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.WebLogin.System] phase=complete request={request.DiagnosticId}");
                    return new NetworkResponse { StatusCode = (int)response.StatusCode, Headers = headers, Body = bytes };
                }
            }
        }

    }

#if BANGUMI_ECH_SUPPORTED
    /// <summary>Native ECH transport facade for supported architectures.</summary>
    public sealed class EchNetworkTransport : INetworkTransport
    {
        private static readonly SemaphoreSlim ApiRequestSlots = new SemaphoreSlim(2, 2);
        private static readonly SemaphoreSlim ImageRequestSlots = new SemaphoreSlim(4, 4);

        private static byte[] BufferToBytes(IBuffer buffer)
        {
            byte[] bytes;
            CryptographicBuffer.CopyToByteArray(buffer, out bytes);
            return bytes;
        }

        public async Task<NetworkResponse> SendAsync(NetworkRequest request, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.Uri == null) throw new ArgumentException("A request URI is required.", nameof(request));
            if (!string.Equals(request.Uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) throw new NotSupportedException("The native ECH transport accepts HTTPS requests only.");
            cancellationToken.ThrowIfCancellationRequested();

            if (request.Mode == NetworkTransportMode.System) return await new SystemNetworkTransport().SendAsync(request, cancellationToken).ConfigureAwait(false);
            var totalTimer = Stopwatch.StartNew();
            var diagnosticId = Guid.NewGuid().ToString("N").Substring(0, 8);
            if (!string.IsNullOrEmpty(request.DiagnosticId))
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Avatar:{request.DiagnosticId}] ECH_REQUEST ech_id={diagnosticId}");
            var category = request.Category == NetworkRequestCategory.Image ? "image" : "api";
            var slots = request.Category == NetworkRequestCategory.Image ? ImageRequestSlots : ApiRequestSlots;
            var slotLimit = request.Category == NetworkRequestCategory.Image ? 4 : 2;
            var queueTimeout = request.Timeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(30) : request.Timeout;
            if (queueTimeout > TimeSpan.FromSeconds(300)) queueTimeout = TimeSpan.FromSeconds(300);
            var queueTimer = Stopwatch.StartNew();
            using (var queueCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                queueCancellation.CancelAfter(queueTimeout);
                try
                {
                    await slots.WaitAsync(queueCancellation.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ECH:{diagnosticId}] QUEUE_WAIT_FAILED category={category} wait_ms={queueTimer.ElapsedMilliseconds} reason=timeout");
                    throw new TimeoutException("ECH request timed out while waiting for a transport slot.");
                }
                catch (OperationCanceledException)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ECH:{diagnosticId}] QUEUE_WAIT_FAILED category={category} wait_ms={queueTimer.ElapsedMilliseconds} reason=caller_canceled");
                    throw;
                }
            }
            queueTimer.Stop();
            if (queueTimer.ElapsedMilliseconds >= 250)
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ECH:{diagnosticId}] SLOW_QUEUE_WAIT category={category} wait_ms={queueTimer.ElapsedMilliseconds} slot_limit={slotLimit}");
            try
            {
                return await SendEchCoreAsync(request, cancellationToken, totalTimer, diagnosticId).ConfigureAwait(false);
            }
            finally
            {
                slots.Release();
            }
        }

        private async Task<NetworkResponse> SendEchCoreAsync(NetworkRequest request, CancellationToken cancellationToken, Stopwatch totalTimer, string diagnosticId)
        {
            var headers = new JsonObject();
            foreach (var pair in request.Headers ?? new Dictionary<string, string>())
                headers.Add(pair.Key, JsonValue.CreateStringValue(pair.Value ?? string.Empty));
            IBuffer bodyBuffer = request.Body == null || request.Body.Length == 0
                ? CryptographicBuffer.CreateFromByteArray(Array.Empty<byte>())
                : CryptographicBuffer.CreateFromByteArray(request.Body);
            var timeout = request.Timeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(30) : request.Timeout;
            var timeoutTicks = timeout.Ticks;
            if (timeoutTicks > TimeSpan.FromSeconds(300).Ticks) timeoutTicks = TimeSpan.FromSeconds(300).Ticks;

            var native = new Bangumi.Network.Native.EchHttpClient();
            var requestMethod = request.Method ?? "GET";
            var excludedIp = string.Empty;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var attemptTimeoutTicks = timeoutTicks - totalTimer.Elapsed.Ticks;
                if (attemptTimeoutTicks <= 0 || (attempt != 0 && attemptTimeoutTicks <= TimeSpan.FromSeconds(1).Ticks))
                    throw new TimeoutException("ECH request timed out before another native attempt could start.");
                var jsonText = await SendNativeAttemptAsync(native, request, requestMethod, headers, bodyBuffer, attemptTimeoutTicks, excludedIp, cancellationToken, diagnosticId, totalTimer).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                var result = JsonObject.Parse(jsonText);
                var succeeded = result.GetNamedBoolean("ok", false);
                if (!succeeded)
                {
                    var hresult = unchecked((uint)result.GetNamedNumber("hresult", 0));
                    var win32Error = (uint)result.GetNamedNumber("win32Error", 0);
                    var phase = result.GetNamedString("phase", "unknown");
                    var elapsedMs = result.GetNamedNumber("elapsedMs", 0);
                    var canceled = result.GetNamedBoolean("canceled", false);
                    var failedIp = result.GetNamedString("failedIp", string.Empty);
                    if (attempt == 0 && totalTimer.Elapsed.Ticks < timeoutTicks - TimeSpan.FromSeconds(1).Ticks && IsRetryableReadFailure(requestMethod, phase, win32Error, result.GetNamedString("error", string.Empty)) && !string.IsNullOrEmpty(failedIp))
                    {
                        excludedIp = failedIp;
                        Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ECH:{diagnosticId}] RETRY read failure via alternate IP; previous IP={failedIp}");
                        continue;
                    }
                    WriteNativeEchLogs(result, diagnosticId);
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ECH:{diagnosticId}] FAILURE phase={phase} HRESULT=0x{hresult:X8} Win32Error={win32Error} canceled={canceled} elapsedMs={elapsedMs:0}");
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ECH:{diagnosticId}] CSHARP_TOTAL_ELAPSED_MS={totalTimer.ElapsedMilliseconds}");
                    throw new InvalidOperationException(result.GetNamedString("error", "Native ECH request failed."));
                }

                var responseHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in result.GetNamedObject("headers")) responseHeaders[pair.Key] = pair.Value.GetString();
                var encodedBody = result.GetNamedString("bodyBase64", string.Empty);
                var responseBody = encodedBody.Length == 0
                    ? Array.Empty<byte>()
                    : BufferToBytes(CryptographicBuffer.DecodeFromBase64String(encodedBody));
                if (totalTimer.ElapsedMilliseconds >= 3000)
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ECH:{diagnosticId}] SLOW_SUCCESS category={(request.Category == NetworkRequestCategory.Image ? "image" : "api")} host={request.Uri.Host} path={request.Uri.AbsolutePath} elapsed_ms={totalTimer.ElapsedMilliseconds}");
                return new NetworkResponse
                {
                    StatusCode = (int)result.GetNamedNumber("statusCode"),
                    Headers = responseHeaders,
                    Body = responseBody
                };
            }
            throw new InvalidOperationException("The ECH request retry loop ended without a response.");
        }

        private static async Task<string> SendNativeAttemptAsync(Bangumi.Network.Native.EchHttpClient native, NetworkRequest request, string method, JsonObject headers, IBuffer bodyBuffer, long timeoutTicks, string excludedIp, CancellationToken cancellationToken, string diagnosticId, Stopwatch totalTimer)
        {
            var operation = native.SendAsync(request.Uri.AbsoluteUri, method, headers.Stringify(), bodyBuffer, true, TimeSpan.FromTicks(timeoutTicks), excludedIp);
            using (cancellationToken.Register(() => operation.Cancel()))
            {
                try
                {
                    return await operation.AsTask(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ECH:{diagnosticId}] NATIVE_OPERATION_FAILED type={exception.GetType().Name} HRESULT=0x{exception.HResult:X8} CSHARP_TOTAL_ELAPSED_MS={totalTimer.ElapsedMilliseconds}");
                    throw;
                }
            }
        }

        private static bool IsRetryableReadFailure(string method, string phase, uint win32Error, string error)
        {
            if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) && !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(phase, "HTTP_RESPONSE_HEADERS", StringComparison.Ordinal) && !string.Equals(phase, "HTTP_RESPONSE_BODY", StringComparison.Ordinal)) return false;
            if (win32Error == 10060) return true;
            return error.IndexOf("read failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                error.IndexOf("ended before", StringComparison.OrdinalIgnoreCase) >= 0 ||
                error.IndexOf("incomplete", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void WriteNativeEchLogs(JsonObject result, string diagnosticId)
        {
#if DEBUG && BANGUMI_DEBUG_OUTPUT
            try
            {
                if (!result.ContainsKey("logs"))
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ECH:{diagnosticId}] Native response had no logs array.");
                    return;
                }
                var logs = result.GetNamedArray("logs");
                foreach (var entry in logs)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ECH:{diagnosticId}] {entry.GetString()}");
                }
            }
            catch (Exception exception)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ECH:{diagnosticId}] Unable to read native logs: {exception.Message}");
            }
#endif
        }
    }
#endif
}

using Bangumi.Api.Common;
using Bangumi.Api.Exceptions;
using Bangumi.Api.Models;
using Flurl;
using Flurl.Http;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Bangumi.Api.Services
{
    public class BgmApi : IBgmApi
    {
        private const string HOST = "https://api.bgm.tv";
        private const string PRIVATE_API_HOST = "https://next.bgm.tv";
        private static readonly JsonSerializerOptions ReadOnlyApiJsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        private readonly IBgmCache _bgmCache;
        private readonly IBgmOAuth _bgmOAuth;
        private sealed class UserTagsCacheEntry
        {
            public DateTime LoadedAtUtc { get; set; }
            public List<SubjectTag> Tags { get; set; }
        }
        private sealed class UserProfileCacheEntry
        {
            public DateTime LoadedAtUtc { get; set; }
            public User User { get; set; }
        }
        private sealed class ApiJsonReadResult<T>
        {
            public bool NotFound { get; set; }
            public T Value { get; set; }
        }
        private sealed class CollectionStatusReadCandidate
        {
            public CollectionStatusE Status { get; set; }
            public bool NotCollected { get; set; }
        }
        private readonly ConcurrentDictionary<string, UserTagsCacheEntry> _userTagsCache =
            new ConcurrentDictionary<string, UserTagsCacheEntry>();
        private readonly ConcurrentDictionary<int, UserProfileCacheEntry> _currentUserProfileCache =
            new ConcurrentDictionary<int, UserProfileCacheEntry>();
        private readonly SemaphoreSlim _currentUserProfileGate = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<string, Lazy<Task<SubjectLarge>>> _legacySubjectLargeRequests =
            new ConcurrentDictionary<string, Lazy<Task<SubjectLarge>>>();
        private readonly ConcurrentDictionary<string, byte> _legacySubjectLargeCleanupScheduled =
            new ConcurrentDictionary<string, byte>();
        private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _monoWebsiteRequests =
            new ConcurrentDictionary<string, Lazy<Task<string>>>();
        private readonly object _userCollectionReadSync = new object();
        private long _userCollectionReadVersion;
        private long _userTagsCacheVersion;
        private Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> _apiTransportOverride;
        private Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> _publicPageTransportOverride;
        private Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> _authenticatedHtmlTransportOverride;
        private Func<bool> _useEchForApi;

        public BgmApi(
            IBgmCache bgmCache,
            IBgmOAuth bgmOAuth,
            Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> apiTransportOverride = null,
            Func<bool> useEchForApi = null,
            Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> publicPageTransportOverride = null,
            Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> authenticatedHtmlTransportOverride = null)
        {
            _bgmCache = bgmCache ?? throw new ArgumentNullException(nameof(bgmCache));
            _bgmOAuth = bgmOAuth ?? throw new ArgumentNullException(nameof(bgmOAuth));
            _apiTransportOverride = apiTransportOverride;
            _publicPageTransportOverride = publicPageTransportOverride ?? apiTransportOverride;
            _authenticatedHtmlTransportOverride = authenticatedHtmlTransportOverride;
            _useEchForApi = useEchForApi;

            FlurlHttp
                .ConfigureClientForUrl(HOST)
                .WithHeader("User-Agent", "Bangumi UWP")
                .BeforeCall(call =>
                {
                    if (_bgmOAuth.IsLogin)
                    {
                        call.Request.Headers.Add("Authorization", $"Bearer {_bgmOAuth.MyToken.Token}");
                    }
                    call.Request.Headers.Add("Cookie", $"chii_searchDateLine={DateTime.Now.ToString()}");
                })
                .OnError(async call =>
                {
                    // 若请求为未认证则检查Token
                    if (call.HttpResponseMessage?.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        await _bgmOAuth.CheckToken();
                        throw new BgmTokenRefreshedException("Token refreshed.");
                    }
                });
        }

        private sealed class V0Subject
        {
            [System.Text.Json.Serialization.JsonPropertyName("id")] public int Id { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("type")] public SubjectType Type { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("name")] public string Name { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("name_cn")] public string NameCn { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("summary")] public string Summary { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("date")] public string Date { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("images")] public Images Images { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("eps")] public int? Eps { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("volumes")] public int? Volumes { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("rating")] public Rating Rating { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("collection")] public SubjectCollection Collection { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("tags")] public List<SubjectTag> Tags { get; set; }
        }

        private sealed class V0Paged<T>
        {
            [System.Text.Json.Serialization.JsonPropertyName("total")] public int? Total { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("offset")] public int? Offset { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("data")] public List<T> Data { get; set; }
        }

        private sealed class V0RelatedPerson
        {
            [System.Text.Json.Serialization.JsonPropertyName("id")] public int Id { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("name")] public string Name { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("career")] public List<string> Career { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("images")] public Images Images { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("relation")] public string Relation { get; set; }
        }

        private sealed class V0RelatedCharacter
        {
            [System.Text.Json.Serialization.JsonPropertyName("id")] public int Id { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("name")] public string Name { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("images")] public Images Images { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("relation")] public string Relation { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("actors")] public List<V0Person> Actors { get; set; }
        }

        private sealed class V0Person
        {
            [System.Text.Json.Serialization.JsonPropertyName("id")] public int Id { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("name")] public string Name { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("images")] public Images Images { get; set; }
        }

        internal void ConfigureApiTransport(
            Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> apiTransportOverride,
            Func<bool> useEchForApi)
        {
            _apiTransportOverride = apiTransportOverride ?? throw new ArgumentNullException(nameof(apiTransportOverride));
            _useEchForApi = useEchForApi ?? throw new ArgumentNullException(nameof(useEchForApi));
        }

        internal void ConfigurePublicPageTransport(
            Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> publicPageTransportOverride)
        {
            _publicPageTransportOverride = publicPageTransportOverride ?? throw new ArgumentNullException(nameof(publicPageTransportOverride));
        }

        internal void ConfigureAuthenticatedHtmlTransport(
            Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> authenticatedHtmlTransportOverride)
        {
            _authenticatedHtmlTransportOverride = authenticatedHtmlTransportOverride ?? throw new ArgumentNullException(nameof(authenticatedHtmlTransportOverride));
        }

        private bool UseEchForApi => _apiTransportOverride != null && _useEchForApi != null && _useEchForApi();

        private async Task<T> TraceFlurlNetworkRequestAsync<T>(string operation, string method, Uri uri, Func<Task<T>> send)
        {
            var diagnosticId = Guid.NewGuid().ToString("N").Substring(0, 10);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var path = SanitizeApiPath(uri);
            Bangumi.Api.Common.DebugOutput.WriteLine(
                $"[Network.Flurl:{diagnosticId}] START operation={operation} mode=System-Flurl method={method} host={uri?.Host ?? "unknown"} path={path} credential_values=omitted");
            try
            {
                var result = await send();
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Network.Flurl:{diagnosticId}] COMPLETE operation={operation} status=success elapsed_ms={timer.ElapsedMilliseconds}");
                return result;
            }
            catch (FlurlHttpException ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Network.Flurl:{diagnosticId}] FAILED operation={operation} status={ex.StatusCode?.ToString() ?? "unknown"} type={ex.GetType().Name} hresult=0x{ex.HResult:X8} elapsed_ms={timer.ElapsedMilliseconds}");
                throw;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Network.Flurl:{diagnosticId}] FAILED operation={operation} type={ex.GetType().Name} hresult=0x{ex.HResult:X8} elapsed_ms={timer.ElapsedMilliseconds}");
                throw;
            }
        }

        private async Task<ApiTransportResponse> SendEchApiAsync(
            Uri uri,
            string method,
            IDictionary<string, string> additionalHeaders = null,
            byte[] body = null,
            bool allowNotFound = false)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["User-Agent"] = "Bangumi UWP",
                ["Cookie"] = $"chii_searchDateLine={DateTime.Now.ToString()}"
            };
            if (_bgmOAuth.IsLogin)
            {
                headers["Authorization"] = $"Bearer {_bgmOAuth.MyToken.Token}";
            }
            if (additionalHeaders != null)
            {
                foreach (var header in additionalHeaders)
                {
                    headers[header.Key] = header.Value;
                }
            }

            var response = await _apiTransportOverride(uri, method, headers, body);
            if (response == null)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ApiTransport] RESPONSE_MISSING mode=ECH method={method} host={uri.Host} path={SanitizeApiPath(uri)}");
                throw new InvalidOperationException("The selected API transport returned no response.");
            }
            if (response.StatusCode == (int)HttpStatusCode.Unauthorized)
            {
                await _bgmOAuth.CheckToken();
                throw new BgmTokenRefreshedException("Token refreshed.");
            }
            if (allowNotFound && response.StatusCode == (int)HttpStatusCode.NotFound)
            {
                return response;
            }
            if (response.StatusCode < 200 || response.StatusCode > 299)
            {
                throw new HttpRequestException($"Bangumi API request failed with HTTP {response.StatusCode}.");
            }
            return response;
        }

        private static async Task<byte[]> EncodeFormAsync(IEnumerable<KeyValuePair<string, string>> fields)
        {
            var normalizedFields = fields.Select(field => new KeyValuePair<string, string>(field.Key, field.Value ?? string.Empty));
            using (var content = new FormUrlEncodedContent(normalizedFields))
            {
                return await content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }

        private async Task<T> GetReadOnlyJsonAsync<T>(string url, bool allowNotFound = false)
        {
            var uri = new Uri(url);
            var useEch = UseEchForApi;
            var mode = useEch ? "ECH" : "System";
            try
            {
                var response = await SendEchApiAsync(uri, "GET", allowNotFound: allowNotFound);
                if (allowNotFound && response.StatusCode == (int)HttpStatusCode.NotFound)
                {
                    return default(T);
                }
                var json = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
                return JsonSerializer.Deserialize<T>(json, ReadOnlyApiJsonOptions);
            }
            catch (FlurlHttpException exception)
            {
                if (allowNotFound && exception.StatusCode == (int)HttpStatusCode.NotFound) return default(T);
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ApiJson] REQUEST_FAILED mode={mode} host={uri.Host} path={SanitizeApiPath(uri)} type={exception.GetType().Name} status={exception.StatusCode?.ToString() ?? "unknown"}");
                throw;
            }
            catch (Exception exception)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ApiJson] REQUEST_FAILED mode={mode} host={uri.Host} path={SanitizeApiPath(uri)} type={exception.GetType().Name}");
                throw;
            }
        }

        /// <summary>
        /// 当前登录用户信息
        /// </summary>
        /// <returns></returns>
        public async Task<User> User()
        {
            if (!_bgmOAuth.IsLogin || _bgmOAuth.MyToken == null)
                throw new InvalidOperationException("请先登录 Bangumi 账号。");
            var userId = _bgmOAuth.MyToken.UserId;
            var user = await User(userId);
            if (user != null && !string.IsNullOrWhiteSpace(user.UserName))
            {
                _currentUserProfileCache[userId] = new UserProfileCacheEntry
                {
                    LoadedAtUtc = DateTime.UtcNow,
                    User = user
                };
            }
            return user;
        }

        private async Task<User> GetCurrentUserProfileCachedAsync(int userId, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (_currentUserProfileCache.TryGetValue(userId, out var cached) &&
                cached.User != null && DateTime.UtcNow - cached.LoadedAtUtc < TimeSpan.FromMinutes(15))
                return cached.User;

            await _currentUserProfileGate.WaitAsync(cancellationToken);
            try
            {
                if (_currentUserProfileCache.TryGetValue(userId, out cached) &&
                    cached.User != null && DateTime.UtcNow - cached.LoadedAtUtc < TimeSpan.FromMinutes(15))
                    return cached.User;

                cancellationToken.ThrowIfCancellationRequested();
                var user = await User(userId);
                cancellationToken.ThrowIfCancellationRequested();
                if (user == null || string.IsNullOrWhiteSpace(user.UserName))
                    throw new FormatException("Bangumi 用户资料缺少用户名。");
                _currentUserProfileCache[userId] = new UserProfileCacheEntry
                {
                    LoadedAtUtc = DateTime.UtcNow,
                    User = user
                };
                return user;
            }
            finally
            {
                _currentUserProfileGate.Release();
            }
        }

        /// <summary>
        /// 用户信息
        /// </summary>
        /// <param name="userId"></param>
        /// <returns></returns>
        public async Task<User> User(int userId)
        {
            return await User(userId.ToString());
        }

        public async Task<User> User(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                throw new ArgumentException("A Bangumi user identifier is required.", nameof(userId));
            var user = await GetPublicJsonAsync<User>(new Uri($"{HOST}/user/{Uri.EscapeDataString(userId)}"), "UserProfile.UserJson");
            user.Avatar?.ConvertImageHttpToHttps();
            return user;
        }

        /// <summary>
        /// 获取用户收视列表。
        /// </summary>
        /// <returns></returns>
        public async Task<RankingPageData> Ranking(SubjectType type, string sort, int page, string category = null, int? year = null, int? month = null)
        {
            if (sort != "rank" && sort != "trends") throw new ArgumentException("不支持的排行榜排序。", nameof(sort));
            if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
            if (year.HasValue && (year < 1900 || year > 2100)) throw new ArgumentOutOfRangeException(nameof(year));
            if (month.HasValue && (!year.HasValue || month < 1 || month > 12)) throw new ArgumentOutOfRangeException(nameof(month));
            string typePath;
            switch (type)
            {
                case SubjectType.Anime: typePath = "anime"; break;
                case SubjectType.Book: typePath = "book"; break;
                case SubjectType.Game: typePath = "game"; break;
                case SubjectType.Music: typePath = "music"; break;
                case SubjectType.Real: typePath = "real"; break;
                default: throw new ArgumentOutOfRangeException(nameof(type));
            }
            if (!string.IsNullOrEmpty(category) && !Regex.IsMatch(category, @"^[a-z_]+$"))
                throw new ArgumentException("无效的分类。", nameof(category));
            var path = $"https://bgm.tv/{typePath}/browser";
            if (!string.IsNullOrEmpty(category)) path += "/" + category;
            if (year.HasValue) path += "/airtime/" + year.Value + (month.HasValue ? "-" + month.Value : string.Empty);
            var uri = new Uri($"{path}?sort={sort}&page={page}");
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Ranking.Website] START type={typePath} sort={sort} page={page} year={(year.HasValue ? year.Value.ToString() : "none")} month={(month.HasValue ? month.Value.ToString() : "none")} category={(string.IsNullOrEmpty(category) ? "all" : category)}");
            var html = await GetDiscoveryHtmlAsync(uri, "Ranking");
            try
            {
                var result = RankingHtmlParser.Parse(html, page);
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Ranking.Website] PARSED items={result.Items.Count} has_more={result.HasMore}");
                return result;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Ranking.Website] PARSE_FAILED type={ex.GetType().Name} body_kind={DiscoveryBodyKind(html)}");
                throw;
            }
        }

        public async Task<RankingPageData> TagSubjects(SubjectType type, string tag, string sort, int page)
        {
            if (string.IsNullOrWhiteSpace(tag)) throw new ArgumentException("标签不能为空。", nameof(tag));
            if (sort != "rank" && sort != "collects") throw new ArgumentException("不支持的标签排序。", nameof(sort));
            if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
            string typePath;
            switch (type)
            {
                case SubjectType.Anime: typePath = "anime"; break;
                case SubjectType.Book: typePath = "book"; break;
                case SubjectType.Game: typePath = "game"; break;
                case SubjectType.Music: typePath = "music"; break;
                case SubjectType.Real: typePath = "real"; break;
                default: throw new ArgumentOutOfRangeException(nameof(type));
            }
            var escapedTag = Uri.EscapeDataString(tag.Trim()).Replace("%20", "+");
            var uri = new Uri($"https://bgm.tv/{typePath}/tag/{escapedTag}?sort={sort}&page={page}&meta=");
            Bangumi.Api.Common.DebugOutput.WriteLine($"[TagSubjects.Website] START type={typePath} sort={sort} page={page}");
            var html = await GetDiscoveryHtmlAsync(uri, "TagSubjects");
            try
            {
                var result = RankingHtmlParser.Parse(html, page);
                Bangumi.Api.Common.DebugOutput.WriteLine($"[TagSubjects.Website] PARSED items={result.Items.Count} has_more={result.HasMore}");
                return result;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[TagSubjects.Website] PARSE_FAILED type={ex.GetType().Name} body_kind={DiscoveryBodyKind(html)}");
                throw;
            }
        }

        public async Task<TagIndexPageData> TagIndex(SubjectType type, int page, string filter = null)
        {
            if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
            string typePath;
            switch (type)
            {
                case SubjectType.Anime: typePath = "anime"; break;
                case SubjectType.Book: typePath = "book"; break;
                case SubjectType.Game: typePath = "game"; break;
                case SubjectType.Music: typePath = "music"; break;
                case SubjectType.Real: typePath = "real"; break;
                default: throw new ArgumentOutOfRangeException(nameof(type));
            }
            filter = filter?.Trim();
            var path = string.IsNullOrEmpty(filter) ? $"/{typePath}/tag" : $"/search/tag/{typePath}/{Uri.EscapeDataString(filter)}";
            var uri = new Uri($"https://bgm.tv{path}?page={page}");
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Tags.Website] START type={typePath} page={page} filtered={!string.IsNullOrEmpty(filter)}");
            var html = await GetDiscoveryHtmlAsync(uri, "Tags");
            try
            {
                var result = TagIndexHtmlParser.Parse(html);
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Tags.Website] PARSED items={result.Items.Count} has_more={result.HasMore}");
                return result;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Tags.Website] PARSE_FAILED type={ex.GetType().Name} body_kind={DiscoveryBodyKind(html)}");
                throw;
            }
        }

        private async Task<string> GetDiscoveryHtmlAsync(Uri uri, string section)
        {
            if (_publicPageTransportOverride == null)
                throw new InvalidOperationException("页面缺少网页传输配置。");
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["User-Agent"] = "Bangumi UWP",
                ["Accept"] = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
                ["Accept-Language"] = "zh-CN,zh;q=0.9,en;q=0.8",
                ["Cache-Control"] = "no-cache",
                ["Pragma"] = "no-cache",
                ["Referer"] = "https://bgm.tv/"
            };
            var response = await _publicPageTransportOverride(uri, "GET", headers, null);
            LogDiscoveryResponse(section, "public", response);
            if (response?.StatusCode == 403 && _authenticatedHtmlTransportOverride != null)
            {
                try
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[{section}.Website] SESSION_FALLBACK_START reason=public_403");
                    var authenticated = await _authenticatedHtmlTransportOverride(uri, "GET", headers, null);
                    LogDiscoveryResponse(section, "website_session", authenticated);
                    if (authenticated != null && authenticated.StatusCode >= 200 && authenticated.StatusCode < 300)
                        return Encoding.UTF8.GetString(authenticated.Body ?? Array.Empty<byte>());
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[{section}.Website] SESSION_FALLBACK_FAILED reason=http_status");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[{section}.Website] SESSION_FALLBACK_FAILED type={ex.GetType().Name}");
                }
            }
            if (response == null || response.StatusCode < 200 || response.StatusCode >= 300)
                throw new HttpRequestException($"网页请求失败，HTTP {response?.StatusCode ?? 0}。");
            return Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
        }

        private static void LogDiscoveryResponse(string section, string source, ApiTransportResponse response)
        {
            string mitigated = null;
            if (response?.Headers != null)
                foreach (var header in response.Headers)
                    if (string.Equals(header.Key, "cf-mitigated", StringComparison.OrdinalIgnoreCase)) mitigated = header.Value;
            var html = Encoding.UTF8.GetString(response?.Body ?? Array.Empty<byte>());
            Bangumi.Api.Common.DebugOutput.WriteLine($"[{section}.Website] RESPONSE source={source} status={response?.StatusCode ?? 0} bytes={response?.Body?.Length ?? 0} body_kind={DiscoveryBodyKind(html)} cf_challenge={string.Equals(mitigated, "challenge", StringComparison.OrdinalIgnoreCase)}");
        }

        private static string DiscoveryBodyKind(string html)
        {
            if (string.IsNullOrWhiteSpace(html)) return "empty";
            if (html.IndexOf("cf-chl-", StringComparison.OrdinalIgnoreCase) >= 0 ||
                html.IndexOf("challenge-platform", StringComparison.OrdinalIgnoreCase) >= 0 ||
                html.IndexOf("just a moment", StringComparison.OrdinalIgnoreCase) >= 0) return "challenge";
            if (Regex.IsMatch(html, @"\bid\s*=\s*['""]browserItemList['""]", RegexOptions.IgnoreCase)) return "ranking";
            if (Regex.IsMatch(html, @"\bid\s*=\s*['""]tagList['""]", RegexOptions.IgnoreCase)) return "tags";
            if (Regex.IsMatch(html, @"<form\b[^>]*(?:/login|id\s*=\s*['""]login)", RegexOptions.IgnoreCase)) return "login";
            return "other";
        }

        public async Task<List<Watching>> Watching()
        {
            var url = $"{HOST}/user/{_bgmOAuth.MyToken.UserId}/collection"
                .SetQueryParams(new
                {
                    cat = "all_watching",
                    responseGroup = "medium"
                }).ToString();
            List<Watching> result = await GetReadOnlyJsonAsync<List<Watching>>(url) ?? new List<Watching>();
            foreach (var watching in result)
            {
                watching.Subject.Name = System.Net.WebUtility.HtmlDecode(watching.Subject.Name);
                watching.Subject.NameCn = System.Net.WebUtility.HtmlDecode(watching.Subject.NameCn);
                watching.Subject.Images?.ConvertImageHttpToHttps();
            }
            return _bgmCache.UpdateWatching(result);
        }

        /// <summary>
        /// 获取指定类别收藏信息。
        /// </summary>
        /// <param name="subjectType"></param>
        /// <returns></returns>
        public async Task<CollectionE> Collections(SubjectType subjectType)
        {
            return await Collections(subjectType, false);
        }

        public async Task<CollectionE> Collections(SubjectType subjectType, bool refresh)
        {
            if (!refresh)
            {
                var cached = _bgmCache.Collections(subjectType);
                if (cached != null) return cached;
            }

            var userId = _bgmOAuth.MyToken.UserId;
            var accessToken = _bgmOAuth.MyToken.Token;
            var readVersion = GetUserCollectionReadVersion();
            var result = await ReadCollectionWithWebsiteFallbackAsync(
                () => FetchCollectionPreviewApiAsync(userId, subjectType),
                () => FetchCollectionPreviewWebsiteAsync(userId.ToString(), subjectType), "preview");
            if (!IsCurrentUserRead(readVersion, userId, accessToken))
                throw new OperationCanceledException("登录用户或收藏数据已改变。");
            return _bgmCache.UpdateCollections(subjectType, result);
        }

        private async Task<CollectionE> FetchCollectionPreviewApiAsync(int userId, SubjectType subjectType)
        {
            var url = $"{HOST}/user/{userId}/collections/{subjectType.GetValue()}"
                .SetQueryParams(new
                {
                    app_id = _bgmOAuth.ClientId,
                    max_results = 5
                }).ToString();
            var result = (await GetReadOnlyJsonAsync<List<CollectionE>>(url))?.FirstOrDefault();
            if (result?.Collects == null) throw new FormatException("收藏概览响应无效。");
            foreach (var group in result.Collects)
            {
                group.Items ??= new List<SubjectBaseE>();
                foreach (var item in group.Items)
                {
                    if (item.Subject == null) continue;
                    item.Subject.Name = System.Net.WebUtility.HtmlDecode(item.Subject.Name);
                    item.Subject.NameCn = System.Net.WebUtility.HtmlDecode(item.Subject.NameCn);
                    item.Subject.Images?.ConvertImageHttpToHttps();
                    item.ShowCollectionDetails = false;
                }
            }
            return result;
        }

        public async Task<Collection> Collections(SubjectType subjectType, CollectionStatusType status, int offset, int limit)
        {
            var userId = _bgmOAuth.MyToken?.UserId ?? 0;
            if (userId <= 0) throw new InvalidOperationException("请先登录 Bangumi 账号。");
            var accessToken = _bgmOAuth.MyToken.Token;
            var readVersion = GetUserCollectionReadVersion();
            var result = await ReadCollectionWithWebsiteFallbackAsync(async () =>
            {
                var user = await User();
                if (string.IsNullOrWhiteSpace(user?.UserName))
                    throw new InvalidOperationException("Unable to resolve the current Bangumi username.");
                return await FetchCollectionsPageAsync(user.UserName, subjectType, status, offset, limit);
            }, () => FetchCollectionsWebsiteAsync(userId.ToString(), subjectType, status, offset, limit), "page");
            if (!IsCurrentUserRead(readVersion, userId, accessToken))
                throw new OperationCanceledException("登录用户或收藏数据已改变。");
            return result;
        }

        public Task<Collection> Collections(string username, SubjectType subjectType, CollectionStatusType status, int offset, int limit)
        {
            if (string.IsNullOrWhiteSpace(username))
                throw new ArgumentException("A Bangumi username is required.", nameof(username));
            return ReadCollectionWithWebsiteFallbackAsync(
                () => FetchCollectionsPageAsync(username, subjectType, status, offset, limit),
                () => FetchCollectionsWebsiteAsync(username, subjectType, status, offset, limit), "user-page");
        }

        public async Task<UserProfileHtml> UserProfile(string username)
        {
            if (string.IsNullOrWhiteSpace(username))
            {
                throw new ArgumentException("A Bangumi username is required.", nameof(username));
            }

            var uri = new Uri($"https://bgm.tv/user/{Uri.EscapeDataString(username)}");
            var html = await GetPublicHtmlAsync(uri, "TimeMachine.Profile");

            var profile = UserProfileHtmlParser.Parse(html);
            return profile;
        }

        public async Task<List<PublicTimelineEntry>> PublicTimeline(PublicTimelineScope scope = PublicTimelineScope.All, int page = 1)
        {
            if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
            var loggedInScope = scope == PublicTimelineScope.Friends || scope == PublicTimelineScope.Self;
            if (loggedInScope && (!_bgmOAuth.IsLogin || _bgmOAuth.MyToken == null))
                throw new InvalidOperationException("请先登录 Bangumi 账号后查看好友或自己的时间胶囊。");

            string username = null;
            if (scope == PublicTimelineScope.Self)
            {
                var user = await User();
                username = user?.UserName;
                if (string.IsNullOrWhiteSpace(username))
                    throw new InvalidOperationException("无法读取当前账号的 Bangumi 用户名。");
            }

            var uri = scope == PublicTimelineScope.Self
                ? new Uri($"https://bgm.tv/user/{Uri.EscapeDataString(username)}/timeline?type=all&page={page}&ajax=1")
                : new Uri($"https://bgm.tv/timeline?type=all&page={page}");
            var logPrefix = "Timeline." + scope;
            var html = loggedInScope
                ? await GetAuthenticatedHtmlAsync(uri, logPrefix)
                : await GetPublicHtmlAsync(uri, logPrefix);
            var entries = PublicTimelineHtmlParser.Parse(html, page, scope == PublicTimelineScope.Self, out var reactionDiagnostics);
            if (loggedInScope)
            {
                var current = await GetCurrentUserForManagementAsync();
                foreach (var entry in entries)
                    entry.CanDelete = IsSiteActionUrl(entry.DeleteUrl) &&
                        (current != null && (scope == PublicTimelineScope.Self || IsCurrentUser(entry.AuthorUserId, current)));
            }
#if BANGUMI_DEBUG_OUTPUT
            var avatarVisible = entries.Where(entry => entry.ShowAvatar).ToList();
            var avatarValid = avatarVisible.Count(entry => Uri.TryCreate(entry.AvatarUrl, UriKind.Absolute, out var imageUri) &&
                (imageUri.Scheme == Uri.UriSchemeHttp || imageUri.Scheme == Uri.UriSchemeHttps));
            var avatarHosts = avatarVisible.Select(entry => Uri.TryCreate(entry.AvatarUrl, UriKind.Absolute, out var imageUri) ? imageUri.Host : null)
                .Where(host => !string.IsNullOrEmpty(host)).GroupBy(host => host)
                .Select(group => group.Key + ":" + group.Count());
            Bangumi.Api.Common.DebugOutput.WriteLine($"[{logPrefix}] AVATARS page={page} entries={entries.Count} visible={avatarVisible.Count} empty={avatarVisible.Count(entry => string.IsNullOrWhiteSpace(entry.AvatarUrl))} valid_http={avatarValid} hosts={string.Join(",", avatarHosts)}");
#endif
            var parsedComments = entries.Count(entry => !string.IsNullOrWhiteSpace(entry.Comment));
            var parsedReplyBodies = entries.Count(entry => !string.IsNullOrWhiteSpace(entry.ReplyContent));
            var parsedReplyLinks = entries.Count(entry => entry.CanViewReplies);
            var parsedReactionRows = entries.Count(entry => entry.Reactions != null && entry.Reactions.Count > 0);
            var parsedReactionItems = entries.Sum(entry => entry.Reactions?.Count ?? 0);
            var replyDiagnostics = $"[{logPrefix}] REPLIES page={page} {PublicTimelineHtmlParser.GetReplySourceSummary(html)} parsedComments={parsedComments} parsedReplyBodies={parsedReplyBodies} parsedReplyLinks={parsedReplyLinks} canReply={entries.Count(entry => entry.CanReply)} canViewReplies={parsedReplyLinks} canLike={entries.Count(entry => entry.CanLike)}";
            var reactionLog = $"[{logPrefix}] REACTIONS page={page} {reactionDiagnostics} parsedRows={parsedReactionRows} parsedItems={parsedReactionItems}";
#if DEBUG && !BANGUMI_DEBUG_OUTPUT
            System.Diagnostics.Debug.WriteLine(replyDiagnostics);
            System.Diagnostics.Debug.WriteLine(reactionLog);
#endif
            Bangumi.Api.Common.DebugOutput.WriteLine(replyDiagnostics);
            Bangumi.Api.Common.DebugOutput.WriteLine(reactionLog);
            return entries;
        }

        public async Task<List<PublicTimelineEntry>> UserTimeline(string username, int page = 1)
        {
            if (string.IsNullOrWhiteSpace(username)) throw new ArgumentException("A Bangumi username is required.", nameof(username));
            if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
            var uri = new Uri($"https://bgm.tv/user/{Uri.EscapeDataString(username)}/timeline?type=all&page={page}&ajax=1");
            var html = _bgmOAuth.IsLogin
                ? await GetAuthenticatedHtmlAsync(uri, "Timeline.User")
                : await GetPublicHtmlAsync(uri, "Timeline.User");
            var entries = PublicTimelineHtmlParser.Parse(html, page, true, out var diagnostics);
            if (_bgmOAuth.IsLogin)
            {
                var current = await GetCurrentUserForManagementAsync();
                if (IsCurrentUser(username, current))
                    foreach (var entry in entries) entry.CanDelete = IsSiteActionUrl(entry.DeleteUrl);
            }
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.User] PARSED page={page} entries={entries.Count} {diagnostics}");
            return entries;
        }

        public async Task<bool> CreateTimelineSay(string content)
        {
            if (!_bgmOAuth.IsLogin) throw new InvalidOperationException("请先登录后发表吐槽。");
            if (string.IsNullOrWhiteSpace(content)) throw new ArgumentException("吐槽内容不能为空。", nameof(content));
            var formHash = await GetTimelineActionFormHashAsync();
            var body = await EncodeFormAsync(new[]
            {
                new KeyValuePair<string, string>("say_input", content.Trim()),
                new KeyValuePair<string, string>("formhash", formHash),
                new KeyValuePair<string, string>("submit", "submit")
            });
            var response = await SendAuthenticatedTimelineActionAsync(
                new Uri("https://bgm.tv/update/user/say?ajax=1"), "POST", body,
                "https://bgm.tv/timeline?type=say", "Timeline.Say");
            ValidateTimelineActionResponse(response, "吐槽发送失败。");
            try
            {
                using (var document = JsonDocument.Parse(response.Body ?? Array.Empty<byte>()))
                {
                    if (document.RootElement.ValueKind == JsonValueKind.Object &&
                        document.RootElement.TryGetProperty("status", out var status) &&
                        status.ValueKind == JsonValueKind.String && status.GetString() == "ok") return true;
                }
            }
            catch (JsonException) { }
            throw new InvalidOperationException("服务器未确认发送结果，请检查个人时间胶囊后再试。");
        }

        public async Task<bool> ReplyToTimeline(PublicTimelineEntry entry, string content)
        {
            return await ReplyToTimeline(entry, content, (PublicTimelineReply)null);
        }

        public async Task<TimelineStatusDetail> TimelineStatus(string url, bool useWebsiteSession)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                !string.Equals(uri.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase) || !uri.IsDefaultPort ||
                !Regex.IsMatch(uri.AbsolutePath, @"^/user/[^/]+/timeline/status/[0-9]+/?$", RegexOptions.IgnoreCase))
                throw new ArgumentException("吐槽链接无效。", nameof(url));
            var pageUri = new Uri(uri.GetLeftPart(UriPartial.Path));
            var html = useWebsiteSession ? await GetAuthenticatedHtmlAsync(pageUri, "Timeline.Status")
                                         : await GetPublicHtmlAsync(pageUri, "Timeline.Status");
            var detail = PublicTimelineHtmlParser.ParseTimelineStatus(html, pageUri);
            detail.Entry.CanReply = useWebsiteSession && detail.Entry.CanReply;
            return detail;
        }

        public async Task<List<PublicTimelineReply>> TimelineReplies(PublicTimelineEntry entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.ReplyUrl) ||
                !Uri.TryCreate(entry.ReplyUrl, UriKind.Absolute, out var uri) ||
                !string.Equals(uri.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("这条动态没有可用的回复页面地址，请刷新时间胶囊后重试。", nameof(entry));

            var html = await GetPublicHtmlAsync(uri, "Timeline.Replies");
            var replies = PublicTimelineHtmlParser.ParseTimelineReplies(html);
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Replies] FETCHED count={replies.Count} expected={entry.ReplyCount}");
            return replies;
        }

        public async Task<bool> ReplyToTimeline(PublicTimelineEntry entry, string content, PublicTimelineReply replyTo)
        {
            if (entry == null || !long.TryParse(entry.TimelineId, out var timelineId) || timelineId <= 0)
                throw new ArgumentException("这条动态缺少有效的编号，无法回复。", nameof(entry));
            if (string.IsNullOrWhiteSpace(content))
                throw new ArgumentException("评论内容不能为空。", nameof(content));

            var formHash = await GetTimelineActionFormHashAsync();
            var uri = new Uri($"https://bgm.tv/timeline/{timelineId}/new_reply?ajax=1");
            var replyContent = content.Trim();
            if (replyTo != null)
            {
                var userId = (replyTo.UserId ?? string.Empty).Trim();
                if (!Regex.IsMatch(userId, @"\A[A-Za-z0-9_-]+\z"))
                    throw new InvalidOperationException("无法确认这条回复作者的 Bangumi 用户 ID，已取消 @ 提及以避免发错对象。");

                // Convert the visible @id prefix to Bangumi's explicit user BBCode mention.
                var atPrefix = "@" + userId;
                if (Regex.IsMatch(replyContent, "^" + Regex.Escape(atPrefix) + "(?:\\s|$)", RegexOptions.IgnoreCase))
                    replyContent = replyContent.Substring(atPrefix.Length).TrimStart();
                var mention = "[user=" + userId + "]" + (replyTo.UserName ?? userId).Replace("[", "(").Replace("]", ")") + "[/user]";
                if (!replyContent.StartsWith("[user=" + userId + "]", StringComparison.OrdinalIgnoreCase))
                    replyContent = mention + (replyContent.Length == 0 ? string.Empty : " " + replyContent);
            }
            var body = await EncodeFormAsync(new[]
            {
                new KeyValuePair<string, string>("content", replyContent),
                new KeyValuePair<string, string>("formhash", formHash),
                new KeyValuePair<string, string>("submit", "submit")
            });
            var response = await SendAuthenticatedTimelineActionAsync(uri, "POST", body,
                "https://bgm.tv/timeline", "Timeline.Reply");
            return ValidateTimelineActionResponse(response, "评论未能发送。");
        }

        public async Task<bool> LikeTimeline(PublicTimelineEntry entry, string value)
        {
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));
            return await LikeTimeline(entry.LikeMainId, entry.LikeRelatedId, value, entry.LikeType);
        }

        public async Task<bool> LikeTimeline(PublicTimelineReaction reaction)
        {
            if (reaction == null)
                throw new ArgumentNullException(nameof(reaction));
            return await LikeTimeline(reaction.MainId, reaction.RelatedId, reaction.Value, reaction.LikeType);
        }

        private async Task<bool> LikeTimeline(string mainId, string relatedIdValue, string value, int likeType)
        {
            if (likeType != 40 && likeType != 50)
                throw new ArgumentException("不支持此表情类型。", nameof(likeType));
            if (!long.TryParse(mainId, out var timelineId) || timelineId <= 0)
                throw new ArgumentException("这条动态缺少有效的编号，无法发表情。", nameof(mainId));
            if (!long.TryParse(relatedIdValue, out var relatedId) || relatedId <= 0)
                throw new InvalidOperationException("这条动态没有可用的表情关联编号，请刷新时间胶囊后重试。");
            if (!new[] { "0", "104", "54", "140", "122", "90", "88", "80" }.Contains(value))
                throw new ArgumentException("不支持此表情。", nameof(value));

            var formHash = await GetTimelineActionFormHashAsync();
            var uri = new Uri("https://bgm.tv/like?type=" + likeType + "&main_id=" + timelineId + "&id=" + relatedId +
                "&value=" + Uri.EscapeDataString(value) + "&gh=" + Uri.EscapeDataString(formHash) + "&ajax=1");
            var response = await SendAuthenticatedTimelineActionAsync(uri, "POST", null,
                "https://bgm.tv/timeline", "Timeline.Like");
            return ValidateTimelineActionResponse(response, "表情未能发送。");
        }

        private async Task<string> GetTimelineActionFormHashAsync()
        {
            var uri = new Uri("https://bgm.tv/timeline?type=say");
            var response = await SendAuthenticatedTimelineActionAsync(uri, "GET", null,
                "https://bgm.tv/timeline", "Timeline.FormHash");
            if (response.StatusCode < 200 || response.StatusCode > 299)
                throw new HttpRequestException($"获取时间胶囊操作凭证失败，HTTP {response.StatusCode}。");
            var formHash = PublicTimelineHtmlParser.ParseFormHash(Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>()));
            if (string.IsNullOrWhiteSpace(formHash))
                throw new InvalidOperationException("网页没有返回操作凭证，请重新登录后再试。");
            return formHash;
        }

        private async Task<ApiTransportResponse> SendAuthenticatedTimelineActionAsync(
            Uri uri, string method, byte[] body, string referer, string logPrefix)
        {
            if (_authenticatedHtmlTransportOverride == null)
                throw new InvalidOperationException("请先通过新版登录完成网站登录和授权，才能评论或发表情。");

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Accept"] = "application/json, text/javascript, */*; q=0.01",
                ["Referer"] = referer
            };
            if (string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
            {
                headers["Content-Type"] = "application/x-www-form-urlencoded; charset=UTF-8";
                headers["Origin"] = "https://bgm.tv";
                headers["X-Requested-With"] = "XMLHttpRequest";
            }

            var response = await _authenticatedHtmlTransportOverride(uri, method, headers, body);
            if (response == null) throw new InvalidOperationException("时间胶囊操作没有收到服务器响应。");
            return response;
        }

        private static bool ValidateTimelineActionResponse(ApiTransportResponse response, string failureMessage)
        {
            if (response == null || response.StatusCode < 200 || response.StatusCode > 299)
                throw new HttpRequestException($"{failureMessage} HTTP {response?.StatusCode ?? 0}。");

            var body = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
            var status = Regex.Match(body, "\\\"status\\\"\\s*:\\s*\\\"(?<value>[^\\\"]+)\\\"",
                RegexOptions.IgnoreCase);
            if (status.Success && !string.Equals(status.Groups["value"].Value, "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(failureMessage);
            if (Regex.IsMatch(body, "<form[^>]+(?:id|action)=[\\\"'](?:login|/login)", RegexOptions.IgnoreCase))
                throw new InvalidOperationException("网站登录会话已失效，请重新登录后重试。");
            return true;
        }

        private static void ValidateCommentActionResponse(ApiTransportResponse response, string failureMessage)
        {
            if (response?.StatusCode != 302 && response?.StatusCode != 303)
            {
                ValidateTimelineActionResponse(response, failureMessage);
                return;
            }

            var location = response.Headers?.FirstOrDefault(header =>
                string.Equals(header.Key, "Location", StringComparison.OrdinalIgnoreCase)).Value;
            if (string.IsNullOrWhiteSpace(location) ||
                !Uri.TryCreate(new Uri("https://bgm.tv/"), location, out var target) ||
                target.Scheme != Uri.UriSchemeHttps ||
                !string.Equals(target.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrEmpty(target.UserInfo))
                throw new InvalidOperationException("服务器返回了无法确认的跳转，请刷新页面检查操作结果。");

            if (target.AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase) ||
                target.AbsolutePath.StartsWith("/oauth", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("网站登录会话可能已失效，请重新登录后检查操作结果。");
        }

        public async Task<List<UserMonoItem>> UserMono(string userId, bool isCharacter, int page = 1)
        {
            if (string.IsNullOrWhiteSpace(userId)) throw new ArgumentException("A user identifier is required.", nameof(userId));
            if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
            var uri = new Uri($"https://bgm.tv/user/{Uri.EscapeDataString(userId)}/mono/{(isCharacter ? "character" : "person")}?page={page}");
            string html;
            if (_bgmOAuth.IsLogin)
            {
                try { html = await GetAuthenticatedHtmlAsync(uri, "User.Mono"); }
                catch { html = await GetPublicHtmlAsync(uri, "User.Mono.Public"); }
            }
            else html = await GetPublicHtmlAsync(uri, "User.Mono");
            var items = UserMonoHtmlParser.Parse(html, isCharacter);
            Bangumi.Api.Common.DebugOutput.WriteLine($"[User.Mono] PARSED type={(isCharacter ? "character" : "person")} page={page} count={items.Count}");
            return items;
        }

        public async Task<List<UserFriend>> UserFriends(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                throw new ArgumentException("A Bangumi user identifier is required.", nameof(userId));

            var uri = new Uri($"https://bgm.tv/user/{Uri.EscapeDataString(userId)}/friends");
            var html = await GetPublicHtmlAsync(uri, "Friends");
            return UserFriendsHtmlParser.Parse(html, out _);
        }

        public async Task<List<UserBlogEntry>> UserBlogs(string username, int page = 1)
        {
            if (string.IsNullOrWhiteSpace(username))
                throw new ArgumentException("A Bangumi username is required.", nameof(username));
            if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));

            var uri = new Uri($"https://bgm.tv/user/{Uri.EscapeDataString(username)}/blog?page={page}");
            var html = await GetPublicHtmlAsync(uri, "UserBlogs");
            return UserBlogsHtmlParser.Parse(html);
        }

        public async Task<UserBlogDetail> UserBlog(int blogId, bool useWebsiteSession = false)
        {
            if (blogId <= 0) throw new ArgumentOutOfRangeException(nameof(blogId));
            var uri = new Uri($"https://bgm.tv/blog/{blogId}");
            var html = useWebsiteSession
                ? await GetAuthenticatedHtmlAsync(uri, "UserBlog.Detail")
                : await GetPublicHtmlAsync(uri, "UserBlog.Detail");
            var detail = UserBlogsHtmlParser.ParseDetail(html, blogId);
            detail.CanInteract = useWebsiteSession;
            if (detail.ArticleReaction != null)
            {
                detail.ArticleReaction.CanReact = useWebsiteSession && detail.ArticleReaction.CanReact;
                foreach (var reaction in detail.ArticleReaction.Reactions)
                    reaction.CanInteract = detail.ArticleReaction.CanReact;
            }
            var currentUser = useWebsiteSession && _bgmOAuth.IsLogin ? await GetCurrentUserForManagementAsync() : null;
            foreach (var reply in detail.Replies)
            {
                reply.CanManage = IsCurrentUser(reply.UserId, currentUser) && IsSiteActionUrl(reply.DeleteUrl) && long.TryParse(reply.Id, out var ownPostId) && ownPostId > 0;
                reply.CanInteract = useWebsiteSession;
                reply.CanReply = useWebsiteSession && reply.CanReply;
                foreach (var reaction in reply.Reactions)
                    reaction.CanInteract = useWebsiteSession && reply.CanReact;
                reply.CanReact = useWebsiteSession && reply.CanReact;
            }
            return detail;
        }

        private async Task<User> GetCurrentUserForManagementAsync()
        {
            if (!_bgmOAuth.IsLogin || _bgmOAuth.MyToken == null) return null;
            try { return await User(); }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Content.Manage] USER_LOOKUP_FAILED type={ex.GetType().Name}");
                return null;
            }
        }

        private static bool IsCurrentUser(string id, User user)
        {
            return user != null && !string.IsNullOrWhiteSpace(id) &&
                (string.Equals(id, user.UserName, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(id, user.Id.ToString(), StringComparison.Ordinal));
        }

        private static bool IsSiteActionUrl(string url)
        {
            return Uri.TryCreate(new Uri("https://bgm.tv/"), url ?? string.Empty, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps && uri.Host.Equals("bgm.tv", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(url) && string.IsNullOrEmpty(uri.UserInfo);
        }

        public async Task<bool> DeleteTimeline(PublicTimelineEntry entry)
        {
            if (!_bgmOAuth.IsLogin || entry == null || !entry.CanDelete || !IsSiteActionUrl(entry.DeleteUrl))
                throw new InvalidOperationException("没有可用的动态删除入口。");
            var uri = new Uri(entry.DeleteUrl + (entry.DeleteUrl.Contains("?") ? "&" : "?") + "ajax=1");
            var response = await SendAuthenticatedTimelineActionAsync(uri, "POST", null, "https://bgm.tv/timeline", "Timeline.Delete");
            ValidateTimelineActionResponse(response, "动态删除失败。");
            var body = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
            if (!Regex.IsMatch(body, "\"status\"\\s*:\\s*\"ok\"", RegexOptions.IgnoreCase))
                throw new InvalidOperationException("服务器未确认动态已删除，请刷新后检查。");
            return true;
        }

        private async Task<BlogReplyEntry> GetOwnBlogReplyAsync(int blogId, BlogReplyEntry reply)
        {
            if (reply == null || !reply.CanManage) throw new InvalidOperationException("没有可用的评论管理入口。");
            var detail = await UserBlog(blogId, true);
            var current = detail.Replies.FirstOrDefault(item => item.Id == reply.Id && item.CanManage);
            if (current == null) throw new InvalidOperationException("评论已不存在，或当前账号无法操作该评论。");
            return current;
        }

        public async Task<string> GetBlogReplyEdit(int blogId, BlogReplyEntry reply)
        {
            var own = await GetOwnBlogReplyAsync(blogId, reply);
            var uri = new Uri("https://bgm.tv/blog/reply/edit/" + own.Id);
            var html = await GetAuthenticatedHtmlAsync(uri, "UserBlog.EditForm");
            var form = Regex.Match(html, @"<form\b(?=[^>]*\bid\s*=\s*['""]ModifyReplyForm['""])[^>]*>[\s\S]*?</form\s*>", RegexOptions.IgnoreCase).Value;
            var content = Regex.Match(form, @"<textarea\b(?=[^>]*(?:\bid|\bname)\s*=\s*['""]content['""])[^>]*>(?<text>[\s\S]*?)</textarea\s*>", RegexOptions.IgnoreCase);
            if (!content.Success) throw new InvalidOperationException("网站未提供编辑表单，该评论可能已不允许修改。");
            return WebUtility.HtmlDecode(content.Groups["text"].Value);
        }

        public async Task<bool> EditBlogReply(int blogId, BlogReplyEntry reply, string content, string formHash)
        {
            var own = await GetOwnBlogReplyAsync(blogId, reply);
            if (string.IsNullOrWhiteSpace(content)) throw new ArgumentException("评论内容不能为空。", nameof(content));
            formHash = await EnsureBlogFormHashAsync(blogId, formHash);
            var body = await EncodeFormAsync(new[] { new KeyValuePair<string, string>("content", content),
                new KeyValuePair<string, string>("formhash", formHash), new KeyValuePair<string, string>("submit", "改好了") });
            var response = await SendAuthenticatedTimelineActionAsync(new Uri("https://bgm.tv/blog/reply/edit/" + own.Id), "POST", body,
                "https://bgm.tv/blog/" + blogId, "UserBlog.Edit");
            ValidateCommentActionResponse(response, "评论编辑失败。");
            return true;
        }

        public async Task<bool> DeleteBlogReply(int blogId, BlogReplyEntry reply)
        {
            var own = await GetOwnBlogReplyAsync(blogId, reply);
            var uri = new Uri(new Uri("https://bgm.tv/"), own.DeleteUrl);
            var response = await SendAuthenticatedTimelineActionAsync(uri, "GET", null, "https://bgm.tv/blog/" + blogId, "UserBlog.Delete");
            ValidateCommentActionResponse(response, "评论删除失败。");
            var refreshed = await UserBlog(blogId, true);
            if (refreshed.Replies.Any(item => item.Id == own.Id))
                throw new InvalidOperationException("服务器未确认评论已删除，请刷新后检查。");
            return true;
        }

        public async Task<bool> ReplyToBlog(int blogId, string content, string formHash, BlogReplyEntry reply = null)
        {
            if (blogId <= 0) throw new ArgumentOutOfRangeException(nameof(blogId));
            if (string.IsNullOrWhiteSpace(content)) throw new ArgumentException("吐槽内容不能为空。", nameof(content));
            formHash = await EnsureBlogFormHashAsync(blogId, formHash);
            var uri = new Uri($"https://bgm.tv/blog/entry/{blogId}/new_reply?ajax=1");
            var fields = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("content", content.Trim()),
                new KeyValuePair<string, string>("related_photo", "0"),
                new KeyValuePair<string, string>("lastview", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()),
                new KeyValuePair<string, string>("formhash", formHash),
                new KeyValuePair<string, string>("submit", "submit")
            };
            if (reply != null)
            {
                if (!reply.CanReply || !long.TryParse(reply.ReplyRelatedId, out var related) || related <= 0 ||
                    !long.TryParse(reply.ReplySubUserId, out _) || !long.TryParse(reply.ReplyPostUserId, out _))
                    throw new ArgumentException("该评论没有有效的回复入口。", nameof(reply));
                fields.Add(new KeyValuePair<string, string>("related", reply.ReplyRelatedId));
                fields.Add(new KeyValuePair<string, string>("sub_reply_uid", reply.ReplySubUserId));
                fields.Add(new KeyValuePair<string, string>("post_uid", reply.ReplyPostUserId));
            }
            var body = await EncodeFormAsync(fields);
            var response = await SendAuthenticatedTimelineActionAsync(uri, "POST", body,
                $"https://bgm.tv/blog/{blogId}", "UserBlog.Reply");
            return ValidateTimelineActionResponse(response, "日志吐槽发送失败。");
        }

        public async Task<bool> LikeBlogReply(int blogId, string mainId, string relatedId, int likeType, string value, string formHash)
        {
            if (blogId <= 0) throw new ArgumentOutOfRangeException(nameof(blogId));
            if (!long.TryParse(relatedId, out var floor) || floor <= 0 ||
                !long.TryParse(mainId, out var main) || main <= 0 || (likeType != 8 && likeType != 20 && likeType != 21))
                throw new ArgumentException("日志回复缺少有效楼层编号。", nameof(relatedId));
            if (!new[] { "0", "79", "54", "140", "62", "122", "104", "80", "141", "88", "85", "90" }.Contains(value))
                throw new ArgumentException("不支持此 Bangumi 表情。", nameof(value));
            formHash = await EnsureBlogFormHashAsync(blogId, formHash);
            var uri = new Uri("https://bgm.tv/like?type=" + likeType + "&main_id=" + main + "&id=" + floor +
                "&value=" + Uri.EscapeDataString(value) + "&gh=" + Uri.EscapeDataString(formHash) + "&ajax=1");
            var response = await SendAuthenticatedTimelineActionAsync(uri, "POST", null,
                $"https://bgm.tv/blog/{blogId}", "UserBlog.Like");
            return ValidateTimelineActionResponse(response, "表情操作失败。");
        }

        private async Task<string> EnsureBlogFormHashAsync(int blogId, string formHash)
        {
            if (!string.IsNullOrWhiteSpace(formHash)) return formHash;
            var uri = new Uri($"https://bgm.tv/blog/{blogId}");
            var html = await GetAuthenticatedHtmlAsync(uri, "UserBlog.FormHash");
            formHash = PublicTimelineHtmlParser.ParseFormHash(html);
            if (string.IsNullOrWhiteSpace(formHash))
                throw new InvalidOperationException("日志页面未提供操作凭证，请重新登录后重试。");
            return formHash;
        }

        private async Task<string> GetPublicHtmlAsync(Uri uri, string logPrefix, bool searchRequest = false)
        {
            try
            {
                string html;
                if (_publicPageTransportOverride != null)
                {
                    // Search needs a synthetic rate-limit cookie; no account credentials are sent.
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["User-Agent"] = "Bangumi UWP",
                        ["Accept"] = "text/html"
                    };
                    if (searchRequest)
                        headers["Cookie"] = "chii_searchDateLine=" + (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 100);
                    var response = await _publicPageTransportOverride(uri, "GET", headers, null);
                    if (response == null || response.StatusCode < 200 || response.StatusCode > 299)
                    {
                        var statusCode = response?.StatusCode ?? 0;
                        if (logPrefix.StartsWith("User.Mono", StringComparison.Ordinal))
                            LogUserMonoRedirect(logPrefix, uri, response);
                        throw new HttpRequestException($"Bangumi public page request failed with HTTP {statusCode}.");
                    }
                    html = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
                }
                else
                {
                    throw new InvalidOperationException("A selected transport is required for public Bangumi HTML requests.");
                }

                return html;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[{logPrefix}] HTML_REQUEST_EXCEPTION type={ex.GetType().Name}");
                throw;
            }
        }

        private async Task<string> GetAuthenticatedHtmlAsync(Uri uri, string logPrefix)
        {
            if (_authenticatedHtmlTransportOverride == null)
                throw new InvalidOperationException("请先在账户菜单的“登录并授权”页完成网站登录。");

            try
            {
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Accept"] = "text/html,application/xhtml+xml"
                };
                var response = await _authenticatedHtmlTransportOverride(uri, "GET", headers, null);
                if (response == null || response.StatusCode < 200 || response.StatusCode > 299)
                {
                    var statusCode = response?.StatusCode ?? 0;
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[{logPrefix}] AUTHENTICATED_HTML_REQUEST_FAILED status={statusCode}");
                    if (logPrefix.StartsWith("User.Mono", StringComparison.Ordinal))
                        LogUserMonoRedirect(logPrefix, uri, response);
                    throw new HttpRequestException($"Bangumi authenticated timeline request failed with HTTP {statusCode}.");
                }

                return Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[{logPrefix}] AUTHENTICATED_HTML_REQUEST_EXCEPTION type={ex.GetType().Name}");
                throw;
            }
        }

        private static void LogUserMonoRedirect(string logPrefix, Uri requestUri, ApiTransportResponse response)
        {
            var status = response?.StatusCode ?? 0;
            var kind = "none";
            if (status >= 300 && status < 400)
            {
                string location = null;
                response.Headers?.TryGetValue("Location", out location);
                if (string.IsNullOrWhiteSpace(location)) kind = "missing";
                else if (!Uri.TryCreate(requestUri, location, out var target)) kind = "invalid";
                else if (!string.Equals(target.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                         !string.Equals(target.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase)) kind = "external";
                else if (target.AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase)) kind = "login";
                else if (target.AbsolutePath.StartsWith("/user/", StringComparison.OrdinalIgnoreCase)) kind = "user_page";
                else kind = "same_site_other";
            }
            Bangumi.Api.Common.DebugOutput.WriteLine($"[{logPrefix}] HTML_RESPONSE status={status} redirect={kind}");
        }

        private async Task<T> GetPublicJsonAsync<T>(Uri uri, string logPrefix)
        {
            if (_publicPageTransportOverride == null)
                throw new InvalidOperationException("A selected transport is required for public Bangumi API requests.");

            try
            {
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["User-Agent"] = "Bangumi UWP",
                    ["Accept"] = "application/json"
                };
                var response = await _publicPageTransportOverride(uri, "GET", headers, null);
                if (response == null || response.StatusCode < 200 || response.StatusCode > 299)
                {
                    var statusCode = response?.StatusCode ?? 0;
                    throw new HttpRequestException($"Bangumi public API request failed with HTTP {statusCode}.");
                }

                var json = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
                var result = JsonSerializer.Deserialize<T>(json, ReadOnlyApiJsonOptions);
                return result;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[{logPrefix}] REQUEST_EXCEPTION type={ex.GetType().Name}");
                throw;
            }
        }

        private async Task<T> GetAuthenticatedApiJsonAsync<T>(Uri uri, string logPrefix)
        {
            if (_apiTransportOverride == null)
                throw new InvalidOperationException("A selected transport is required for authenticated Bangumi API requests.");
            if (!_bgmOAuth.IsLogin || _bgmOAuth.MyToken == null)
                throw new InvalidOperationException("An authenticated Bangumi session is required for this request.");

            try
            {
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["User-Agent"] = "Bangumi UWP",
                    ["Accept"] = "application/json",
                    ["Authorization"] = $"Bearer {_bgmOAuth.MyToken.Token}"
                };
                var response = await _apiTransportOverride(uri, "GET", headers, null);
                if (response == null)
                    throw new InvalidOperationException("Bangumi API returned no response.");
                if (response.StatusCode == (int)HttpStatusCode.Unauthorized)
                {
                    await _bgmOAuth.CheckToken();
                    throw new BgmTokenRefreshedException("Token refreshed.");
                }
                if (response.StatusCode < 200 || response.StatusCode > 299)
                    throw new HttpRequestException($"Bangumi API request failed with HTTP {response.StatusCode}.");

                return JsonSerializer.Deserialize<T>(
                    Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>()), ReadOnlyApiJsonOptions);
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[{logPrefix}] AUTHENTICATED_JSON_FAILED host={uri.Host} path={SanitizeApiPath(uri)} type={ex.GetType().Name}");
                throw;
            }
        }

        private async Task<ApiJsonReadResult<T>> GetReadOnlyApiJsonResultAsync<T>(Uri uri, string logPrefix)
        {
            var mode = UseEchForApi ? "ECH" : "System";
            try
            {
                var response = await SendEchApiAsync(uri, "GET", allowNotFound: true);
                if (response.StatusCode == (int)HttpStatusCode.NotFound)
                    return new ApiJsonReadResult<T> { NotFound = true };
                return new ApiJsonReadResult<T>
                {
                    Value = JsonSerializer.Deserialize<T>(
                        Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>()), ReadOnlyApiJsonOptions)
                };
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[{logPrefix}] REQUEST_FAILED mode={mode} host={uri.Host} path={SanitizeApiPath(uri)} type={ex.GetType().Name}");
                throw;
            }
        }

        private async Task<ApiJsonReadResult<T>> GetAuthenticatedApiJsonResultAsync<T>(Uri uri, string logPrefix, string accessToken = null)
        {
            if (_apiTransportOverride == null)
                throw new InvalidOperationException("A selected transport is required for authenticated Bangumi API requests.");
            if (!_bgmOAuth.IsLogin || _bgmOAuth.MyToken == null)
                throw new InvalidOperationException("An authenticated Bangumi session is required for this request.");

            var mode = UseEchForApi ? "ECH" : "System";
            try
            {
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["User-Agent"] = "Bangumi UWP",
                    ["Accept"] = "application/json",
                    ["Authorization"] = $"Bearer {accessToken ?? _bgmOAuth.MyToken.Token}"
                };
                var response = await _apiTransportOverride(uri, "GET", headers, null);
                if (response == null)
                    throw new InvalidOperationException("Bangumi API returned no response.");
                if (response.StatusCode == (int)HttpStatusCode.Unauthorized)
                {
                    await _bgmOAuth.CheckToken();
                    throw new BgmTokenRefreshedException("Token refreshed.");
                }
                if (response.StatusCode == (int)HttpStatusCode.NotFound)
                    return new ApiJsonReadResult<T> { NotFound = true };
                if (response.StatusCode < 200 || response.StatusCode > 299)
                    throw new HttpRequestException($"Bangumi API request failed with HTTP {response.StatusCode}.");
                return new ApiJsonReadResult<T>
                {
                    Value = JsonSerializer.Deserialize<T>(
                        Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>()), ReadOnlyApiJsonOptions)
                };
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[{logPrefix}] REQUEST_FAILED mode={mode} host={uri.Host} path={SanitizeApiPath(uri)} type={ex.GetType().Name}");
                throw;
            }
        }

        private static string SanitizeApiPath(Uri uri)
        {
            var segments = uri?.AbsolutePath?.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();
            if (segments.Length >= 2 && string.Equals(segments[0], "user", StringComparison.OrdinalIgnoreCase))
                segments[1] = "{user}";
            if (segments.Length >= 3 && string.Equals(segments[0], "v0", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(segments[1], "users", StringComparison.OrdinalIgnoreCase))
                segments[2] = "{user}";
            return "/" + string.Join("/", segments);
        }

        private async Task<T> ReadUserDataWithFallbackAsync<T>(
            string section,
            string primaryName,
            Func<Task<T>> primaryRequest,
            string fallbackName,
            Func<Task<T>> fallbackRequest,
            Action<T> validate,
            Func<T, string> describe,
            long readVersion,
            int userId,
            string accessToken,
            CancellationToken cancellationToken)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var transportMode = UseEchForApi ? "ECH" : "System";
            bool IsCurrent() => IsCurrentUserRead(readVersion, userId, accessToken);
            var primaryTask = RunUserReadCandidateAsync(section, primaryName, primaryRequest, validate, transportMode);
            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            var first = await Task.WhenAny(primaryTask, timeoutTask);
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrent()) throw new OperationCanceledException("登录用户或收藏数据已改变。");

            Exception primaryFailure = null;
            Exception firstFallbackFailure = null;
            string fallbackReason;
            if (first == primaryTask)
            {
                try
                {
                    var result = await primaryTask;
                    validate(result);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsCurrent()) throw new OperationCanceledException("登录用户或收藏数据已改变。");
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.UserRead] SELECTED section={section} source={primaryName} transport={transportMode} fallback_reason=none elapsed_ms={timer.ElapsedMilliseconds} integrity=valid {describe(result)}");
                    return result;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsCurrent() && !IsAuthorizationReadFailure(ex))
                {
                    primaryFailure = ex;
                    fallbackReason = "primary_failed_" + ex.GetType().Name;
                }
                catch (Exception) when (cancellationToken.IsCancellationRequested || !IsCurrent())
                {
                    throw new OperationCanceledException("登录用户或收藏数据已改变。", cancellationToken);
                }
            }
            else
            {
                fallbackReason = "primary_slow_5s";
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrent()) throw new OperationCanceledException("登录用户或收藏数据已改变。");
            Bangumi.Api.Common.DebugOutput.WriteLine(
                $"[Subject.UserRead] FALLBACK_START section={section} primary={primaryName} fallback={fallbackName} transport={transportMode} reason={fallbackReason} elapsed_ms={timer.ElapsedMilliseconds}");
            var fallbackTask = RunUserReadCandidateAsync(section, fallbackName, fallbackRequest, validate, transportMode);
            var cancellationTask = Task.Delay(Timeout.Infinite, cancellationToken);
            var winner = await Task.WhenAny(primaryTask, fallbackTask, cancellationTask);
            if (winner == cancellationTask)
            {
                ObserveLateReadTask(primaryTask);
                ObserveLateReadTask(fallbackTask);
                cancellationToken.ThrowIfCancellationRequested();
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrent()) throw new OperationCanceledException("登录用户或收藏数据已改变。");

            if (winner == primaryTask)
            {
                try
                {
                    var result = await primaryTask;
                    validate(result);
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.UserRead] SELECTED section={section} source={primaryName} transport={transportMode} fallback_reason={fallbackReason} elapsed_ms={timer.ElapsedMilliseconds} integrity=valid {describe(result)}");
                    ObserveLateReadTask(fallbackTask);
                    return result;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsCurrent() && !IsAuthorizationReadFailure(ex))
                {
                    primaryFailure = ex;
                }
                catch (Exception) when (cancellationToken.IsCancellationRequested || !IsCurrent())
                {
                    throw new OperationCanceledException("登录用户或收藏数据已改变。", cancellationToken);
                }
            }
            else
            {
                try
                {
                    var result = await fallbackTask;
                    validate(result);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsCurrent()) throw new OperationCanceledException("登录用户或收藏数据已改变。");
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.UserRead] SELECTED section={section} source={fallbackName} transport={transportMode} fallback_reason={fallbackReason} elapsed_ms={timer.ElapsedMilliseconds} integrity=valid {describe(result)}");
                    ObserveLateReadTask(primaryTask);
                    return result;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsCurrent() && !(ex is BgmTokenRefreshedException))
                {
                    firstFallbackFailure = ex;
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.UserRead] CANDIDATE_FAILED section={section} source={fallbackName} transport={transportMode} elapsed_ms={timer.ElapsedMilliseconds} integrity=failed type={ex.GetType().Name}");
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.UserRead] WAIT_PRIMARY section={section} fallback_failed=true elapsed_ms={timer.ElapsedMilliseconds}");
                }
                catch (Exception) when (cancellationToken.IsCancellationRequested || !IsCurrent())
                {
                    throw new OperationCanceledException("登录用户或收藏数据已改变。", cancellationToken);
                }
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remainingTask = winner == primaryTask ? fallbackTask : primaryTask;
                if (await Task.WhenAny(remainingTask, cancellationTask) == cancellationTask)
                {
                    ObserveLateReadTask(remainingTask);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                var result = await remainingTask;
                validate(result);
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsCurrent()) throw new OperationCanceledException("登录用户或收藏数据已改变。");
                var source = winner == primaryTask ? fallbackName : primaryName;
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Subject.UserRead] SELECTED section={section} source={source} transport={transportMode} fallback_reason={fallbackReason} elapsed_ms={timer.ElapsedMilliseconds} integrity=valid {describe(result)}");
                return result;
            }
            catch (Exception fallbackFailure) when (!cancellationToken.IsCancellationRequested && IsCurrent() && !IsAuthorizationReadFailure(fallbackFailure))
            {
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Subject.UserRead] FAILED section={section} primary={primaryName} fallback={fallbackName} transport={transportMode} elapsed_ms={timer.ElapsedMilliseconds} integrity=failed primary_type={primaryFailure?.GetType().Name ?? "unknown"} fallback_type={fallbackFailure.GetType().Name}");
                throw new AggregateException($"{section}主接口和备用接口均未返回有效数据。", primaryFailure ?? fallbackFailure, firstFallbackFailure ?? fallbackFailure);
            }
        }

        private static bool IsAuthorizationReadFailure(Exception exception)
        {
            if (exception is BgmTokenRefreshedException) return true;
            if (exception is FlurlHttpException flurl &&
                (flurl.StatusCode == (int)HttpStatusCode.Unauthorized || flurl.StatusCode == (int)HttpStatusCode.Forbidden)) return true;
            if (exception is HttpRequestException request &&
                (request.Message.IndexOf("HTTP 401", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 request.Message.IndexOf("HTTP 403", StringComparison.OrdinalIgnoreCase) >= 0)) return true;
            return false;
        }

        private static async Task<T> RunUserReadCandidateAsync<T>(string section, string source, Func<Task<T>> request,
            Action<T> validate, string transportMode)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var result = await request();
                validate(result);
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Subject.UserRead] CANDIDATE section={section} source={source} transport={transportMode} elapsed_ms={timer.ElapsedMilliseconds} integrity=valid");
                return result;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Subject.UserRead] CANDIDATE section={section} source={source} transport={transportMode} elapsed_ms={timer.ElapsedMilliseconds} integrity=failed type={ex.GetType().Name}");
                throw;
            }
        }

        private long GetUserCollectionReadVersion() => Interlocked.Read(ref _userCollectionReadVersion);

        public long UserDataReadVersion => GetUserCollectionReadVersion();

        private long MarkUserCollectionChanged()
        {
            lock (_userCollectionReadSync)
                return Interlocked.Increment(ref _userCollectionReadVersion);
        }

        private bool IsCurrentUserRead(long readVersion, int userId, string accessToken = null) =>
            _bgmOAuth.IsLogin && _bgmOAuth.MyToken != null && _bgmOAuth.MyToken.UserId == userId &&
            (accessToken == null || string.Equals(_bgmOAuth.MyToken.Token, accessToken, StringComparison.Ordinal)) &&
            GetUserCollectionReadVersion() == readVersion;

        private async Task<T> ReadCollectionWithWebsiteFallbackAsync<T>(Func<Task<T>> primaryRead, Func<Task<T>> websiteRead, string section)
        {
            var primary = primaryRead();
            if (await Task.WhenAny(primary, Task.Delay(TimeSpan.FromSeconds(2))) == primary)
            {
                try { return await primary; }
                catch (Exception ex)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Collection.Read] PRIMARY_FAILED section={section} type={ex.GetType().Name}");
                }
            }
            var website = websiteRead();
            var pending = new List<Task<T>> { primary, website };
            var failures = new List<Exception>();
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending);
                pending.Remove(completed);
                try
                {
                    var result = await completed;
                    foreach (var remaining in pending) ObserveLateReadTask(remaining);
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Collection.Read] SELECTED section={section} source={(completed == primary ? "api" : "website")}");
                    return result;
                }
                catch (Exception ex)
                {
                    failures.Add(ex);
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Collection.Read] CANDIDATE_FAILED section={section} source={(completed == primary ? "api" : "website")} type={ex.GetType().Name}");
                }
            }
            throw new AggregateException("API 和网页收藏读取均失败。", failures);
        }

        private async Task<CollectionE> FetchCollectionPreviewWebsiteAsync(string username, SubjectType subjectType)
        {
            var statuses = new[] { CollectionStatusType.Wish, CollectionStatusType.Collect, CollectionStatusType.Do,
                CollectionStatusType.OnHold, CollectionStatusType.Dropped };
            var tasks = statuses.Select(status => FetchCollectionsWebsiteAsync(username, subjectType, status, 0, 5)).ToArray();
            var groups = await Task.WhenAll(tasks);
            foreach (var group in groups)
                foreach (var item in group.Items) item.ShowCollectionDetails = false;
            return new CollectionE { Type = (int)subjectType, Name = subjectType.GetDesc(), Collects = groups.ToList() };
        }

        private async Task<Collection> FetchCollectionsWebsiteAsync(string username, SubjectType subjectType,
            CollectionStatusType status, int offset, int limit)
        {
            if (offset < 0 || limit <= 0) throw new ArgumentOutOfRangeException(nameof(offset));
            const int websitePageSize = 24;
            var firstPage = offset / websitePageSize + 1;
            var skip = offset % websitePageSize;
            var items = new List<SubjectBaseE>();
            int? total = null;
            for (var page = firstPage; items.Count < skip + limit; page++)
            {
                var uri = new Uri($"https://bgm.tv/{subjectType.GetValue()}/list/{Uri.EscapeDataString(username)}/{status.GetValue()}?page={page}");
                string html;
                if (_bgmOAuth.IsLogin)
                {
                    try { html = await GetAuthenticatedHtmlAsync(uri, "Collection.Website"); }
                    catch { html = await GetPublicHtmlAsync(uri, "Collection.Website.Public"); }
                }
                else html = await GetPublicHtmlAsync(uri, "Collection.Website");
                var parsed = UserCollectionHtmlParser.Parse(html, subjectType, status);
                if (total.HasValue && total.Value != parsed.Count)
                    throw new InvalidOperationException("读取期间收藏数量发生变化，请刷新重试。");
                total = parsed.Count;
                items.AddRange(parsed.Items);
                if (parsed.Items.Count == 0 || page * websitePageSize >= total.Value) break;
                if (parsed.Items.Count != websitePageSize)
                    throw new FormatException("收藏网页分页不完整。");
            }
            var selected = items.Skip(skip).Take(limit).ToList();
            if (selected.Count != Math.Min(limit, Math.Max(0, (total ?? 0) - offset)))
                throw new FormatException("收藏网页返回的条目数量不完整。");
            return new Collection
            {
                Status = new CollectionStatus { Id = status, Type = status.GetValue(), Name = status.GetDesc(subjectType) },
                Count = total ?? 0, Items = selected, FetchedOffset = offset, FetchedCount = selected.Count
            };
        }

        private async Task<Collection> FetchCollectionsPageAsync(string username, SubjectType subjectType, CollectionStatusType status, int offset, int limit)
        {
            var url = $"https://api.bgm.tv/v0/users/{Uri.EscapeDataString(username)}/collections"
                .SetQueryParams(new
                {
                    subject_type = (int)subjectType,
                    type = (int)status,
                    limit,
                    offset
                }).ToString();
            var page = await GetReadOnlyJsonAsync<PagedUserCollection>(url);
            if (page?.Data == null) throw new FormatException("收藏分页响应无效。");
            var collection = new Collection
            {
                Status = new CollectionStatus
                {
                    Id = status,
                    Type = status.GetValue(),
                    Name = status.GetDesc(subjectType)
                },
                Count = page?.Total ?? 0,
                Items = new List<SubjectBaseE>(),
                FetchedOffset = page?.Offset ?? offset,
                FetchedCount = page?.Data?.Count ?? 0
            };
            var seenSubjectIds = new HashSet<int>();
            foreach (var item in page?.Data ?? new List<UserSubjectCollection>())
            {
                if (item == null || item.Subject == null || !seenSubjectIds.Add(item.SubjectId)) continue;
                item.Subject.Name = System.Net.WebUtility.HtmlDecode(item.Subject.Name);
                item.Subject.NameCn = System.Net.WebUtility.HtmlDecode(item.Subject.NameCn);
                item.Subject.Images?.ConvertImageHttpToHttps();
                collection.Items.Add(new SubjectBaseE
                {
                    SubjectId = item.SubjectId,
                    Subject = item.Subject,
                    CollectionRating = item.Rating,
                    CollectionUpdatedAt = item.UpdatedAt,
                    CollectionComment = item.Comment,
                    CollectionTags = item.Tags ?? new List<string>(),
                    ShowCollectionDetails = true
                });
            }
            return collection;
        }

        /// <summary>
        /// 获取指定条目详情。
        /// </summary>
        /// <param name="subjectId"></param>
        /// <returns></returns>
        private static async Task<T> TraceSubjectLoadAsync<T>(string stage, Func<Task<T>> operation)
        {
#if BANGUMI_DEBUG_OUTPUT
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.Load] START stage={stage}");
            try
            {
                var task = operation();
                if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))) != task)
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.Load] SLOW stage={stage} elapsed_ms={timer.ElapsedMilliseconds}");
                var result = await task;
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.Load] DONE stage={stage} elapsed_ms={timer.ElapsedMilliseconds}");
                return result;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.Load] FAILED stage={stage} elapsed_ms={timer.ElapsedMilliseconds} type={ex.GetType().Name} hresult=0x{ex.HResult:X8}");
                throw;
            }
#else
            return await operation();
#endif
        }

        public async Task<SubjectLarge> SubjectCore(string subjectId)
        {
            var url = $"{HOST}/v0/subjects/{Uri.EscapeDataString(subjectId)}";
            var dto = await TraceSubjectLoadAsync("core", () => GetReadOnlyJsonAsync<V0Subject>(url));
            if (dto == null || dto.Id <= 0 || !int.TryParse(subjectId, out var expectedId) || dto.Id != expectedId)
                throw new InvalidOperationException("条目资料无效。");
            dto.Images?.ConvertImageHttpToHttps();
            return new SubjectLarge
            {
                Id = dto.Id, Type = dto.Type, Name = WebUtility.HtmlDecode(dto.Name),
                NameCn = WebUtility.HtmlDecode(dto.NameCn), Summary = dto.Summary,
                AirDate = dto.Date, Images = dto.Images, EpsCount = dto.Eps,
                VolsCount = dto.Volumes, Rank = dto.Rating?.Rank ?? 0,
                Rating = dto.Rating, Collection = dto.Collection, Tags = dto.Tags
            };
        }

        public async Task<SubjectLarge> SubjectCoreWithFallback(string subjectId)
        {
            var primary = SubjectCore(subjectId);
            if (await Task.WhenAny(primary, Task.Delay(TimeSpan.FromSeconds(1))) == primary)
            {
                try { return await primary; }
                catch (Exception ex)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.CoreFallback] primary_failed type={ex.GetType().Name}");
                }
            }

            var fallback = GetLegacySubjectLargeAsync(subjectId);
            var pending = new List<Task<SubjectLarge>> { primary, fallback };
            var failures = new List<Exception>();
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending);
                pending.Remove(completed);
                try
                {
                    var subject = await completed;
                    if (completed == fallback && (!Enum.IsDefined(typeof(SubjectType), subject.Type) ||
                        (string.IsNullOrWhiteSpace(subject.Name) && string.IsNullOrWhiteSpace(subject.NameCn))))
                        throw new FormatException("旧版条目基础资料不适用于备用读取。");
                    subject.Images?.ConvertImageHttpToHttps();
                    subject.Name = WebUtility.HtmlDecode(subject.Name);
                    subject.NameCn = WebUtility.HtmlDecode(subject.NameCn);
                    foreach (var remaining in pending) ObserveLateReadTask(remaining);
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.CoreFallback] SELECTED source={(completed == primary ? "v0" : "legacy-large")}");
                    return subject;
                }
                catch (Exception ex)
                {
                    failures.Add(ex);
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.CoreFallback] CANDIDATE_FAILED source={(completed == primary ? "v0" : "legacy-large")} type={ex.GetType().Name}");
                }
            }
            throw new AggregateException("条目基础资料读取失败。", failures);
        }

        public Task<List<Episode>> SubjectEpisodes(string subjectId, CancellationToken cancellationToken = default(CancellationToken)) =>
            GetAllEpisodesAsync(subjectId, cancellationToken);
        public void StoreSubject(string subjectId, SubjectLarge subject) => _bgmCache.UpdateSubject(subjectId, subject);
        public void StoreProgress(string subjectId, Progress progress) => _bgmCache.UpdateProgress(subjectId, progress);
        public void StoreStatus(string subjectId, CollectionStatusE status) => _bgmCache.UpdateStatus(subjectId, status);

        public async Task<SubjectLarge> Subject(string subjectId)
        {
            var url = $"{HOST}/v0/subjects/{Uri.EscapeDataString(subjectId)}";
            var dto = await TraceSubjectLoadAsync("core", () => GetReadOnlyJsonAsync<V0Subject>(url));
            if (dto == null) return null;

            var relatedPersonsTask = TraceSubjectLoadAsync("persons", () => GetReadOnlyJsonAsync<List<V0RelatedPerson>>(
                $"{HOST}/v0/subjects/{Uri.EscapeDataString(subjectId)}/persons"));
            var relatedCharactersTask = TraceSubjectLoadAsync("characters", () => GetReadOnlyJsonAsync<List<V0RelatedCharacter>>(
                $"{HOST}/v0/subjects/{Uri.EscapeDataString(subjectId)}/characters"));
            var episodesTask = TraceSubjectLoadAsync("episodes", () => GetAllEpisodesAsync(subjectId));
            var relatedBlogsTask = TraceSubjectLoadAsync("blogs", () => GetRelatedBlogsAsync(subjectId));
            await Task.WhenAll(relatedPersonsTask, relatedCharactersTask, episodesTask, relatedBlogsTask);

            var relatedPersons = relatedPersonsTask.Result ?? new List<V0RelatedPerson>();
            var relatedCharacters = relatedCharactersTask.Result ?? new List<V0RelatedCharacter>();

            var result = new SubjectLarge
            {
                Id = dto.Id,
                Type = dto.Type,
                Name = dto.Name,
                NameCn = dto.NameCn,
                Summary = dto.Summary,
                AirDate = dto.Date,
                Images = dto.Images,
                EpsCount = dto.Eps,
                VolsCount = dto.Volumes,
                Rank = dto.Rating?.Rank ?? 0,
                Rating = dto.Rating,
                Collection = dto.Collection,
                Tags = dto.Tags ?? new List<SubjectTag>(),
                Eps = episodesTask.Result,
                Blogs = relatedBlogsTask.Result?.Take(5).ToList(),
                Staff = relatedPersons.Count == 0 ? null : relatedPersons.Take(5).Select(person => new Person
                {
                    Id = person.Id,
                    Url = $"https://bgm.tv/person/{person.Id}",
                    Name = person.Name,
                    Images = person.Images,
                    RoleName = person.Relation,
                    Jobs = person.Career ?? new List<string>()
                }).ToList(),
                Characters = relatedCharacters.Count == 0 ? null : relatedCharacters.Take(5).Select(character => new Character
                {
                    Id = character.Id,
                    Url = $"https://bgm.tv/character/{character.Id}",
                    Name = character.Name,
                    NameCn = character.Name,
                    Images = character.Images,
                    RoleName = character.Relation,
                    Actors = (character.Actors ?? new List<V0Person>()).Select(actor => new Actor
                    {
                        Id = actor.Id,
                        Name = actor.Name,
                        Images = actor.Images
                    }).ToList()
                }).ToList()
            };
            result.Name = System.Net.WebUtility.HtmlDecode(result.Name);
            result.NameCn = System.Net.WebUtility.HtmlDecode(result.NameCn);
            result.Images?.ConvertImageHttpToHttps();
            // 将章节按类别排序
            if (result.Eps != null)
            {
                result.Eps = result.Eps.OrderBy(c => c.Type).ThenBy(c => c.Sort).ToList();
                foreach (var ep in result.Eps)
                {
                    ep.Name = System.Net.WebUtility.HtmlDecode(ep.Name);
                    ep.NameCn = System.Net.WebUtility.HtmlDecode(ep.NameCn);
                }
            }
            if (result.Characters != null)
            {
                foreach (var crt in result.Characters)
                {
                    crt.Name = System.Net.WebUtility.HtmlDecode(crt.Name);
                    crt.Images?.ConvertImageHttpToHttps();
                    if (crt.Actors != null)
                    {
                        foreach (var actor in crt.Actors)
                        {
                            actor.Name = System.Net.WebUtility.HtmlDecode(actor.Name);
                            actor.Images?.ConvertImageHttpToHttps();
                        }
                    }
                }
            }
            if (result.Staff != null)
            {
                foreach (var person in result.Staff)
                {
                    person.Name = System.Net.WebUtility.HtmlDecode(person.Name);
                    person.Images?.ConvertImageHttpToHttps();
                }
            }
            return _bgmCache.UpdateSubject(subjectId, result);
        }

        private static string MonoApiPath(int id, bool isCharacter)
        {
            if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
            return $"{HOST}/v0/{(isCharacter ? "characters" : "persons")}/{id}";
        }

        public async Task<MonoDetail> MonoDetail(int id, bool isCharacter)
        {
            return await ReadMonoWithWebsiteFallbackAsync(async () =>
            {
                var detail = await GetReadOnlyJsonAsync<MonoDetail>(MonoApiPath(id, isCharacter));
                if (detail == null || detail.Id != id || string.IsNullOrWhiteSpace(detail.Name))
                    throw new FormatException("人物资料响应无效。");
                detail.Images?.ConvertImageHttpToHttps();
                return detail;
            }, async () => MonoWebsiteHtmlParser.Detail(await GetMonoWebsiteMainAsync(id, isCharacter), id, isCharacter), "detail");
        }

        public async Task<List<MonoRelatedSubject>> MonoSubjects(int id, bool isCharacter)
        {
            return (await MonoSubjectsWithFallback(id, isCharacter)).Items;
        }

        public Task<MonoSubjectPage> MonoSubjectsWithFallback(int id, bool isCharacter)
        {
            return ReadMonoWithWebsiteFallbackAsync(async () =>
            {
                var items = await GetReadOnlyJsonAsync<List<MonoRelatedSubject>>(MonoApiPath(id, isCharacter) + "/subjects");
                if (items == null) throw new FormatException("人物关联作品响应为空。");
                foreach (var item in items)
                    if (item.Image != null && item.Image.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                        item.Image = "https://" + item.Image.Substring(7);
                return new MonoSubjectPage { Items = items };
            }, async () => isCharacter
                ? new MonoSubjectPage { Items = MonoWebsiteHtmlParser.CharacterSubjects(await GetMonoWebsiteMainAsync(id, true), id), FromWebsite = true }
                : await MonoWebsiteSubjectsPage(id, 1), "subjects");
        }

        public async Task<MonoSubjectPage> MonoWebsiteSubjectsPage(int id, int page)
        {
            if (id <= 0 || page <= 0) throw new ArgumentOutOfRangeException();
            var uri = new Uri($"https://bgm.tv/person/{id}/works?sort=title&page={page}");
            var html = await GetPublicHtmlAsync(uri, "Mono.Website.Works");
            return MonoWebsiteHtmlParser.PersonWorks(html, id, page);
        }

        public async Task<List<MonoRelatedPerson>> MonoPeople(int id, bool isCharacter)
        {
            return await ReadMonoWithWebsiteFallbackAsync(async () =>
            {
                var items = await GetReadOnlyJsonAsync<List<MonoRelatedPerson>>(MonoApiPath(id, isCharacter) + (isCharacter ? "/persons" : "/characters"));
                if (items == null) throw new FormatException("人物关联响应为空。");
                foreach (var item in items) item.Images?.ConvertImageHttpToHttps();
                return items;
            }, async () =>
            {
                if (isCharacter) return MonoWebsiteHtmlParser.CharacterActors(await GetMonoWebsiteMainAsync(id, true), id);
                var html = await GetPublicHtmlAsync(new Uri($"https://bgm.tv/person/{id}/works/voice"), "Mono.Website.Voices");
                return MonoWebsiteHtmlParser.PersonVoices(html, id);
            }, "people");
        }

        private async Task<string> GetMonoWebsiteMainAsync(int id, bool isCharacter)
        {
            if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
            var kind = isCharacter ? "character" : "person";
            var key = kind + "/" + id + "|" + (UseEchForApi ? "ECH" : "System");
            var entry = _monoWebsiteRequests.GetOrAdd(key, _ => new Lazy<Task<string>>(
                () => GetPublicHtmlAsync(new Uri($"https://bgm.tv/{kind}/{id}"), "Mono.Website.Main"), LazyThreadSafetyMode.ExecutionAndPublication));
            try { return await entry.Value; }
            finally
            {
                if (_monoWebsiteRequests.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                    _monoWebsiteRequests.TryRemove(key, out _);
            }
        }

        private async Task<T> ReadMonoWithWebsiteFallbackAsync<T>(Func<Task<T>> primaryRead, Func<Task<T>> websiteRead, string section)
        {
            var primary = primaryRead();
            if (await Task.WhenAny(primary, Task.Delay(TimeSpan.FromSeconds(2))) == primary)
            {
                try { return await primary; }
                catch (Exception ex) { Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Read] PRIMARY_FAILED section={section} type={ex.GetType().Name}"); }
            }
            var website = websiteRead();
            var pending = new List<Task<T>> { primary, website };
            var failures = new List<Exception>();
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending);
                pending.Remove(completed);
                try
                {
                    var result = await completed;
                    foreach (var other in pending) ObserveLateReadTask(other);
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Read] SELECTED section={section} source={(completed == primary ? "api" : "website")}");
                    return result;
                }
                catch (Exception ex)
                {
                    failures.Add(ex);
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Read] CANDIDATE_FAILED section={section} source={(completed == primary ? "api" : "website")} type={ex.GetType().Name}");
                }
            }
            throw new AggregateException("人物资料 API 与网页读取均失败。", failures);
        }

        private async Task<(bool IsCollected, Uri Action)> GetMonoCollectionActionAsync(int id, bool isCharacter)
        {
            if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
            if (!_bgmOAuth.IsLogin) throw new InvalidOperationException("请先登录后使用收藏功能。");
            var kind = isCharacter ? "character" : "person";
            var pageUri = new Uri($"https://bgm.tv/{kind}/{id}");
            var html = await GetAuthenticatedHtmlAsync(pageUri, "Mono.Collection");
            Uri action = null;
            bool? collected = null;
            foreach (Match match in Regex.Matches(html, @"<a\b[^>]*\bhref\s*=\s*['""](?<href>[^'""]+)['""][^>]*>", RegexOptions.IgnoreCase))
            {
                var href = WebUtility.HtmlDecode(match.Groups["href"].Value);
                if (!Uri.TryCreate(pageUri, href, out var candidate) ||
                    !string.Equals(candidate.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(candidate.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase) ||
                    !Regex.IsMatch(candidate.Query, @"(?:^\?|&)gh=[^&]+", RegexOptions.IgnoreCase)) continue;
                var addPath = $"/{kind}/{id}/collect";
                var removePath = $"/{kind}/{id}/erase_collect";
                bool isRemove;
                if (string.Equals(candidate.AbsolutePath.TrimEnd('/'), addPath, StringComparison.OrdinalIgnoreCase)) isRemove = false;
                else if (string.Equals(candidate.AbsolutePath.TrimEnd('/'), removePath, StringComparison.OrdinalIgnoreCase)) isRemove = true;
                else continue;
                if (collected.HasValue && collected.Value != isRemove)
                    throw new InvalidOperationException("页面返回了互相冲突的收藏状态。");
                action = candidate;
                collected = isRemove;
            }
            if (!collected.HasValue || action == null)
                throw new InvalidOperationException("无法读取收藏状态，请检查网站登录状态后刷新。");
            return (collected.Value, action);
        }

        public async Task<bool> MonoIsCollected(int id, bool isCharacter)
        {
            var state = await GetMonoCollectionActionAsync(id, isCharacter);
            return state.IsCollected;
        }

        public async Task<bool> SetMonoCollected(int id, bool isCharacter, bool collected)
        {
            var current = await GetMonoCollectionActionAsync(id, isCharacter);
            if (current.IsCollected == collected) return current.IsCollected;
            var referer = $"https://bgm.tv/{(isCharacter ? "character" : "person")}/{id}";
            var response = await SendAuthenticatedTimelineActionAsync(current.Action, "POST", null, referer, "Mono.Collection");
            if ((response.StatusCode < 200 || response.StatusCode > 299) && response.StatusCode != 302 && response.StatusCode != 303)
                throw new HttpRequestException($"收藏操作失败，HTTP {response.StatusCode}。");
            var confirmed = await GetMonoCollectionActionAsync(id, isCharacter);
            if (confirmed.IsCollected != collected) throw new InvalidOperationException("网站尚未确认收藏状态，请刷新后重试。");
            return confirmed.IsCollected;
        }

        public async Task<List<MonoComment>> MonoComments(int id, bool isCharacter)
        {
            if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
            var uri = new Uri($"https://bgm.tv/{(isCharacter ? "character" : "person")}/{id}");
            string html;
            if (_bgmOAuth.IsLogin)
            {
                try { html = await GetAuthenticatedHtmlAsync(uri, "Mono.Comments"); }
                catch { html = await GetPublicHtmlAsync(uri, "Mono.Comments.Public"); }
            }
            else html = await GetPublicHtmlAsync(uri, "Mono.Comments");
            var comments = MonoCommentsHtmlParser.Parse(html);
            if (_bgmOAuth.IsLogin)
            {
                var current = await GetCurrentUserForManagementAsync();
                foreach (var comment in comments.SelectMany(item => new[] { item }.Concat(item.Replies)))
                    comment.CanManage = IsCurrentUser(comment.UserId, current) && IsSiteActionUrl(comment.DeleteUrl) && long.TryParse(comment.Id, out var postId) && postId > 0;
            }
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Mono.Comments] PARSED count={comments.Count}");
            return comments;
        }

        private async Task<MonoComment> GetOwnMonoCommentAsync(int id, bool isCharacter, MonoComment comment)
        {
            if (comment == null || !comment.CanManage) throw new InvalidOperationException("没有可用的评论管理入口。");
            var items = await MonoComments(id, isCharacter);
            var own = items.SelectMany(item => new[] { item }.Concat(item.Replies)).FirstOrDefault(item => item.Id == comment.Id && item.CanManage);
            if (own == null) throw new InvalidOperationException("评论已不存在，或当前账号无法操作该评论。");
            return own;
        }

        public async Task<string> GetMonoCommentEdit(int id, bool isCharacter, MonoComment comment)
        {
            var own = await GetOwnMonoCommentAsync(id, isCharacter, comment);
            var uri = new Uri("https://bgm.tv/" + (isCharacter ? "character" : "person") + "/edit_reply/" + own.Id);
            var html = await GetAuthenticatedHtmlAsync(uri, "Mono.EditForm");
            var form = Regex.Match(html, @"<form\b(?=[^>]*\bid\s*=\s*['""]ModifyReplyForm['""])[^>]*>[\s\S]*?</form\s*>", RegexOptions.IgnoreCase).Value;
            var content = Regex.Match(form, @"<textarea\b(?=[^>]*(?:\bid|\bname)\s*=\s*['""]content['""])[^>]*>(?<text>[\s\S]*?)</textarea\s*>", RegexOptions.IgnoreCase);
            if (!content.Success) throw new InvalidOperationException("网站未提供编辑表单，该评论可能已不允许修改。");
            return WebUtility.HtmlDecode(content.Groups["text"].Value);
        }

        public async Task<bool> EditMonoComment(int id, bool isCharacter, MonoComment comment, string content)
        {
            var own = await GetOwnMonoCommentAsync(id, isCharacter, comment);
            if (string.IsNullOrWhiteSpace(content)) throw new ArgumentException("评论内容不能为空。", nameof(content));
            var pageUrl = "https://bgm.tv/" + (isCharacter ? "character/" : "person/") + id;
            var html = await GetAuthenticatedHtmlAsync(new Uri(pageUrl), "Mono.EditFormHash");
            var hash = PublicTimelineHtmlParser.ParseFormHash(html);
            if (string.IsNullOrWhiteSpace(hash)) throw new InvalidOperationException("网页未提供操作凭证，请重新登录后重试。");
            var body = await EncodeFormAsync(new[] { new KeyValuePair<string, string>("content", content), new KeyValuePair<string, string>("formhash", hash), new KeyValuePair<string, string>("submit", "改好了") });
            var response = await SendAuthenticatedTimelineActionAsync(new Uri("https://bgm.tv/" + (isCharacter ? "character" : "person") + "/edit_reply/" + own.Id), "POST", body, pageUrl, "Mono.Edit");
            ValidateCommentActionResponse(response, "评论编辑失败。");
            return true;
        }

        public async Task<bool> DeleteMonoComment(int id, bool isCharacter, MonoComment comment)
        {
            var own = await GetOwnMonoCommentAsync(id, isCharacter, comment);
            var pageUrl = "https://bgm.tv/" + (isCharacter ? "character/" : "person/") + id;
            var response = await SendAuthenticatedTimelineActionAsync(new Uri(new Uri("https://bgm.tv/"), own.DeleteUrl), "GET", null, pageUrl, "Mono.Delete");
            ValidateCommentActionResponse(response, "评论删除失败。");
            var refreshed = await MonoComments(id, isCharacter);
            if (refreshed.SelectMany(item => new[] { item }.Concat(item.Replies)).Any(item => item.Id == own.Id))
                throw new InvalidOperationException("服务器未确认评论已删除，请刷新后检查。");
            return true;
        }

        public async Task<List<SubjectRelation>> SubjectRelations(string subjectId)
        {
            if (!long.TryParse(subjectId, out var id) || id <= 0)
                throw new ArgumentException("条目编号无效。", nameof(subjectId));
            var uri = new Uri($"{HOST}/v0/subjects/{id}/subjects");
            List<SubjectRelation> items;
            if (_bgmOAuth.IsLogin)
            {
                try { items = await GetAuthenticatedApiJsonAsync<List<SubjectRelation>>(uri, "Subject.Relations"); }
                catch (BgmTokenRefreshedException)
                {
                    items = await GetAuthenticatedApiJsonAsync<List<SubjectRelation>>(uri, "Subject.Relations");
                }
            }
            else items = await GetPublicJsonAsync<List<SubjectRelation>>(uri, "Subject.Relations");
            items = items ?? new List<SubjectRelation>();
            foreach (var item in items)
            {
                if (item == null) continue;
                item.Name = System.Net.WebUtility.HtmlDecode(item.Name);
                item.NameCn = System.Net.WebUtility.HtmlDecode(item.NameCn);
                item.Relation = System.Net.WebUtility.HtmlDecode(item.Relation);
                item.Images?.ConvertImageHttpToHttps();
            }
            return items.Where(item => item != null && item.Id > 0).ToList();
        }

        public async Task<List<Character>> SubjectCharacters(string subjectId)
        {
            var items = await GetReadOnlyJsonAsync<List<V0RelatedCharacter>>(
                $"{HOST}/v0/subjects/{Uri.EscapeDataString(subjectId)}/characters");
            if (items == null) throw new FormatException("角色资料响应为空。");
            return (items ?? new List<V0RelatedCharacter>()).Select(character =>
            {
                character.Images?.ConvertImageHttpToHttps();
                return new Character
                {
                    Id = character.Id, Url = $"https://bgm.tv/character/{character.Id}", Name = WebUtility.HtmlDecode(character.Name),
                    NameCn = WebUtility.HtmlDecode(character.Name), Images = character.Images,
                    RoleName = character.Relation,
                    Actors = (character.Actors ?? new List<V0Person>()).Select(actor =>
                    {
                        actor.Images?.ConvertImageHttpToHttps();
                        return new Actor { Id = actor.Id, Name = WebUtility.HtmlDecode(actor.Name), Images = actor.Images };
                    }).ToList()
                };
            }).ToList();
        }

        public async Task<List<Person>> SubjectStaff(string subjectId)
        {
            var items = await GetReadOnlyJsonAsync<List<V0RelatedPerson>>(
                $"{HOST}/v0/subjects/{Uri.EscapeDataString(subjectId)}/persons");
            if (items == null) throw new FormatException("演职资料响应为空。");
            return (items ?? new List<V0RelatedPerson>()).Select(person =>
            {
                person.Images?.ConvertImageHttpToHttps();
                return new Person { Id = person.Id, Url = $"https://bgm.tv/person/{person.Id}", Name = WebUtility.HtmlDecode(person.Name),
                    Images = person.Images, RoleName = person.Relation, Jobs = person.Career ?? new List<string>() };
            }).ToList();
        }

        public async Task<List<Blog>> SubjectReviews(string subjectId, int page = 1)
        {
            if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
            var uri = new Uri($"https://bgm.tv/subject/{Uri.EscapeDataString(subjectId)}/reviews/{page}.html");
            string html;
            if (_bgmOAuth.IsLogin)
            {
                try { html = await GetAuthenticatedHtmlAsync(uri, "Subject.Reviews"); }
                catch { html = await GetPublicHtmlAsync(uri, "Subject.Reviews.Public"); }
            }
            else html = await GetPublicHtmlAsync(uri, "Subject.Reviews");
            return UserBlogsHtmlParser.ParseSubjectReviews(html);
        }

        public Task<List<Blog>> SubjectBlogPreview(string subjectId) => GetRelatedBlogsAsync(subjectId, true);

        private async Task<SubjectLarge> GetLegacySubjectLargeAsync(string subjectId)
        {
            var accountId = _bgmOAuth.IsLogin && _bgmOAuth.MyToken != null ? _bgmOAuth.MyToken.UserId : 0;
            var key = subjectId + "|" + accountId + "|" + (UseEchForApi ? "ECH" : "System");
            var request = _legacySubjectLargeRequests.GetOrAdd(key, _ => new Lazy<Task<SubjectLarge>>(
                () => FetchLegacySubjectLargeAsync(subjectId), LazyThreadSafetyMode.ExecutionAndPublication));
            try
            {
                var subject = await request.Value;
                if (_legacySubjectLargeCleanupScheduled.TryAdd(key, 0))
                    _ = RemoveLegacySubjectLargeAfterDelayAsync(key, request);
                return subject;
            }
            catch
            {
                if (_legacySubjectLargeRequests.TryGetValue(key, out var current) && ReferenceEquals(current, request))
                    _legacySubjectLargeRequests.TryRemove(key, out _);
                throw;
            }
        }

        private async Task<SubjectLarge> FetchLegacySubjectLargeAsync(string subjectId)
        {
            var uri = new Uri($"{HOST}/subject/{Uri.EscapeDataString(subjectId)}?responseGroup=large");
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var mode = UseEchForApi ? "ECH" : "System";
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.Large] START subjectId={subjectId} mode={mode}");
            var subject = _bgmOAuth.IsLogin
                ? await GetAuthenticatedApiJsonAsync<SubjectLarge>(uri, "Subject.Large")
                : await GetPublicJsonAsync<SubjectLarge>(uri, "Subject.Large");
            if (subject == null || !int.TryParse(subjectId, out var expectedId) || subject.Id != expectedId)
                throw new FormatException("旧版 large 条目响应无效。");
            Bangumi.Api.Common.DebugOutput.WriteLine(
                $"[Subject.Large] DONE subjectId={subjectId} mode={mode} elapsed_ms={timer.ElapsedMilliseconds} eps_present={subject.Eps != null} eps_count={subject.Eps?.Count ?? 0} declared_eps_count={subject.EpsCount} blogs_count={subject.Blogs?.Count ?? 0}");
            return subject;
        }

        private async Task RemoveLegacySubjectLargeAfterDelayAsync(string key, Lazy<Task<SubjectLarge>> request)
        {
            await Task.Delay(TimeSpan.FromMinutes(2));
            if (_legacySubjectLargeRequests.TryGetValue(key, out var current) && ReferenceEquals(current, request))
                _legacySubjectLargeRequests.TryRemove(key, out _);
            _legacySubjectLargeCleanupScheduled.TryRemove(key, out _);
        }

        private async Task<List<Blog>> GetRelatedBlogsAsync(string subjectId, bool propagateFailure = false)
        {
            List<Blog> blogs = null;
            try
            {
                // The legacy large subject response still exposes the website's related blog comments.
                // An authenticated API request applies the account's Bangumi R18 permission.
                // Anonymous reads retain the public endpoint behavior for ordinary subjects.
                var legacySubject = await GetLegacySubjectLargeAsync(subjectId);
                blogs = legacySubject?.Blogs;
            }
            catch (Exception apiException)
            {
                // Keep the website reviews fallback available when the legacy endpoint rejects
                // restricted subjects or returns an incomplete response.
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Subject.RelatedBlogs] API_FAILED subjectId={subjectId} type={apiException.GetType().Name}");
            }

            // Android falls back to the website's subject reviews page when the legacy API
            // omits its blog list. This page is also the source for restricted/R18 reviews.
            if (blogs == null || blogs.Count == 0)
            {
                var reviewsUri = new Uri($"https://bgm.tv/subject/{Uri.EscapeDataString(subjectId)}/reviews/1.html");
                try
                {
                    string html;
                    if (_bgmOAuth.IsLogin)
                    {
                        try
                        {
                            html = await GetAuthenticatedHtmlAsync(reviewsUri, "Subject.RelatedBlogs.Reviews");
                        }
                        catch
                        {
                            // OAuth can be active without a website Cookie session; retain the
                            // same selected transport and retry the public reviews page.
                            html = await GetPublicHtmlAsync(reviewsUri, "Subject.RelatedBlogs.Reviews.Public");
                        }
                    }
                    else
                    {
                        html = await GetPublicHtmlAsync(reviewsUri, "Subject.RelatedBlogs.Reviews");
                    }
                    if (propagateFailure && !Regex.IsMatch(html ?? string.Empty, @"\bid\s*=\s*['""]columnA['""]", RegexOptions.IgnoreCase))
                        throw new FormatException("评论页面内容无效。");
                    blogs = UserBlogsHtmlParser.ParseSubjectReviews(html);
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.RelatedBlogs] REVIEWS_FALLBACK subjectId={subjectId} count={blogs.Count}");
                }
                catch (Exception fallbackException)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.RelatedBlogs] REVIEWS_FALLBACK_FAILED subjectId={subjectId} type={fallbackException.GetType().Name}");
                    if (propagateFailure) throw;
                    return null;
                }
            }
            if (blogs == null || blogs.Count == 0) return null;

            try
            {
                foreach (var blog in blogs)
                {
                    if (string.IsNullOrWhiteSpace(blog.Url))
                        blog.Url = $"https://bgm.tv/blog/{blog.Id}";
                    blog.User?.Avatar?.ConvertImageHttpToHttps();
                }
                return blogs;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Subject.RelatedBlogs] LOAD_FAILED subjectId={subjectId} type={ex.GetType().Name}");
                if (propagateFailure) throw;
                return null;
            }
        }

        private async Task<List<Episode>> GetAllEpisodesAsync(string subjectId, CancellationToken cancellationToken = default(CancellationToken))
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var largeTask = GetLegacySubjectLargeAsync(subjectId);
            if (largeTask.Status == TaskStatus.RanToCompletion)
            {
                try
                {
                    var cachedLarge = largeTask.Result;
                    var normalized = NormalizeAndValidateEpisodes(cachedLarge.Eps, cachedLarge.EpsCount);
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.Episodes] SELECTED source=legacy-large subjectId={subjectId} fallback_reason=shared_response_ready integrity=complete count={normalized.Count} elapsed_ms={timer.ElapsedMilliseconds}");
                    return normalized;
                }
                catch (Exception ex)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.Episodes] CANDIDATE_FAILED source=legacy-large subjectId={subjectId} integrity=failed type={ex.GetType().Name}");
                }
            }
            var v0Task = GetAllEpisodesV0Async(subjectId, cancellationToken);
            var cancellationTask = Task.Delay(Timeout.Infinite, cancellationToken);
            var first = await Task.WhenAny(v0Task, largeTask, cancellationTask);
            if (first == cancellationTask)
            {
                ObserveLateReadTask(v0Task);
                ObserveLateReadTask(largeTask);
                cancellationToken.ThrowIfCancellationRequested();
            }
            cancellationToken.ThrowIfCancellationRequested();

            Exception firstFailure = null;
            if (first == v0Task)
            {
                try
                {
                    var episodes = await v0Task;
                    var normalized = NormalizeAndValidateEpisodes(episodes, null, requireExpectedCount: false);
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.Episodes] SELECTED source=v0 subjectId={subjectId} integrity=complete count={normalized.Count} elapsed_ms={timer.ElapsedMilliseconds}");
                    ObserveLateReadTask(largeTask);
                    return normalized;
                }
                catch (Exception ex)
                {
                    firstFailure = ex;
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.Episodes] CANDIDATE_FAILED source=v0 subjectId={subjectId} elapsed_ms={timer.ElapsedMilliseconds} integrity=failed type={ex.GetType().Name}");
                }

                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var large = await largeTask;
                    var normalized = NormalizeAndValidateEpisodes(large.Eps, large.EpsCount);
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.Episodes] SELECTED source=legacy-large subjectId={subjectId} fallback_reason=v0_failed integrity=complete count={normalized.Count} elapsed_ms={timer.ElapsedMilliseconds}");
                    return normalized;
                }
                catch (Exception ex)
                {
                    if (cancellationToken.IsCancellationRequested) throw;
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.Episodes] CANDIDATE_FAILED source=legacy-large subjectId={subjectId} elapsed_ms={timer.ElapsedMilliseconds} integrity=failed type={ex.GetType().Name}");
                    throw new AggregateException("v0 与旧版 large 章节请求均未返回完整数据。", firstFailure, ex);
                }
            }

            try
            {
                var large = await largeTask;
                var normalized = NormalizeAndValidateEpisodes(large.Eps, large.EpsCount);
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Subject.Episodes] SELECTED source=legacy-large subjectId={subjectId} fallback_reason=first_complete integrity=complete count={normalized.Count} elapsed_ms={timer.ElapsedMilliseconds}");
                ObserveLateReadTask(v0Task);
                return normalized;
            }
            catch (Exception ex)
            {
                firstFailure = ex;
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Subject.Episodes] CANDIDATE_FAILED source=legacy-large subjectId={subjectId} elapsed_ms={timer.ElapsedMilliseconds} integrity=failed type={ex.GetType().Name}");
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var episodes = await v0Task;
                var normalized = NormalizeAndValidateEpisodes(episodes, null, requireExpectedCount: false);
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Subject.Episodes] SELECTED source=v0 subjectId={subjectId} fallback_reason=legacy_large_incomplete integrity=complete count={normalized.Count} elapsed_ms={timer.ElapsedMilliseconds}");
                return normalized;
            }
            catch (Exception ex)
            {
                if (cancellationToken.IsCancellationRequested) throw;
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Subject.Episodes] CANDIDATE_FAILED source=v0 subjectId={subjectId} elapsed_ms={timer.ElapsedMilliseconds} integrity=failed type={ex.GetType().Name}");
                throw new AggregateException("v0 与旧版 large 章节请求均未返回完整数据。", firstFailure, ex);
            }
        }

        private async Task<List<Episode>> GetAllEpisodesV0Async(string subjectId, CancellationToken cancellationToken)
        {
            const int pageSize = 200;
            var episodes = new List<Episode>();
            var episodeIds = new HashSet<int>();
            int? expectedTotal = null;
            int offset = 0;
            var pageNumber = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var url = $"{HOST}/v0/episodes".SetQueryParams(new
                {
                    subject_id = subjectId,
                    limit = pageSize,
                    offset
                }).ToString();
                var page = await GetReadOnlyJsonAsync<V0Paged<Episode>>(url);
                if (page?.Data == null || !page.Total.HasValue || !page.Offset.HasValue)
                    throw new FormatException("章节分页响应缺少 data、total 或 offset。");
                if (page.Offset.Value != offset || page.Total.Value < 0 || page.Data.Count > pageSize ||
                    offset + page.Data.Count > page.Total.Value)
                    throw new FormatException("章节分页响应的 offset、total 或 data 数量不一致。");
                if (expectedTotal.HasValue && expectedTotal.Value != page.Total.Value)
                    throw new FormatException("章节分页期间 total 发生变化。");
                expectedTotal = page.Total.Value;
                pageNumber++;
                if (pageNumber > 1000) throw new FormatException("章节分页数量超出安全范围。");

                foreach (var episode in page.Data)
                {
                    if (episode == null || episode.Id <= 0 || (int)episode.Type < 0 || (int)episode.Type > 6 ||
                        !episodeIds.Add(episode.Id))
                        throw new FormatException("章节分页包含无效或重复章节。");
                    episodes.Add(episode);
                }

                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Subject.Episodes] PAGE source=v0 subjectId={subjectId} offset={offset} count={page.Data.Count} total={page.Total.Value}");
                offset += page.Data.Count;
                if (offset == expectedTotal.Value) break;
                if (page.Data.Count == 0)
                    throw new FormatException("章节分页在 total 尚未完成时返回空页。");
            }
            return episodes;
        }

        private static List<Episode> NormalizeAndValidateEpisodes(List<Episode> episodes, int? expectedCount, bool requireExpectedCount = true)
        {
            if (episodes == null) throw new FormatException("章节响应缺少 eps/data。");
            if (requireExpectedCount && (!expectedCount.HasValue || expectedCount.Value < 0))
                throw new FormatException("旧版 large 响应缺少可用于校验完整性的章节总数。");
            if (expectedCount.HasValue && (expectedCount.Value < 0 || episodes.Count != expectedCount.Value))
                throw new FormatException(episodes.Count >= 1000
                    ? "旧版 large 章节结果可能受 1000 条上限截断。"
                    : "章节响应数量与条目声明的章节总数不一致。");

            var ids = new HashSet<int>();
            foreach (var episode in episodes)
            {
                if (episode == null || episode.Id <= 0 || (int)episode.Type < 0 || (int)episode.Type > 6 ||
                    !ids.Add(episode.Id))
                    throw new FormatException("章节响应包含无效或重复章节。");
                episode.Name = WebUtility.HtmlDecode(episode.Name);
                episode.NameCn = WebUtility.HtmlDecode(episode.NameCn);
                if (string.IsNullOrWhiteSpace(episode.Status))
                {
                    if (DateTime.TryParse(episode.AirDate, out var airDate))
                    {
                        var date = airDate.Date;
                        episode.Status = date > DateTime.Today ? "NA"
                            : date == DateTime.Today ? "Today" : "Air";
                    }
                    else episode.Status = "NA";
                }
            }
            return episodes.OrderBy(episode => episode.Type).ThenBy(episode => episode.Sort).ToList();
        }

        private static void ObserveLateReadTask<T>(Task<T> task)
        {
            if (task == null) return;
            _ = task.ContinueWith(t => { var ignored = t.Exception; },
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }

        public async Task<UserPrivacy> GetPrivacyAsync()
        {
            if (!_bgmOAuth.IsLogin) throw new InvalidOperationException("请先登录 Bangumi 账号。");
            var url = $"{PRIVATE_API_HOST}/p1/privacy";
            return await GetReadOnlyJsonAsync<UserPrivacy>(url);
        }

        public async Task<UserPrivacy> UpdateShowNsfwSubjectAsync(bool enabled)
        {
            if (!_bgmOAuth.IsLogin) throw new InvalidOperationException("请先登录 Bangumi 账号。");
            var url = $"{PRIVATE_API_HOST}/p1/privacy";
            var request = new UpdateNsfwPreferenceRequest
            {
                Preferences = new NsfwPreferenceUpdate { ShowNsfwSubject = enabled }
            };
            if (UseEchForApi)
            {
                var body = JsonSerializer.SerializeToUtf8Bytes(request);
                var response = await SendEchApiAsync(new Uri(url), "PATCH",
                    new Dictionary<string, string> { ["Content-Type"] = "application/json" }, body);
                return JsonSerializer.Deserialize<UserPrivacy>(Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>()), ReadOnlyApiJsonOptions);
            }
            return await TraceFlurlNetworkRequestAsync("Settings.Privacy.Update", "PATCH", new Uri(url), () =>
                url.WithHeader("User-Agent", "Bangumi UWP")
                    .WithHeader("Authorization", $"Bearer {_bgmOAuth.MyToken.Token}")
                    .PatchJsonAsync(request).ReceiveJson<UserPrivacy>());
        }

        /// <summary>
        /// 获取指定条目所有章节。
        /// </summary>
        /// <param name="subjectId"></param>
        /// <returns></returns>
        public async Task<SubjectLarge> SubjectEp(string subjectId)
        {
            var result = new SubjectLarge { Eps = await GetAllEpisodesAsync(subjectId) };
            return _bgmCache.UpdateSubjectEp(subjectId, result);
        }

        /// <summary>
        /// 获取指定条目收藏信息。
        /// </summary>
        /// <param name="subjectId"></param>
        /// <returns></returns>
        public async Task<CollectionStatusE> Status(string subjectId, bool updateCache = true, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(subjectId) || !int.TryParse(subjectId, out var parsedSubjectId) || parsedSubjectId <= 0)
                throw new ArgumentException("条目 ID 无效。", nameof(subjectId));
            if (!_bgmOAuth.IsLogin || _bgmOAuth.MyToken == null)
                return updateCache ? _bgmCache.UpdateStatus(subjectId, (CollectionStatusE)null) : null;

            var token = _bgmOAuth.MyToken;
            var userId = token.UserId;
            var accessToken = token.Token;
            var readVersion = GetUserCollectionReadVersion();
            cancellationToken.ThrowIfCancellationRequested();
            var legacyUri = new Uri($"{HOST}/collection/{parsedSubjectId}");
            var candidate = await ReadUserDataWithFallbackAsync(
                "collection",
                "v0-collection",
                async () =>
                {
                    var user = await GetCurrentUserProfileCachedAsync(userId, cancellationToken);
                    if (!IsCurrentUserRead(readVersion, userId, accessToken))
                        throw new OperationCanceledException("登录账户或收藏数据已改变。", cancellationToken);
                    if (string.IsNullOrWhiteSpace(user?.UserName))
                        throw new FormatException("当前用户资料缺少用户名。");
                    var v0Uri = new Uri($"{HOST}/v0/users/{Uri.EscapeDataString(user.UserName)}/collections/{parsedSubjectId}");
                    var response = await GetReadOnlyApiJsonResultAsync<JsonElement>(v0Uri, "Subject.Collection.V0");
                    if (response.NotFound)
                    {
                        // A known user and subject with no v0 collection record are not collected.
                        // Without a known subject, preserve the fallback instead of assuming absence.
                        if (_bgmCache.Subject(subjectId)?.Id == parsedSubjectId)
                            return new CollectionStatusReadCandidate { NotCollected = true };
                        throw new HttpRequestException("HTTP 404 (v0 collection)");
                    }
                    return new CollectionStatusReadCandidate
                    {
                        Status = ParseV0CollectionStatus(response.Value, parsedSubjectId)
                    };
                },
                "legacy-collection",
                async () =>
                {
                    var response = await GetAuthenticatedApiJsonResultAsync<JsonElement>(legacyUri, "Subject.Collection.Legacy", accessToken);
                    if (response.NotFound) return new CollectionStatusReadCandidate { NotCollected = true };
                    return new CollectionStatusReadCandidate
                    {
                        Status = ParseLegacyCollectionStatus(response.Value, subjectId)
                    };
                },
                result => ValidateCollectionCandidate(result),
                result => result.NotCollected ? "collected=false" : "collected=true",
                readVersion,
                userId,
                accessToken,
                cancellationToken);

            if (!IsCurrentUserRead(readVersion, userId, accessToken))
                throw new OperationCanceledException("登录账户或收藏数据已改变。", cancellationToken);
            var status = candidate.NotCollected ? null : candidate.Status;
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.Collection.Apply] RESULT has_status={(status != null)} has_status_id={(status?.Status != null)} update_cache={updateCache}");
            if (!updateCache) return status;
            lock (_userCollectionReadSync)
            {
                if (!IsCurrentUserRead(readVersion, userId, accessToken))
                    throw new OperationCanceledException("登录账户或收藏数据已改变。", cancellationToken);
                var cached = _bgmCache.UpdateStatus(subjectId, status);
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.Collection.Apply] CACHE_WRITTEN has_status={(cached != null)} has_status_id={(cached?.Status != null)}");
                return cached;
            }
        }

        private static CollectionStatusE ParseV0CollectionStatus(JsonElement root, int expectedSubjectId)
        {
            if (root.ValueKind != JsonValueKind.Object)
                throw new FormatException("v0 收藏响应不是对象。");
            var subjectId = ReadRequiredInt(root, "subject_id");
            var type = ReadRequiredInt(root, "type");
            var subjectTypeValue = ReadRequiredInt(root, "subject_type");
            var rating = ReadRequiredInt(root, "rate");
            var epStatus = ReadRequiredInt(root, "ep_status");
            var volStatus = ReadRequiredInt(root, "vol_status");
            if (subjectId != expectedSubjectId || type < 1 || type > 5 ||
                !Enum.IsDefined(typeof(SubjectType), subjectTypeValue) || rating < 0 || rating > 10 ||
                epStatus < 0 || volStatus < 0)
                throw new FormatException("v0 收藏响应包含越界或不匹配字段。");

            if (!root.TryGetProperty("updated_at", out var updatedAtElement) || updatedAtElement.ValueKind != JsonValueKind.String)
                throw new FormatException("v0 收藏响应缺少有效更新时间。");
            if (!DateTimeOffset.TryParse(updatedAtElement.GetString(),
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
                out var updatedAt))
                throw new FormatException("v0 收藏响应缺少有效更新时间。");
            if (!root.TryGetProperty("comment", out var commentElement) ||
                (commentElement.ValueKind != JsonValueKind.String && commentElement.ValueKind != JsonValueKind.Null))
                throw new FormatException("v0 收藏响应缺少有效评论字段。");
            if (!root.TryGetProperty("tags", out var tagsElement) || tagsElement.ValueKind != JsonValueKind.Array)
                throw new FormatException("v0 收藏响应缺少标签数组。");
            var tags = new List<string>();
            foreach (var tag in tagsElement.EnumerateArray())
            {
                if (tag.ValueKind != JsonValueKind.String) throw new FormatException("v0 收藏响应含有无效标签。");
                tags.Add(tag.GetString());
            }
            if (!root.TryGetProperty("private", out var privateElement) ||
                (privateElement.ValueKind != JsonValueKind.True && privateElement.ValueKind != JsonValueKind.False))
                throw new FormatException("v0 收藏响应缺少有效隐私状态。");

            var collectionType = (CollectionStatusType)type;
            var subjectType = (SubjectType)subjectTypeValue;
            return new CollectionStatusE
            {
                Status = CreateCollectionStatus(collectionType, subjectType),
                Rating = rating,
                Comment = commentElement.ValueKind == JsonValueKind.Null ? string.Empty : commentElement.GetString(),
                Tags = tags,
                EpStatus = epStatus,
                VolStatus = volStatus,
                LastTouch = updatedAt.ToUnixTimeMilliseconds(),
                Private = privateElement.GetBoolean() ? 1 : 0
            };
        }

        private CollectionStatusE ParseLegacyCollectionStatus(JsonElement root, string subjectId)
        {
            if (root.ValueKind != JsonValueKind.Object)
                throw new FormatException("旧版收藏响应不是对象。");
            if (!root.TryGetProperty("status", out var statusElement) || statusElement.ValueKind != JsonValueKind.Object)
                throw new FormatException("旧版收藏响应缺少状态对象。");
            var statusId = ReadRequiredInt(statusElement, "id");
            var rating = ReadRequiredInt(root, "rating");
            var epStatus = ReadRequiredInt(root, "ep_status");
            var volStatus = ReadRequiredInt(root, "vol_status");
            if (statusId < 1 || statusId > 5 || rating < 0 || rating > 10 || epStatus < 0 || volStatus < 0 ||
                !root.TryGetProperty("lasttouch", out var lastTouchElement) || lastTouchElement.ValueKind != JsonValueKind.Number)
                throw new FormatException("旧版收藏响应字段越界或不完整。");
            if (!lastTouchElement.TryGetInt64(out var lastTouch))
                throw new FormatException("旧版收藏响应字段越界或不完整。");
            if (!root.TryGetProperty("comment", out var commentElement) ||
                (commentElement.ValueKind != JsonValueKind.String && commentElement.ValueKind != JsonValueKind.Null))
                throw new FormatException("旧版收藏响应缺少有效评论字段。");
            if (!root.TryGetProperty("private", out var privateElement))
                throw new FormatException("旧版收藏响应缺少隐私字段。");
            int isPrivate;
            if (privateElement.ValueKind == JsonValueKind.True || privateElement.ValueKind == JsonValueKind.False)
                isPrivate = privateElement.GetBoolean() ? 1 : 0;
            else if (privateElement.ValueKind == JsonValueKind.Number && privateElement.TryGetInt32(out var privateValue) &&
                (privateValue == 0 || privateValue == 1))
                isPrivate = privateValue;
            else throw new FormatException("旧版收藏响应的隐私字段无效。");
            if (!root.TryGetProperty("tag", out var tagsElement) && !root.TryGetProperty("tags", out tagsElement))
                throw new FormatException("旧版收藏响应缺少标签字段。");
            if (tagsElement.ValueKind != JsonValueKind.Array)
                throw new FormatException("旧版收藏响应的标签字段无效。");
            var tags = new List<string>();
            foreach (var tag in tagsElement.EnumerateArray())
            {
                if (tag.ValueKind != JsonValueKind.String) throw new FormatException("旧版收藏响应含有无效标签。");
                tags.Add(tag.GetString());
            }

            var subjectType = _bgmCache.Subject(subjectId)?.Type ?? SubjectType.Anime;
            var existingStatus = new CollectionStatus
            {
                Id = (CollectionStatusType)statusId,
                Type = statusElement.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
                    ? typeElement.GetString() : null,
                Name = statusElement.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString() : null
            };
            User user = null;
            if (root.TryGetProperty("user", out var userElement) && userElement.ValueKind == JsonValueKind.Object)
                user = JsonSerializer.Deserialize<User>(userElement.GetRawText(), ReadOnlyApiJsonOptions);
            return new CollectionStatusE
            {
                Status = CreateCollectionStatus((CollectionStatusType)statusId, subjectType, existingStatus),
                Rating = rating,
                Comment = commentElement.ValueKind == JsonValueKind.Null ? string.Empty : commentElement.GetString(),
                Tags = tags,
                EpStatus = epStatus,
                VolStatus = volStatus,
                LastTouch = lastTouch,
                Private = isPrivate,
                User = user
            };
        }

        private static void ValidateCollectionCandidate(CollectionStatusReadCandidate candidate)
        {
            if (candidate == null || (candidate.NotCollected && candidate.Status != null) ||
                (!candidate.NotCollected && candidate.Status?.Status == null))
                throw new FormatException("收藏结果不完整。");
        }

        private static int ReadRequiredInt(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var result))
                throw new FormatException("收藏响应缺少有效字段：" + name);
            return result;
        }

        private static CollectionStatus CreateCollectionStatus(CollectionStatusType type, SubjectType subjectType, CollectionStatus existing = null)
        {
            return new CollectionStatus
            {
                Id = type,
                Type = string.IsNullOrWhiteSpace(existing?.Type) ? type.GetValue() : existing.Type,
                Name = string.IsNullOrWhiteSpace(existing?.Name) ? type.GetDesc(subjectType) : existing.Name
            };
        }

        /// <summary>
        /// 获取条目的公共标签建议。
        /// </summary>
        public async Task<List<SubjectTag>> SubjectTags(string subjectId)
        {
            var uri = new Uri($"{HOST}/v0/subjects/{Uri.EscapeDataString(subjectId)}");
            var subject = await GetReadOnlyJsonAsync<V0Subject>(uri.ToString());
            return subject?.Tags ?? new List<SubjectTag>();
        }

        /// <summary>
        /// 从网站登录态的收藏编辑页读取当前账号的标签建议。
        /// </summary>
        public async Task<List<SubjectTag>> UserTags(string subjectId, SubjectType subjectType)
        {
            if (!_bgmOAuth.IsLogin || _bgmOAuth.MyToken == null)
            {
                throw new InvalidOperationException("请先登录 Bangumi 账号。");
            }
            if (string.IsNullOrWhiteSpace(subjectId))
            {
                throw new ArgumentException("A Bangumi subject identifier is required.", nameof(subjectId));
            }
            if (_authenticatedHtmlTransportOverride == null)
            {
                throw new InvalidOperationException("请先在账户菜单的“登录并授权”页完成登录，以读取我的标签。");
            }

            var cacheKey = $"{_bgmOAuth.MyToken.UserId}:{(int)subjectType}";
            if (_userTagsCache.TryGetValue(cacheKey, out var cached) &&
                DateTime.UtcNow - cached.LoadedAtUtc < TimeSpan.FromHours(1))
            {
                return cached.Tags.Select(CloneTag).ToList();
            }

            var cacheVersion = Interlocked.Read(ref _userTagsCacheVersion);
            try
            {
                var uri = new Uri($"https://bgm.tv/update/{Uri.EscapeDataString(subjectId)}?keepThis=false");
                var response = await _authenticatedHtmlTransportOverride(uri, "GET", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Accept"] = "text/html,application/xhtml+xml"
                }, null);
                if (response == null || response.StatusCode < 200 || response.StatusCode > 299)
                {
                    var status = response?.StatusCode ?? 0;
                    throw new HttpRequestException($"Bangumi authenticated tag page failed with HTTP {status}.");
                }

                var html = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
                var tags = ParseMyTags(html, out var markerFound);
                if (!markerFound)
                    throw new InvalidOperationException("未能在收藏编辑页中定位我的标签区域。");

                if (cacheVersion == Interlocked.Read(ref _userTagsCacheVersion))
                {
                    _userTagsCache[cacheKey] = new UserTagsCacheEntry
                    {
                        LoadedAtUtc = DateTime.UtcNow,
                        Tags = tags.Select(CloneTag).ToList()
                    };
                }
                return tags;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Collection.MyTags] REQUEST_FAILED type={ex.GetType().Name}");
                throw;
            }
        }

        private static List<SubjectTag> ParseMyTags(string html, out bool markerFound)
        {
            const string marker = "<span class=\"tip_j ll\">我的标签 </span>";
            var markerIndex = (html ?? string.Empty).IndexOf(marker, StringComparison.Ordinal);
            markerFound = markerIndex >= 0;
            if (!markerFound) return new List<SubjectTag>();

            var section = html.Substring(markerIndex + marker.Length);
            var tags = new List<SubjectTag>();
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                section,
                @"<a\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bbtnGray\b[^'""]*['""])[^>]*>(?<text>.*?)</a\s*>",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline))
            {
                var name = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(match.Groups["text"].Value, "<[^>]+>", string.Empty)).Trim();
                if (name.Length == 0 || tags.Any(tag => string.Equals(tag.Name, name, StringComparison.OrdinalIgnoreCase))) continue;
                tags.Add(new SubjectTag { Name = name });
                if (tags.Count == 15) break;
            }
            return tags;
        }

        private static SubjectTag CloneTag(SubjectTag tag)
        {
            return new SubjectTag { Name = tag?.Name, Count = tag?.Count ?? 0, TotalCount = tag?.TotalCount ?? 0 };
        }

        /// <summary>
        /// 获取指定条目收藏信息，批量。
        /// </summary>
        /// <param name="subjectId"></param>
        /// <returns></returns>
        public Task<Dictionary<string, CollectionStatus>> Status(IEnumerable<string> subjectIds)
        {
            if (subjectIds == null)
            {
                throw new ArgumentNullException(nameof(subjectIds));
            }
            return StatusInternal(subjectIds);
        }

        private async Task<Dictionary<string, CollectionStatus>> StatusInternal(IEnumerable<string> subjectIds)
        {
            var requestedIds = subjectIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
            var status = new Dictionary<string, CollectionStatus>();
            var token = _bgmOAuth.MyToken;
            var userId = token?.UserId ?? 0;
            var accessToken = token?.Token;
            var readVersion = GetUserCollectionReadVersion();
            for (int i = 0; i < requestedIds.Count; i += 20)
            {
                if (!IsCurrentUserRead(readVersion, userId, accessToken))
                    throw new OperationCanceledException("登录账户或收藏数据已改变。");
                var url = $"{HOST}/user/{_bgmOAuth.MyToken.UserId}/collection"
                    .SetQueryParams(new
                    {
                        ids = string.Join(",", requestedIds.Skip(i).Take(20))
                    }).ToString();
                var result = await GetReadOnlyJsonAsync<Dictionary<string, CollectionStatus>>(url);
                if (result == null)
                    throw new FormatException("批量收藏响应为空。");
                foreach (var item in result)
                    if (!string.IsNullOrWhiteSpace(item.Key) && item.Value != null) status[item.Key] = item.Value;
            }
            lock (_userCollectionReadSync)
            {
                if (!IsCurrentUserRead(readVersion, userId, accessToken))
                    throw new OperationCanceledException("登录账户或收藏数据已改变。");
                foreach (var item in status) _bgmCache.UpdateStatus(item.Key, item.Value);
            }
            return status;
        }

        /// <summary>
        /// 获取用户指定条目收视进度。
        /// </summary>
        /// <param name="subject_id"></param>
        /// <returns></returns>
        public async Task<Progress> Progress(string subject_id, bool updateCache = true, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (!_bgmOAuth.IsLogin || _bgmOAuth.MyToken == null)
            {
                var anonymous = new Progress
                {
                    SubjectId = int.TryParse(subject_id, out var anonymousSubjectId) ? anonymousSubjectId : 0,
                    Eps = new List<EpStatusE>()
                };
                return updateCache ? _bgmCache.UpdateProgress(subject_id, anonymous) : anonymous;
            }
            if (!int.TryParse(subject_id, out var parsedSubjectId) || parsedSubjectId <= 0)
                throw new ArgumentException("条目 ID 无效。", nameof(subject_id));
            var subjectId = Uri.EscapeDataString(parsedSubjectId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var token = _bgmOAuth.MyToken;
            var userId = token.UserId;
            var accessToken = token.Token;
            var readVersion = GetUserCollectionReadVersion();
            const int limit = 100;
            var v0Uri = new Uri($"{HOST}/v0/users/-/collections/{subjectId}/episodes");
            var legacyUri = new Uri($"{HOST}/user/{userId}/progress?subject_id={subjectId}");
            var result = await ReadUserDataWithFallbackAsync(
                "progress",
                "v0-progress",
                () => GetAllV0ProgressAsync(v0Uri, parsedSubjectId, limit, cancellationToken),
                "legacy-progress",
                async () =>
                {
                    var response = await GetAuthenticatedApiJsonResultAsync<JsonElement>(legacyUri, "Subject.Progress.Legacy", accessToken);
                    if (response.NotFound) throw new HttpRequestException("HTTP 404 (legacy progress)");
                    return ParseLegacyProgress(response.Value, parsedSubjectId);
                },
                progress => ValidateProgress(progress, parsedSubjectId),
                progress => "count=" + progress.Eps.Count,
                readVersion,
                userId,
                accessToken,
                cancellationToken);
            if (!updateCache) return result;
            lock (_userCollectionReadSync)
            {
                if (!IsCurrentUserRead(readVersion, userId, accessToken))
                    throw new OperationCanceledException("登录账户或章节进度已改变。", cancellationToken);
                return _bgmCache.UpdateProgress(subject_id, result);
            }
        }

        private async Task<Progress> GetAllV0ProgressAsync(Uri endpoint, int subjectId, int limit, CancellationToken cancellationToken)
        {
            var result = new Progress { SubjectId = subjectId, Eps = new List<EpStatusE>() };
            var episodeIds = new HashSet<int>();
            int? expectedTotal = null;
            var offset = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var uri = new Uri(endpoint.AbsoluteUri.SetQueryParams(new { limit, offset }).ToString());
                PagedUserEpisodeCollection page;
                try { page = await GetReadOnlyJsonAsync<PagedUserEpisodeCollection>(uri.AbsoluteUri); }
                catch (JsonException)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine("[Subject.Progress.Validation] FAILED reason=json_deserialization");
                    throw;
                }
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Subject.Progress.Validation] PAGE_HEADER data_present={(page?.Data != null)} total_present={(page?.Total.HasValue == true)} offset_present={(page?.Offset.HasValue == true)} limit_present={(page?.Limit.HasValue == true)} requested_offset={offset} requested_limit={limit} response_offset={page?.Offset?.ToString() ?? "missing"} response_limit={page?.Limit?.ToString() ?? "missing"} response_total={page?.Total?.ToString() ?? "missing"} data_count={page?.Data?.Count.ToString() ?? "missing"}");
                if (page?.Data == null || !page.Total.HasValue || !page.Offset.HasValue || !page.Limit.HasValue)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine("[Subject.Progress.Validation] FAILED reason=missing_page_field");
                    throw new FormatException("v0 章节进度分页缺少 data、total、limit 或 offset。");
                }
                if (page.Offset.Value != offset || page.Limit.Value != limit || page.Total.Value < 0 || page.Data.Count > limit ||
                    offset + page.Data.Count > page.Total.Value)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.Progress.Validation] FAILED reason=page_field_mismatch offset_matches={(page.Offset.Value == offset)} limit_matches={(page.Limit.Value == limit)} total_nonnegative={(page.Total.Value >= 0)} count_within_limit={(page.Data.Count <= limit)} count_within_total={(offset + page.Data.Count <= page.Total.Value)}");
                    throw new FormatException("v0 章节进度分页字段不一致。");
                }
                if (expectedTotal.HasValue && expectedTotal.Value != page.Total.Value)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine("[Subject.Progress.Validation] FAILED reason=total_changed");
                    throw new FormatException("v0 章节进度分页期间 total 发生变化。");
                }
                expectedTotal = page.Total.Value;
                var recordIndex = 0;
                foreach (var record in page.Data)
                {
                    AddV0ProgressRecord(result, record, episodeIds, recordIndex);
                    recordIndex++;
                }
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Subject.Progress] PAGE source=v0 subjectId={subjectId} offset={offset} count={page.Data.Count} total={page.Total.Value}");
                offset += page.Data.Count;
                if (offset == expectedTotal.Value) break;
                if (page.Data.Count == 0)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine("[Subject.Progress.Validation] FAILED reason=empty_before_total");
                    throw new FormatException("v0 章节进度在 total 尚未完成时返回空页。");
                }
            }
            return result;
        }

        private static void AddV0ProgressRecord(Progress result, UserEpisodeCollection record, HashSet<int> episodeIds, int recordIndex)
        {
            var episodePresent = record?.Episode != null;
            var idValid = episodePresent && record.Episode.Id > 0;
            var statusPresent = record?.Type.HasValue == true;
            var statusValid = statusPresent && (record.Type.Value == 0 || IsPersistedEpisodeStatus(record.Type.Value));
            var unique = idValid && episodeIds.Add(record.Episode.Id);
            if (!episodePresent || !idValid || !statusValid || !unique)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.Progress.Validation] FAILED reason=invalid_record record_index={recordIndex} record_present={(record != null)} episode_present={episodePresent} id_valid={idValid} status_present={statusPresent} status_valid={statusValid} id_unique={unique}");
                throw new FormatException("v0 章节进度包含无效或重复记录。");
            }
            if (record.Type.Value != 0)
                result.Eps.Add(CreateEpisodeStatus(record.Episode.Id, (EpStatusType)record.Type.Value));
        }

        private static Progress ParseLegacyProgress(JsonElement root, int subjectId)
        {
            // The legacy API returns JSON null for a successful request with no progress.
            if (root.ValueKind == JsonValueKind.Null)
                return new Progress { SubjectId = subjectId, Eps = new List<EpStatusE>() };
            if (root.ValueKind == JsonValueKind.Array)
            {
                var matches = root.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.Object &&
                        item.TryGetProperty("subject_id", out var id) && id.ValueKind == JsonValueKind.Number &&
                        id.TryGetInt32(out var value) && value == subjectId)
                    .ToList();
                if (root.GetArrayLength() == 0)
                    return new Progress { SubjectId = subjectId, Eps = new List<EpStatusE>() };
                if (matches.Count != 1)
                    throw new FormatException("旧版进度数组没有且仅有一条匹配当前条目的记录。");
                root = matches[0];
            }
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("subject_id", out var subjectElement) ||
                subjectElement.ValueKind != JsonValueKind.Number || !subjectElement.TryGetInt32(out var responseSubjectId) ||
                responseSubjectId != subjectId || !root.TryGetProperty("eps", out var episodesElement) ||
                episodesElement.ValueKind != JsonValueKind.Array)
                throw new FormatException("旧版进度响应缺少匹配的 subject_id 或 eps 数组。");

            var result = new Progress { SubjectId = subjectId, Eps = new List<EpStatusE>() };
            var ids = new HashSet<int>();
            foreach (var episode in episodesElement.EnumerateArray())
            {
                if (episode.ValueKind != JsonValueKind.Object || !episode.TryGetProperty("id", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.Number || !idElement.TryGetInt32(out var episodeId) || episodeId <= 0 ||
                    !episode.TryGetProperty("status", out var statusElement) || statusElement.ValueKind != JsonValueKind.Object ||
                    !statusElement.TryGetProperty("id", out var statusIdElement) || statusIdElement.ValueKind != JsonValueKind.Number ||
                    !statusIdElement.TryGetInt32(out var statusId) || !IsPersistedEpisodeStatus(statusId) || !ids.Add(episodeId))
                    throw new FormatException("旧版进度响应含有无效、未知或重复的章节状态。");
                result.Eps.Add(CreateEpisodeStatus(episodeId, (EpStatusType)statusId));
            }
            return result;
        }

        private static void ValidateProgress(Progress progress, int subjectId)
        {
            if (progress == null || progress.SubjectId != subjectId || progress.Eps == null)
                throw new FormatException("章节进度结果不完整或条目不匹配。");
            var ids = new HashSet<int>();
            foreach (var episode in progress.Eps)
            {
                if (episode == null || episode.Id <= 0 || episode.Status == null || !IsPersistedEpisodeStatus((int)episode.Status.Id) ||
                    !ids.Add(episode.Id))
                    throw new FormatException("章节进度结果含有无效或重复记录。");
            }
        }

        private static bool IsPersistedEpisodeStatus(int status) =>
            status == (int)EpStatusType.queue || status == (int)EpStatusType.watched || status == (int)EpStatusType.drop;

        private static EpStatusE CreateEpisodeStatus(int episodeId, EpStatusType status) => new EpStatusE
        {
            Id = episodeId,
            Status = new EpStatus
            {
                Id = status,
                CnName = status.GetCnName(),
                CssName = status.GetCssName(),
                UrlName = status.GetUrlName()
            }
        };

        /// <summary>
        /// 更新指定条目收藏状态。
        /// </summary>
        /// <param name="subjectId"></param>
        /// <param name="collectionStatusEnum"></param>
        /// <param name="comment"></param>
        /// <param name="rating"></param>
        /// <param name="privacy"></param>
        /// <returns></returns>
        public async Task<CollectionStatusE> UpdateStatus(
            string subjectId, CollectionStatusType collectionStatusEnum,
            string comment = null, string rating = null, string privacy = null, string tags = null)
        {
            if (string.IsNullOrWhiteSpace(subjectId)) throw new ArgumentException("条目 ID 不能为空。", nameof(subjectId));
            if (!_bgmOAuth.IsLogin || _bgmOAuth.MyToken == null)
                throw new InvalidOperationException("请先登录并授权后再修改收藏。需要 OAuth write:collection 权限。");
            var updateUserId = _bgmOAuth.MyToken.UserId;
            var updateAccessToken = _bgmOAuth.MyToken.Token;

            // Read the existing values before a partial update so that quick actions do not erase them.
            MarkUserCollectionChanged();
            var previous = await Status(subjectId);
            var normalizedTags = tags == null ? null : tags.Split(new[] { ' ', '\t', '\r', '\n', ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(tag => tag.Trim()).Where(tag => tag.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (rating != null && (!int.TryParse(rating, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var parsedRate) || parsedRate < 0 || parsedRate > 10))
                throw new ArgumentException("评分必须在 0 到 10 之间。", nameof(rating));
            int rate = rating == null ? previous?.Rating ?? 0 : int.Parse(rating, System.Globalization.CultureInfo.InvariantCulture);
            string effectiveComment = comment ?? previous?.Comment ?? string.Empty;
            string effectivePrivacy = privacy ?? (previous?.Private == 1 ? "1" : "0");
            var effectiveTags = normalizedTags ?? previous?.Tags ?? new List<string>();

            if (previous?.Status?.Id == collectionStatusEnum && previous.Rating == rate &&
                string.Equals(previous.Comment ?? string.Empty, effectiveComment, StringComparison.Ordinal) &&
                previous.Private == (effectivePrivacy == "1" ? 1 : 0) &&
                new HashSet<string>(previous.Tags ?? new List<string>(), StringComparer.OrdinalIgnoreCase).SetEquals(effectiveTags))
                return previous;

            var uri = new Uri($"{HOST}/collection/{Uri.EscapeDataString(subjectId)}/update");
            var fields = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("status", collectionStatusEnum.GetValue()),
                new KeyValuePair<string, string>("comment", effectiveComment),
                new KeyValuePair<string, string>("rating", rate.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("privacy", effectivePrivacy),
                new KeyValuePair<string, string>("tags", string.Join(" ", effectiveTags))
            };
            bool websiteFallback = false;
            try
            {
                var response = await SendEchApiAsync(uri, "POST", new Dictionary<string, string>
                {
                    ["Accept"] = "application/json",
                    ["Content-Type"] = "application/x-www-form-urlencoded"
                }, await EncodeFormAsync(fields), allowNotFound: true);
                websiteFallback = response.StatusCode == (int)HttpStatusCode.NotFound;
                if (!websiteFallback)
                {
                    string body = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
                    if (string.IsNullOrWhiteSpace(body)) throw new InvalidOperationException("收藏更新没有返回可确认的结果。");
                    using (var json = JsonDocument.Parse(body))
                    {
                        var root = json.RootElement;
                        if (root.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("收藏更新返回了无法识别的结果。");
                        if (root.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var codeValue) && codeValue == 404)
                            websiteFallback = true;
                        else if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String &&
                                 !string.IsNullOrWhiteSpace(error.GetString()) && !string.Equals(error.GetString(), "OK", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("收藏更新被服务器拒绝：" + error.GetString());
                        else if (root.TryGetProperty("code", out code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out codeValue) && codeValue >= 400)
                            throw new InvalidOperationException("收藏更新被服务器拒绝，错误代码：" + codeValue);
                        else if (!root.TryGetProperty("status", out _) && !root.TryGetProperty("error", out _) && !root.TryGetProperty("code", out _))
                            throw new InvalidOperationException("收藏更新返回了无法确认的结果。");
                    }
                }
                if (websiteFallback)
                    await UpdateStatusOnWebsiteAsync(subjectId, collectionStatusEnum, rate, effectiveComment, effectivePrivacy, effectiveTags);
            }
            catch (HttpRequestException ex) when (ex.Message.IndexOf("HTTP 403", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                throw new HttpRequestException("修改收藏被 Bangumi 拒绝（HTTP 403）。请重新登录并授予 write:collection 权限后重试。", ex);
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Collection.Update] FAILED subjectId={subjectId} path={(websiteFallback ? "website" : "legacy-api")} type={ex.GetType().Name}");
                throw;
            }

            var verificationVersion = MarkUserCollectionChanged();
            if (tags != null)
            {
                Interlocked.Increment(ref _userTagsCacheVersion);
                _userTagsCache.Clear();
            }
            try
            {
                var confirmed = await Status(subjectId);
                if (confirmed?.Status?.Id == collectionStatusEnum && confirmed.Rating == rate &&
                    string.Equals(confirmed.Comment ?? string.Empty, effectiveComment, StringComparison.Ordinal) &&
                    confirmed.Private == (effectivePrivacy == "1" ? 1 : 0) &&
                    new HashSet<string>(confirmed.Tags ?? new List<string>(), StringComparer.OrdinalIgnoreCase).SetEquals(effectiveTags))
                    return confirmed;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Collection.Update] REFRESH_FAILED subjectId={subjectId} type={ex.GetType().Name}");
            }

            // Do not invent an updated timestamp when the read endpoint is delayed or unavailable.
            var subjectType = _bgmCache.Subject(subjectId)?.Type ?? SubjectType.Anime;
            var fallbackStatus = new CollectionStatusE
            {
                Status = new CollectionStatus { Id = collectionStatusEnum, Type = collectionStatusEnum.GetValue(), Name = collectionStatusEnum.GetDesc(subjectType) },
                Rating = rate, Comment = effectiveComment, Tags = effectiveTags,
                EpStatus = previous?.EpStatus ?? 0, VolStatus = previous?.VolStatus ?? 0,
                LastTouch = previous?.LastTouch ?? 0, Private = effectivePrivacy == "1" ? 1 : 0, User = previous?.User
            };
            lock (_userCollectionReadSync)
            {
                if (IsCurrentUserRead(verificationVersion, updateUserId, updateAccessToken))
                    return _bgmCache.UpdateStatus(subjectId, fallbackStatus);
            }
            return fallbackStatus;
        }

        private async Task UpdateStatusOnWebsiteAsync(string subjectId, CollectionStatusType collectionStatus, int rate,
            string comment, string privacy, List<string> tags)
        {
            var subjectUri = new Uri($"https://bgm.tv/subject/{Uri.EscapeDataString(subjectId)}");
            var subjectPage = await SendAuthenticatedTimelineActionAsync(subjectUri, "GET", null, "https://bgm.tv/", "Collection.Update.FormHash");
            if (subjectPage.StatusCode < 200 || subjectPage.StatusCode > 299)
                throw new HttpRequestException($"读取收藏编辑凭证失败，HTTP {subjectPage.StatusCode}。");
            var formHash = ParseSubjectCollectionFormHash(Encoding.UTF8.GetString(subjectPage.Body ?? Array.Empty<byte>()));
            if (string.IsNullOrWhiteSpace(formHash)) throw new InvalidOperationException("条目页面未提供收藏编辑凭证，请重新登录后重试。");
            var uri = new Uri($"https://bgm.tv/subject/{Uri.EscapeDataString(subjectId)}/interest/update?gh={Uri.EscapeDataString(formHash)}");
            var form = new[]
            {
                new KeyValuePair<string, string>("referer", "subject"),
                new KeyValuePair<string, string>("interest", ((int)collectionStatus).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("rating", rate.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("tags", string.Join(" ", tags)),
                new KeyValuePair<string, string>("comment", comment),
                new KeyValuePair<string, string>("privacy", privacy),
                new KeyValuePair<string, string>("update", "保存")
            };
            var response = await SendAuthenticatedTimelineActionAsync(uri, "POST", await EncodeFormAsync(form), subjectUri.AbsoluteUri, "Collection.Update.Website");
            if ((response.StatusCode < 200 || response.StatusCode > 299) && response.StatusCode != 302 && response.StatusCode != 303)
                throw new HttpRequestException($"网页收藏更新失败，HTTP {response.StatusCode}。");
            if (response.StatusCode == 302 || response.StatusCode == 303)
            {
                string location = null;
                response.Headers?.TryGetValue("Location", out location);
                if (string.IsNullOrWhiteSpace(location) || !Uri.TryCreate(uri, location, out var target) ||
                    target.Scheme != Uri.UriSchemeHttps || target.Host != "bgm.tv" || target.AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("网站登录会话已失效或更新结果无法确认，请重新登录后检查收藏。");
            }
            else
            {
                var body = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
                if (Regex.IsMatch(body, "<form[^>]+(?:id|action)=[\\\"'](?:login|/login)", RegexOptions.IgnoreCase))
                    throw new InvalidOperationException("网站登录会话已失效，请重新登录后重试。");
            }
            // Website updates can be delayed; verify the server state before reporting success.
            await Task.Delay(TimeSpan.FromSeconds(2));
            var confirmed = await Status(subjectId);
            if (confirmed?.Status?.Id != collectionStatus || confirmed.Rating != rate ||
                !string.Equals(confirmed.Comment ?? string.Empty, comment, StringComparison.Ordinal) ||
                confirmed.Private != (privacy == "1" ? 1 : 0) ||
                !new HashSet<string>(confirmed.Tags ?? new List<string>(), StringComparer.OrdinalIgnoreCase).SetEquals(tags))
                throw new InvalidOperationException("服务器尚未确认收藏更新，请刷新后检查结果。");
        }

        /// <summary>Removes the current user's collection for a subject.</summary>
        public async Task<bool> DeleteStatus(string subjectId)
        {
            if (string.IsNullOrWhiteSpace(subjectId))
                throw new ArgumentException("条目 ID 不能为空。", nameof(subjectId));
            if (!_bgmOAuth.IsLogin || _bgmOAuth.MyToken == null)
                throw new InvalidOperationException("请先登录并授权后再删除收藏。需要 OAuth write:collection 权限。");

            MarkUserCollectionChanged();
            var subjectUri = new Uri($"https://bgm.tv/subject/{Uri.EscapeDataString(subjectId)}");
            Uri removeUri = null;
            try
            {
                var subjectPage = await SendAuthenticatedTimelineActionAsync(subjectUri, "GET", null,
                    "https://bgm.tv/", "Collection.Delete.FormHash");
                if (subjectPage.StatusCode < 200 || subjectPage.StatusCode > 299)
                    throw new HttpRequestException($"读取条目页面失败，HTTP {subjectPage.StatusCode}。");

                var formHash = ParseSubjectCollectionFormHash(
                    Encoding.UTF8.GetString(subjectPage.Body ?? Array.Empty<byte>()));
                if (string.IsNullOrWhiteSpace(formHash))
                    throw new InvalidOperationException("条目页面未提供删除凭证，请重新登录后重试。");

                removeUri = new Uri($"https://bgm.tv/subject/{Uri.EscapeDataString(subjectId)}/remove?gh={Uri.EscapeDataString(formHash)}");
                var response = await SendAuthenticatedTimelineActionAsync(removeUri, "POST", null,
                    subjectUri.AbsoluteUri, "Collection.Delete");
                // The website form endpoint redirects after handling a POST. The selected
                // transport intentionally does not follow redirects, so confirm via the API.
                var expectedPostRedirect = response.StatusCode == 302 || response.StatusCode == 303;
                if ((response.StatusCode < 200 || response.StatusCode > 299) && !expectedPostRedirect)
                    throw new HttpRequestException($"删除收藏失败，HTTP {response.StatusCode}。");

                // The website action may return before the collection read endpoint is updated.
                await Task.Delay(TimeSpan.FromSeconds(2));
                if (await Status(subjectId) != null)
                    throw new InvalidOperationException("服务器尚未确认收藏已删除，请稍后刷新并重试。");
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Collection.Delete] FAILED subjectId={subjectId} method=POST host=bgm.tv path={(removeUri?.AbsolutePath ?? subjectUri.AbsolutePath)} type={ex.GetType().Name} transport={(UseEchForApi ? "ECH" : "System")}");
                throw;
            }

            Interlocked.Increment(ref _userTagsCacheVersion);
            _userTagsCache.Clear();
            MarkUserCollectionChanged();
            Bangumi.Api.Common.DebugOutput.WriteLine(
                $"[Collection.Delete] SUCCESS subjectId={subjectId} method=POST host=bgm.tv path={removeUri.AbsolutePath} transport={(UseEchForApi ? "ECH" : "System")}");
            return true;
        }

        private static string ParseSubjectCollectionFormHash(string html)
        {
            foreach (Match form in Regex.Matches(html ?? string.Empty, @"<form\b[^>]*>", RegexOptions.IgnoreCase))
            {
                var tag = form.Value;
                if (!Regex.IsMatch(tag,
                    @"(?:^|\s)id\s*=\s*(?:""collectBoxForm""|'collectBoxForm'|collectBoxForm)(?=[\s/>])",
                    RegexOptions.IgnoreCase))
                {
                    continue;
                }

                var action = Regex.Match(tag,
                    @"(?:^|\s)action\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))",
                    RegexOptions.IgnoreCase);
                if (!action.Success) return string.Empty;

                var actionValue = action.Groups[1].Success ? action.Groups[1].Value
                    : action.Groups[2].Success ? action.Groups[2].Value
                    : action.Groups[3].Value;
                var gh = Regex.Match(System.Net.WebUtility.HtmlDecode(actionValue), @"(?:[?&])gh=([^&#]*)",
                    RegexOptions.IgnoreCase);
                if (!gh.Success) return string.Empty;

                return Uri.UnescapeDataString(gh.Groups[1].Value.Replace("+", " "));
            }

            return string.Empty;
        }

        /// <summary>
        /// 更新收视进度。
        /// </summary>
        /// <param name="ep"></param>
        /// <param name="status"></param>
        /// <returns></returns>
        public async Task<bool> UpdateProgress(string ep, EpStatusType status)
        {
            MarkUserCollectionChanged();
            var url = $"{HOST}/ep/{ep}/status/{status}";
            string result;
            if (UseEchForApi)
            {
                var response = await SendEchApiAsync(new Uri(url), "GET");
                result = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
            }
            else
            {
                result = await TraceFlurlNetworkRequestAsync("Episode.Progress.Update", "GET", new Uri(url), () => url.GetAsync().ReceiveString());
            }
            bool success = result.Contains("\"error\":\"OK\"");
            if (success)
            {
                var episodeId = int.Parse(ep);
                lock (_userCollectionReadSync)
                {
                    MarkUserCollectionChanged();
                    try { _bgmCache.UpdateProgress(episodeId, status); }
                    finally { MarkUserCollectionChanged(); }
                }
            }
            return success;
        }

        /// <summary>
        /// 批量更新收视进度。
        /// 仅支持标记为看过。
        /// 使用 post 的 UrlEncoded 提交进行更新，更新收藏状态使用相同方法。
        /// </summary>
        /// <param name="ep"></param>
        /// <param name="ep_id">章节id，逗号分隔</param>
        /// <returns></returns>
        public async Task<bool> UpdateProgressBatch(int ep, string ep_id)
        {
            MarkUserCollectionChanged();
            var url = $"{HOST}/ep/{ep}/status/{EpStatusType.watched}";
            string result;
            if (UseEchForApi)
            {
                var body = await EncodeFormAsync(new[] { new KeyValuePair<string, string>("ep_id", ep_id) });
                var response = await SendEchApiAsync(new Uri(url), "POST",
                    new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" }, body);
                result = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
            }
            else
            {
                result = await TraceFlurlNetworkRequestAsync("Episode.Progress.BatchUpdate", "POST", new Uri(url), () =>
                    url.PostUrlEncodedAsync(new { ep_id }).ReceiveString());
            }
            bool success = result.Contains("\"error\":\"OK\"");
            if (success)
            {
                var episodeIds = ep_id.Split(',').Select(int.Parse).ToList();
                lock (_userCollectionReadSync)
                {
                    MarkUserCollectionChanged();
                    try
                    {
                        foreach (var item in episodeIds)
                            _bgmCache.UpdateProgress(item, EpStatusType.watched);
                    }
                    finally { MarkUserCollectionChanged(); }
                }
            }
            return success;
        }

        /// <summary>
        /// 批量更新书籍阅读进度。
        /// 使用 post 的 UrlEncoded 提交进行更新，更新收藏状态使用相同方法。
        /// </summary>
        /// <param name="subjectId">条目 ID</param>
        /// <param name="watched_eps">章节话数</param>
        /// <param name="watched_vols">书籍卷数</param>
        /// <returns></returns>
        public async Task<bool> UpdateBookProgress(string subjectId, string watched_eps, string watched_vols)
        {
            MarkUserCollectionChanged();
            var url = $"{HOST}/subject/{subjectId}/update/watched_eps";
            string result;
            if (UseEchForApi)
            {
                var body = await EncodeFormAsync(new[]
                {
                    new KeyValuePair<string, string>("subject_id", subjectId),
                    new KeyValuePair<string, string>("watched_eps", watched_eps),
                    new KeyValuePair<string, string>("watched_vols", watched_vols)
                });
                var response = await SendEchApiAsync(new Uri(url), "POST",
                    new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" }, body);
                result = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
            }
            else
            {
                result = await TraceFlurlNetworkRequestAsync("Subject.BookProgress.Update", "POST", new Uri(url), () =>
                    url.PostUrlEncodedAsync(new { subject_id = subjectId, watched_eps, watched_vols }).ReceiveString());
            }
            bool success = result.Contains("\"error\":\"Accepted\"");
            if (success)
            {
                lock (_userCollectionReadSync)
                {
                    MarkUserCollectionChanged();
                    try { _bgmCache.UpdateBookProgress(subjectId, watched_eps, watched_vols); }
                    finally { MarkUserCollectionChanged(); }
                }
            }
            return success;
        }

        /// <summary>
        /// 获取时间表。
        /// </summary>
        /// <returns></returns>
        public async Task<List<Calendar>> Calendar()
        {
            List<Calendar> result;
            result = await GetReadOnlyJsonAsync<List<Calendar>>($"{HOST}/calendar") ?? new List<Calendar>();
            foreach (var bangumiCalendar in result)
            {
                foreach (var item in bangumiCalendar.Items)
                {
                    item.Name = System.Net.WebUtility.HtmlDecode(item.Name);
                    item.NameCn = System.Net.WebUtility.HtmlDecode(item.NameCn);
                    item.Images?.ConvertImageHttpToHttps();
                }
            }
            return _bgmCache.UpdateCalendar(result);
        }
        /// <summary>
        /// 获取搜索结果。
        /// </summary>
        /// <param name="keyWord"></param>
        /// <param name="type"></param>
        /// <param name="start"></param>
        /// <param name="max_results"></param>
        /// <returns></returns>
        public async Task<SearchResult> Search(string keyWord, string type, int start, int max_results)
        {
            var url = $"{HOST}/search/subject/{keyWord}"
                .SetQueryParams(new
                {
                    type,
                    responseGroup = "small",
                    start,
                    max_results
                }).ToString();
            SearchResult result = await GetReadOnlyJsonAsync<SearchResult>(url);
            if (result?.Results == null)
            {
                return new SearchResult
                {
                    ResultCount = 0,
                    Results = new List<SubjectForSearch>()
                };
            }
            foreach (var item in result.Results)
            {
                item.Name = System.Net.WebUtility.HtmlDecode(item.Name);
                item.NameCn = System.Net.WebUtility.HtmlDecode(item.NameCn);
                item.Images?.ConvertImageHttpToHttps();
            }
            return result;
        }

        public async Task<WebsiteSearchPage> SearchWebsite(string keyword, int page)
        {
            if (string.IsNullOrWhiteSpace(keyword)) throw new ArgumentException("搜索关键词不能为空。", nameof(keyword));
            if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
            string query = Uri.EscapeDataString(keyword.Trim().Replace(" ", "+"));
            var uri = new Uri($"https://bgm.tv/mono_search/{query}?cat=all&page={page}&legacy=0");
            var html = await GetPublicHtmlAsync(uri, "Search.Mono", true);
            return WebsiteSearchHtmlParser.Parse(html, page);
        }
    }
}

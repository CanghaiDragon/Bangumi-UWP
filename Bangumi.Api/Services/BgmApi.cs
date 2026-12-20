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
        private readonly ConcurrentDictionary<string, UserTagsCacheEntry> _userTagsCache =
            new ConcurrentDictionary<string, UserTagsCacheEntry>();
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
            [System.Text.Json.Serialization.JsonPropertyName("total")] public int Total { get; set; }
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
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ApiTransport] RESPONSE_MISSING mode=ECH method={method} host={uri.Host} path={uri.AbsolutePath}");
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
                T result;
                if (!useEch)
                {
                    result = await url.GetAsync().ReceiveJson<T>();
                }
                else
                {
                    var response = await SendEchApiAsync(uri, "GET", allowNotFound: allowNotFound);
                    if (allowNotFound && response.StatusCode == (int)HttpStatusCode.NotFound)
                    {
                        return default(T);
                    }
                    var json = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
                    result = JsonSerializer.Deserialize<T>(json, ReadOnlyApiJsonOptions);
                }
                return result;
            }
            catch (FlurlHttpException exception)
            {
                if (allowNotFound && exception.StatusCode == (int)HttpStatusCode.NotFound)
                {
                    return default(T);
                }
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ApiJson] REQUEST_FAILED mode={mode} host={uri.Host} path={uri.AbsolutePath} type={exception.GetType().Name} status={exception.StatusCode?.ToString() ?? "unknown"}");
                throw;
            }
            catch (Exception exception)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.ApiJson] REQUEST_FAILED mode={mode} host={uri.Host} path={uri.AbsolutePath} type={exception.GetType().Name}");
                throw;
            }
        }

        /// <summary>
        /// 当前登录用户信息
        /// </summary>
        /// <returns></returns>
        public async Task<User> User()
        {
            return await User(_bgmOAuth.MyToken.UserId);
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

            var url = $"{HOST}/user/{_bgmOAuth.MyToken.UserId}/collections/{subjectType.GetValue()}"
                .SetQueryParams(new
                {
                    app_id = _bgmOAuth.ClientId,
                    max_results = 5
                }).ToString();
            var result = (await GetReadOnlyJsonAsync<List<CollectionE>>(url))?.FirstOrDefault()
                ?? new CollectionE { Type = (int)subjectType, Name = subjectType.GetDesc(), Collects = new List<Collection>() };
            result.Collects ??= new List<Collection>();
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
            return _bgmCache.UpdateCollections(subjectType, result);
        }

        public async Task<Collection> Collections(SubjectType subjectType, CollectionStatusType status, int offset, int limit)
        {
            var user = await User();
            if (string.IsNullOrWhiteSpace(user?.UserName))
            {
                throw new InvalidOperationException("Unable to resolve the current Bangumi username.");
            }
            return await FetchCollectionsPageAsync(user.UserName, subjectType, status, offset, limit);
        }

        public Task<Collection> Collections(string username, SubjectType subjectType, CollectionStatusType status, int offset, int limit)
        {
            if (string.IsNullOrWhiteSpace(username))
                throw new ArgumentException("A Bangumi username is required.", nameof(username));
            return FetchCollectionsPageAsync(username, subjectType, status, offset, limit);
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
                    $"[{logPrefix}] AUTHENTICATED_JSON_FAILED host={uri.Host} path={uri.AbsolutePath} type={ex.GetType().Name}");
                throw;
            }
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
        public async Task<SubjectLarge> Subject(string subjectId)
        {
            var url = $"{HOST}/v0/subjects/{Uri.EscapeDataString(subjectId)}";
            var dto = await GetReadOnlyJsonAsync<V0Subject>(url);
            if (dto == null) return null;

            var relatedPersonsTask = GetReadOnlyJsonAsync<List<V0RelatedPerson>>(
                $"{HOST}/v0/subjects/{Uri.EscapeDataString(subjectId)}/persons");
            var relatedCharactersTask = GetReadOnlyJsonAsync<List<V0RelatedCharacter>>(
                $"{HOST}/v0/subjects/{Uri.EscapeDataString(subjectId)}/characters");
            var episodesTask = GetAllEpisodesAsync(subjectId);
            var relatedBlogsTask = GetRelatedBlogsAsync(subjectId);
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
            var detail = await GetReadOnlyJsonAsync<MonoDetail>(MonoApiPath(id, isCharacter));
            if (detail != null) detail.Images?.ConvertImageHttpToHttps();
            return detail;
        }

        public async Task<List<MonoRelatedSubject>> MonoSubjects(int id, bool isCharacter)
        {
            var items = await GetReadOnlyJsonAsync<List<MonoRelatedSubject>>(MonoApiPath(id, isCharacter) + "/subjects");
            foreach (var item in items ?? new List<MonoRelatedSubject>())
                if (item.Image != null && item.Image.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                    item.Image = "https://" + item.Image.Substring(7);
            return items ?? new List<MonoRelatedSubject>();
        }

        public async Task<List<MonoRelatedPerson>> MonoPeople(int id, bool isCharacter)
        {
            var items = await GetReadOnlyJsonAsync<List<MonoRelatedPerson>>(MonoApiPath(id, isCharacter) + (isCharacter ? "/persons" : "/characters"));
            foreach (var item in items ?? new List<MonoRelatedPerson>()) item.Images?.ConvertImageHttpToHttps();
            return items ?? new List<MonoRelatedPerson>();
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

        private async Task<List<Blog>> GetRelatedBlogsAsync(string subjectId)
        {
            var uri = new Uri($"{HOST}/subject/{Uri.EscapeDataString(subjectId)}?responseGroup=large");
            List<Blog> blogs = null;
            try
            {
                // The legacy large subject response still exposes the website's related blog comments.
                // An authenticated API request applies the account's Bangumi R18 permission.
                // Anonymous reads retain the public endpoint behavior for ordinary subjects.
                var legacySubject = _bgmOAuth.IsLogin
                    ? await GetAuthenticatedApiJsonAsync<SubjectLarge>(uri, "Subject.RelatedBlogs")
                    : await GetPublicJsonAsync<SubjectLarge>(uri, "Subject.RelatedBlogs");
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
                    blogs = UserBlogsHtmlParser.ParseSubjectReviews(html);
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.RelatedBlogs] REVIEWS_FALLBACK subjectId={subjectId} count={blogs.Count}");
                }
                catch (Exception fallbackException)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Subject.RelatedBlogs] REVIEWS_FALLBACK_FAILED subjectId={subjectId} type={fallbackException.GetType().Name}");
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
                return null;
            }
        }

        private async Task<List<Episode>> GetAllEpisodesAsync(string subjectId)
        {
            const int pageSize = 200;
            var episodes = new List<Episode>();
            int offset = 0;
            while (true)
            {
                var url = $"{HOST}/v0/episodes".SetQueryParams(new
                {
                    subject_id = subjectId,
                    limit = pageSize,
                    offset
                }).ToString();
                var page = await GetReadOnlyJsonAsync<V0Paged<Episode>>(url);
                var items = page?.Data ?? new List<Episode>();
                episodes.AddRange(items);
                if (items.Count < pageSize || offset + items.Count >= (page?.Total ?? 0)) break;
                offset += items.Count;
            }

            foreach (var episode in episodes)
            {
                episode.Name = System.Net.WebUtility.HtmlDecode(episode.Name);
                episode.NameCn = System.Net.WebUtility.HtmlDecode(episode.NameCn);
                // The v0 episode endpoint omits the legacy API's dynamic status.
                // Reconstruct it from the air date for progress sorting and display.
                if (string.IsNullOrWhiteSpace(episode.Status))
                {
                    if (DateTime.TryParse(episode.AirDate, out var airDate))
                    {
                        var date = airDate.Date;
                        episode.Status = date > DateTime.Today ? "NA"
                            : date == DateTime.Today ? "Today" : "Air";
                    }
                    else
                    {
                        episode.Status = "NA";
                    }
                }
            }
            return episodes.OrderBy(episode => episode.Type).ThenBy(episode => episode.Sort).ToList();
        }

        public async Task<UserPrivacy> GetPrivacyAsync()
        {
            if (!_bgmOAuth.IsLogin) throw new InvalidOperationException("请先登录 Bangumi 账号。");
            var url = $"{PRIVATE_API_HOST}/p1/privacy";
            if (UseEchForApi)
            {
                var response = await SendEchApiAsync(new Uri(url), "GET");
                return JsonSerializer.Deserialize<UserPrivacy>(Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>()), ReadOnlyApiJsonOptions);
            }
            return await url.WithHeader("User-Agent", "Bangumi UWP")
                .WithHeader("Authorization", $"Bearer {_bgmOAuth.MyToken.Token}")
                .GetAsync().ReceiveJson<UserPrivacy>();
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
            return await url.WithHeader("User-Agent", "Bangumi UWP")
                .WithHeader("Authorization", $"Bearer {_bgmOAuth.MyToken.Token}")
                .PatchJsonAsync(request).ReceiveJson<UserPrivacy>();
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
        public async Task<CollectionStatusE> Status(string subjectId)
        {
            if (!_bgmOAuth.IsLogin || _bgmOAuth.MyToken == null)
            {
                return _bgmCache.UpdateStatus(subjectId, (CollectionStatusE)null);
            }
            var user = await User();
            if (string.IsNullOrWhiteSpace(user?.UserName))
            {
                throw new InvalidOperationException("Unable to resolve the current Bangumi username for collection lookup.");
            }
            var url = $"{HOST}/v0/users/{Uri.EscapeDataString(user.UserName)}/collections/{Uri.EscapeDataString(subjectId)}";
            var item = await GetReadOnlyJsonAsync<UserSubjectCollection>(url, allowNotFound: true);
            CollectionStatusE result = item == null ? null : new CollectionStatusE
            {
                Status = new CollectionStatus
                {
                    Id = (CollectionStatusType)item.Type,
                    Type = ((CollectionStatusType)item.Type).GetValue(),
                    Name = ((CollectionStatusType)item.Type).GetDesc((SubjectType)item.SubjectType)
                },
                Rating = item.Rating,
                Comment = item.Comment,
                Tags = item.Tags ?? new List<string>(),
                EpStatus = item.EpStatus,
                VolStatus = item.VolStatus,
                LastTouch = DateTimeOffset.TryParse(item.UpdatedAt, out var updatedAt)
                    ? updatedAt.ToUnixTimeMilliseconds()
                    : 0,
                Private = item.Private ? 1 : 0
            };
            return _bgmCache.UpdateStatus(subjectId, result);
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
            Dictionary<string, CollectionStatus> status = new Dictionary<string, CollectionStatus>();
            for (int i = 0; i < subjectIds.Count(); i += 20)
            {
                var url = $"{HOST}/user/{_bgmOAuth.MyToken.UserId}/collection"
                    .SetQueryParams(new
                    {
                        ids = string.Join(",", subjectIds.Skip(i).Take(20))
                    }).ToString();
                var result = await GetReadOnlyJsonAsync<Dictionary<string, CollectionStatus>>(url);
                if (result == null)
                {
                    break;
                }
                foreach (var item in result)
                {
                    status.Add(item.Key, item.Value);
                    _bgmCache.UpdateStatus(item.Key, item.Value);
                }
            }
            return status;
        }

        /// <summary>
        /// 获取用户指定条目收视进度。
        /// </summary>
        /// <param name="subject_id"></param>
        /// <returns></returns>
        public async Task<Progress> Progress(string subject_id)
        {
            if (!_bgmOAuth.IsLogin || _bgmOAuth.MyToken == null)
            {
                return _bgmCache.UpdateProgress(subject_id, new Progress
                {
                    SubjectId = int.TryParse(subject_id, out var anonymousSubjectId) ? anonymousSubjectId : 0,
                    Eps = new List<EpStatusE>()
                });
            }
            var subjectId = Uri.EscapeDataString(subject_id);
            const int limit = 100;
            var offset = 0;
            var result = new Progress
            {
                SubjectId = int.TryParse(subject_id, out var parsedSubjectId) ? parsedSubjectId : 0,
                Eps = new List<EpStatusE>()
            };

            while (true)
            {
                var url = $"{HOST}/v0/users/-/collections/{subjectId}/episodes"
                    .SetQueryParams(new { limit, offset }).ToString();
                var page = await GetReadOnlyJsonAsync<PagedUserEpisodeCollection>(url, allowNotFound: true);
                var records = page?.Data ?? new List<UserEpisodeCollection>();
                foreach (var record in records)
                {
                    if (record?.Episode == null || record.Episode.Id <= 0 ||
                        (record.Type != (int)EpStatusType.watched &&
                         record.Type != (int)EpStatusType.queue &&
                         record.Type != (int)EpStatusType.drop))
                    {
                        continue;
                    }

                    var status = (EpStatusType)record.Type;
                    result.Eps.Add(new EpStatusE
                    {
                        Id = record.Episode.Id,
                        Status = new EpStatus
                        {
                            Id = status,
                            CnName = status.GetCnName(),
                            CssName = status.GetCssName(),
                            UrlName = status.GetUrlName()
                        }
                    });
                }

                if (records.Count == 0 || offset + records.Count >= (page?.Total ?? records.Count)) break;
                offset += records.Count;
            }
            return _bgmCache.UpdateProgress(subject_id, result);
        }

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

            // Read the existing values before a partial update so that quick actions do not erase them.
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
            return _bgmCache.UpdateStatus(subjectId, new CollectionStatusE
            {
                Status = new CollectionStatus { Id = collectionStatusEnum, Type = collectionStatusEnum.GetValue(), Name = collectionStatusEnum.GetDesc(subjectType) },
                Rating = rate, Comment = effectiveComment, Tags = effectiveTags,
                EpStatus = previous?.EpStatus ?? 0, VolStatus = previous?.VolStatus ?? 0,
                LastTouch = previous?.LastTouch ?? 0, Private = effectivePrivacy == "1" ? 1 : 0, User = previous?.User
            });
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
            var url = $"{HOST}/ep/{ep}/status/{status}";
            string result;
            if (UseEchForApi)
            {
                var response = await SendEchApiAsync(new Uri(url), "GET");
                result = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
            }
            else
            {
                result = await url.GetAsync().ReceiveString();
            }
            bool success = result.Contains("\"error\":\"OK\"");
            if (success)
            {
                _bgmCache.UpdateProgress(int.Parse(ep), status);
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
                result = await url
                    .PostUrlEncodedAsync(new
                    {
                        ep_id
                    })
                    .ReceiveString();
            }
            bool success = result.Contains("\"error\":\"OK\"");
            if (success)
            {
                foreach (var item in ep_id.Split(','))
                {
                    _bgmCache.UpdateProgress(int.Parse(item), EpStatusType.watched);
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
                result = await url
                    .PostUrlEncodedAsync(new
                    {
                        subject_id = subjectId,
                        watched_eps,
                        watched_vols
                    })
                    .ReceiveString();
            }
            bool success = result.Contains("\"error\":\"Accepted\"");
            if (success)
            {
                _bgmCache.UpdateBookProgress(subjectId, watched_eps, watched_vols);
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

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
                System.Diagnostics.Debug.WriteLine($"[Bangumi.ApiTransport] RESPONSE_MISSING mode=ECH method={method} host={uri.Host} path={uri.AbsolutePath}");
                throw new InvalidOperationException("The selected API transport returned no response.");
            }
            System.Diagnostics.Debug.WriteLine($"[Bangumi.ApiTransport] RESPONSE mode=ECH method={method} host={uri.Host} path={uri.AbsolutePath} status={response.StatusCode} bodyBytes={response.Body?.Length ?? 0}");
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
            System.Diagnostics.Debug.WriteLine($"[Bangumi.ApiJson] REQUEST_START mode={mode} host={uri.Host} path={uri.AbsolutePath}");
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
                        System.Diagnostics.Debug.WriteLine($"[Bangumi.ApiJson] REQUEST_NOT_FOUND mode={mode} host={uri.Host} path={uri.AbsolutePath}");
                        return default(T);
                    }
                    var json = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
                    result = JsonSerializer.Deserialize<T>(json, ReadOnlyApiJsonOptions);
                }
                System.Diagnostics.Debug.WriteLine($"[Bangumi.ApiJson] REQUEST_SUCCESS mode={mode} host={uri.Host} path={uri.AbsolutePath} resolved={!ReferenceEquals(result, null)}");
                return result;
            }
            catch (FlurlHttpException exception)
            {
                if (allowNotFound && exception.StatusCode == (int)HttpStatusCode.NotFound)
                {
                    System.Diagnostics.Debug.WriteLine($"[Bangumi.ApiJson] REQUEST_NOT_FOUND mode={mode} host={uri.Host} path={uri.AbsolutePath}");
                    return default(T);
                }
                System.Diagnostics.Debug.WriteLine($"[Bangumi.ApiJson] REQUEST_FAILED mode={mode} host={uri.Host} path={uri.AbsolutePath} type={exception.GetType().Name} status={exception.StatusCode?.ToString() ?? "unknown"}");
                throw;
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine($"[Bangumi.ApiJson] REQUEST_FAILED mode={mode} host={uri.Host} path={uri.AbsolutePath} type={exception.GetType().Name}");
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

        public async Task<UserProfileHtml> UserProfile(string username)
        {
            if (string.IsNullOrWhiteSpace(username))
            {
                throw new ArgumentException("A Bangumi username is required.", nameof(username));
            }

            var uri = new Uri($"https://bgm.tv/user/{Uri.EscapeDataString(username)}");
            Bangumi.Api.Common.DebugOutput.WriteLine("[TimeMachine.Profile] HTML_REQUEST_START host=bgm.tv");
            var html = await GetPublicHtmlAsync(uri, "TimeMachine.Profile");

            var profile = UserProfileHtmlParser.Parse(html);
            Bangumi.Api.Common.DebugOutput.WriteLine(
                $"[TimeMachine.Profile] HTML_PARSE_SUCCESS introChars={profile.Introduction.Length} statsTypes={profile.Statistics.Count}");
            return profile;
        }

        public async Task<List<UserFriend>> UserFriends(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                throw new ArgumentException("A Bangumi user identifier is required.", nameof(userId));

            var uri = new Uri($"https://bgm.tv/user/{Uri.EscapeDataString(userId)}/friends");
            Bangumi.Api.Common.DebugOutput.WriteLine("[Friends] HTML_REQUEST_START host=bgm.tv");
            var html = await GetPublicHtmlAsync(uri, "Friends");
            var friends = UserFriendsHtmlParser.Parse(html, out var diagnostics);
#if DEBUG && !BANGUMI_DEBUG_OUTPUT
            System.Diagnostics.Debug.WriteLine(
                $"[Friends] HTML_PARSE_SUCCESS rows={diagnostics.RowCount} friends={diagnostics.FriendCount} avatarTags={diagnostics.AvatarTagCount} styleAttrs={diagnostics.StyleAttributeCount} cssUrls={diagnostics.CssUrlCount} validAvatarUrls={diagnostics.ValidAvatarUrlCount} missingOrInvalidAvatarUrls={diagnostics.MissingOrInvalidAvatarUrlCount}");
#endif
            Bangumi.Api.Common.DebugOutput.WriteLine(
                $"[Friends] HTML_PARSE_SUCCESS rows={diagnostics.RowCount} friends={diagnostics.FriendCount} avatarTags={diagnostics.AvatarTagCount} styleAttrs={diagnostics.StyleAttributeCount} cssUrls={diagnostics.CssUrlCount} validAvatarUrls={diagnostics.ValidAvatarUrlCount} missingOrInvalidAvatarUrls={diagnostics.MissingOrInvalidAvatarUrlCount}");
            return friends;
        }

        private async Task<string> GetPublicHtmlAsync(Uri uri, string logPrefix)
        {
            try
            {
                string html;
                if (_publicPageTransportOverride != null)
                {
                    // Public HTML requests intentionally carry no OAuth token or Cookie.
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["User-Agent"] = "Bangumi UWP",
                        ["Accept"] = "text/html"
                    };
                    var response = await _publicPageTransportOverride(uri, "GET", headers, null);
                    if (response == null || response.StatusCode < 200 || response.StatusCode > 299)
                    {
                        var statusCode = response?.StatusCode ?? 0;
                        Bangumi.Api.Common.DebugOutput.WriteLine($"[{logPrefix}] HTML_REQUEST_FAILED status={statusCode}");
                        throw new HttpRequestException($"Bangumi public page request failed with HTTP {statusCode}.");
                    }
                    html = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
                }
                else
                {
                    throw new InvalidOperationException("A selected transport is required for public Bangumi HTML requests.");
                }

                Bangumi.Api.Common.DebugOutput.WriteLine($"[{logPrefix}] HTML_REQUEST_SUCCESS");
                return html;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[{logPrefix}] HTML_REQUEST_EXCEPTION type={ex.GetType().Name}");
                throw;
            }
        }

        private async Task<T> GetPublicJsonAsync<T>(Uri uri, string logPrefix)
        {
            if (_publicPageTransportOverride == null)
                throw new InvalidOperationException("A selected transport is required for public Bangumi API requests.");

            try
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[{logPrefix}] REQUEST_START host={uri.Host}");
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["User-Agent"] = "Bangumi UWP",
                    ["Accept"] = "application/json"
                };
                var response = await _publicPageTransportOverride(uri, "GET", headers, null);
                if (response == null || response.StatusCode < 200 || response.StatusCode > 299)
                {
                    var statusCode = response?.StatusCode ?? 0;
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[{logPrefix}] REQUEST_FAILED status={statusCode}");
                    throw new HttpRequestException($"Bangumi public API request failed with HTTP {statusCode}.");
                }

                var json = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
                var result = JsonSerializer.Deserialize<T>(json, ReadOnlyApiJsonOptions);
                Bangumi.Api.Common.DebugOutput.WriteLine($"[{logPrefix}] REQUEST_SUCCESS resolved={result != null}");
                return result;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[{logPrefix}] REQUEST_EXCEPTION type={ex.GetType().Name}");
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
            await Task.WhenAll(relatedPersonsTask, relatedCharactersTask, episodesTask);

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
                Staff = relatedPersons.Count == 0 ? null : relatedPersons.Select(person => new Person
                {
                    Id = person.Id,
                    Name = person.Name,
                    Images = person.Images,
                    RoleName = person.Relation,
                    Jobs = person.Career ?? new List<string>()
                }).ToList(),
                Characters = relatedCharacters.Count == 0 ? null : relatedCharacters.Select(character => new Character
                {
                    Id = character.Id,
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
            Bangumi.Api.Common.DebugOutput.WriteLine(
                $"[Collection.Tags] REQUEST_START mode={(UseEchForApi ? "ECH" : "System")} host={uri.Host}");
            try
            {
                var subject = await GetReadOnlyJsonAsync<V0Subject>(uri.ToString());
                var tags = subject?.Tags ?? new List<SubjectTag>();
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Collection.Tags] REQUEST_SUCCESS count={tags.Count}");
                return tags;
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Collection.Tags] REQUEST_FAILED type={ex.GetType().Name}");
                throw;
            }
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

            Bangumi.Api.Common.DebugOutput.WriteLine(
                $"[Collection.MyTags] REQUEST_START mode={(UseEchForApi ? "ECH" : "System")} subjectType={(int)subjectType}");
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
                    Bangumi.Api.Common.DebugOutput.WriteLine($"[Collection.MyTags] HTML_REQUEST_FAILED status={status}");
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
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Collection.MyTags] HTML_PARSE_SUCCESS subjectType={(int)subjectType} tags={tags.Count}");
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
            string comment = "", string rating = "", string privacy = "0", string tags = null)
        {
            CollectionStatusE result;
            var url = $"{HOST}/collection/{subjectId}/update";
            var formFields = new Dictionary<string, string>
            {
                ["status"] = collectionStatusEnum.GetValue(),
                ["comment"] = comment,
                ["rating"] = rating,
                ["privacy"] = privacy
            };
            if (tags != null)
            {
                formFields["tags"] = tags;
            }

            if (UseEchForApi)
            {
                var body = await EncodeFormAsync(formFields);
                var response = await SendEchApiAsync(new Uri(url), "POST",
                    new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" }, body);
                result = JsonSerializer.Deserialize<CollectionStatusE>(Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>()), ReadOnlyApiJsonOptions);
            }
            else
            {
                result = await url
                    .PostUrlEncodedAsync(formFields)
                    .ReceiveJson<CollectionStatusE>();
            }
            var updatedStatus = _bgmCache.UpdateStatus(subjectId, result);
            if (tags != null)
            {
                Interlocked.Increment(ref _userTagsCacheVersion);
                _userTagsCache.Clear();
            }
            return updatedStatus;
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
    }
}

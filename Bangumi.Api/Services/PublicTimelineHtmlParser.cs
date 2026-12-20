using Bangumi.Api.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bangumi.Api.Services
{
    internal static class PublicTimelineHtmlParser
    {
        private static readonly Regex TimelineRowStart = new Regex(
            @"<li\b(?=[^>]*\bid\s*=\s*['""]tml_)[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex HtmlToken = new Regex(@"<!--[\s\S]*?-->|<[^>]+>|[^<]+", RegexOptions.Compiled);
        private static readonly Regex TagName = new Regex(@"^</?\s*(?<name>[a-z0-9]+)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly HashSet<string> VoidTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"
        };

        private sealed class DirectParts
        {
            public List<string> Text { get; } = new List<string>();
            public List<string> Anchors { get; } = new List<string>();
        }

        private sealed class TimelineLikesParseResult
        {
            public Dictionary<string, List<PublicTimelineReaction>> ByLookupId { get; } =
                new Dictionary<string, List<PublicTimelineReaction>>(StringComparer.Ordinal);
            public bool MarkerFound { get; set; }
            public bool PayloadFound { get; set; }
            public int PayloadChars { get; set; }
            public bool JsonParsed { get; set; }
            public string ParseFailure { get; set; } = string.Empty;
            public int CandidateRecords { get; set; }
            public int SupportedValues { get; set; }
            public int RecordsWithMainId { get; set; }
            public int AcceptedReactions { get; set; }
        }

        public static List<PublicTimelineEntry> Parse(string html, int page, bool isSelfTimeline, out string reactionDiagnostics)
        {
            html = html ?? string.Empty;
            var likesParse = ParseTimelineLikes(html);
            var timeline = ExtractElementById(html, "div", "timeline");
            if (string.IsNullOrEmpty(timeline))
            {
                reactionDiagnostics = BuildReactionDiagnostics(likesParse, 0, 0);
                return new List<PublicTimelineEntry>();
            }

            var entries = new List<PublicTimelineEntry>();
            var rowsWithLikeGrid = 0;
            var rowsMatchedToReactions = 0;
            var dateHeaders = Regex.Matches(timeline, @"<h4\b[^>]*>[\s\S]*?</h4\s*>", RegexOptions.IgnoreCase);
            var searchFrom = 0;
            var previousDate = string.Empty;
            foreach (Match match in TimelineRowStart.Matches(timeline))
            {
                if (match.Index < searchFrom) continue;
                var row = ExtractElementAt(timeline, match.Index, "li");
                if (string.IsNullOrEmpty(row)) continue;
                searchFrom = match.Index + row.Length;

                var rowId = GetAttribute(match.Value, "id");
                if (string.IsNullOrWhiteSpace(rowId)) continue;
                rowId = Regex.Replace(rowId, "^tml_", string.Empty, RegexOptions.IgnoreCase);

                var info = ExtractElementByClass(row, "info") ??
                           ExtractElementByClass(row, "info_full") ?? string.Empty;
                var infoMarkup = GetInnerMarkup(info);
                var infoText = StripMarkup(infoMarkup);
                var parts = GetDirectParts(infoMarkup);
                var infoAnchors = GetAnchorElements(infoMarkup);
                var userLinks = infoAnchors.Where(anchor =>
                    HasClass(anchor, "l") && !HasClass(anchor, "rr")).ToList();
                var userLinkIndex = userLinks.FindIndex(anchor => (GetAttribute(anchor, "href") ?? string.Empty).Contains("/group/"));
                var authorUserLink = userLinkIndex == 0 && userLinks.Count > 1 ? userLinks[1] : userLinks.FirstOrDefault();
                var userLink = isSelfTimeline ? null : authorUserLink;
                var userName = StripMarkup(GetInnerMarkup(userLink));
                var userUrl = GetAttribute(userLink, "href");
                var authorUserId = GetBangumiUserIdFromUrl(GetAttribute(authorUserLink, "href"));
                var action = parts.Text.Count > 0 ? parts.Text[0] : string.Empty;
                var supplemental = parts.Text.Count > 1 ? parts.Text[1] : string.Empty;
                if (supplemental == "、")
                    supplemental = parts.Text.LastOrDefault(text => text != "、") ?? string.Empty;

                var isFriendAddition = IsFriendAdditionActivity(action, supplemental) ||
                    IsFriendAdditionActivity(infoText, string.Empty);
                var authorIdForFriendDetection = authorUserId;
                if (isSelfTimeline && isFriendAddition)
                {
                    // Personal timelines hide the activity author. If the row contains only
                    // one distinct user link, it is the friend being added, not the author.
                    var linkedUserIds = infoAnchors
                        .Select(anchor => GetBangumiUserIdFromUrl(GetAttribute(anchor, "href")))
                        .Where(userId => !string.IsNullOrWhiteSpace(userId))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (linkedUserIds.Count == 1) authorIdForFriendDetection = string.Empty;
                }

                var friendUserLink = isFriendAddition
                    ? FindFriendUserLink(infoMarkup, infoAnchors, authorIdForFriendDetection)
                    : null;
                var friendLinkMatchedSentence = friendUserLink != null &&
                    IsFriendTargetAnchorPosition(infoMarkup, friendUserLink);
                var friendUserInnerMarkup = GetInnerMarkup(friendUserLink);
                var friendUserName = StripTimelineContent(friendUserInnerMarkup);
                var friendUserNameSource = "anchor";
                if (string.IsNullOrWhiteSpace(friendUserName))
                {
                    friendUserName = ExtractFriendUserNameFromInfoText(infoText);
                    friendUserNameSource = string.IsNullOrWhiteSpace(friendUserName) ? "empty" : "info_text";
                }
                var friendUserUrl = NormalizeSiteUrl(GetAttribute(friendUserLink, "href"));
                var friendUserId = GetBangumiUserIdFromUrl(friendUserUrl);
                if (string.IsNullOrWhiteSpace(friendUserId)) friendUserUrl = string.Empty;
#if BANGUMI_DEBUG_OUTPUT
                if (infoText.IndexOf("好友", StringComparison.Ordinal) >= 0 ||
                    action.IndexOf("好友", StringComparison.Ordinal) >= 0 ||
                    supplemental.IndexOf("好友", StringComparison.Ordinal) >= 0)
                {
                    var friendImageAlts = Regex.Matches(friendUserInnerMarkup, @"<img\b[^>]*>", RegexOptions.IgnoreCase)
                        .Cast<Match>()
                        .Select(image => GetAttribute(image.Value, "alt"))
                        .Where(alt => !string.IsNullOrWhiteSpace(alt))
                        .Take(4);
                    var friendInnerTags = Regex.Matches(friendUserInnerMarkup, @"</?\s*(?<tag>[a-z0-9]+)\b", RegexOptions.IgnoreCase)
                        .Cast<Match>()
                        .Select(tag => tag.Groups["tag"].Value.ToLowerInvariant())
                        .Distinct()
                        .Take(8);
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Timeline.FriendParse] page={page} personal={isSelfTimeline} row={rowId} direct_anchors={parts.Anchors.Count} info_anchors={infoAnchors.Count} user_anchors={userLinks.Count} author_id_present={!string.IsNullOrWhiteSpace(authorUserId)} friend_action={isFriendAddition} target_found={friendUserLink != null} target_in_sentence={friendLinkMatchedSentence} target_id_present={!string.IsNullOrWhiteSpace(friendUserId)} url_valid={!string.IsNullOrWhiteSpace(friendUserUrl)} inner_chars={friendUserInnerMarkup.Length} plain_chars={StripMarkup(friendUserInnerMarkup).Length} name_chars={friendUserName.Length} name_source={friendUserNameSource} inner_tags={string.Join(",", friendInnerTags)} image_alts={string.Join("|", friendImageAlts)}");
                }
#endif

                var itemNames = new List<string>();
                foreach (var anchor in parts.Anchors)
                {
                    var href = GetAttribute(anchor, "href");
                    var text = StripMarkup(GetInnerMarkup(anchor));
                    if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(href)) continue;
                    var subjectIdLabel = Regex.Match(href, @"/subject/(?<id>\d+)", RegexOptions.IgnoreCase);
                    if (subjectIdLabel.Success && IsSubjectIdOnlyName(text, subjectIdLabel.Groups["id"].Value)) continue;
                    if (string.Equals(anchor, authorUserLink, StringComparison.Ordinal)) continue;
                    if (!string.IsNullOrWhiteSpace(friendUserId) &&
                        string.Equals(GetBangumiUserIdFromUrl(href), friendUserId, StringComparison.OrdinalIgnoreCase)) continue;
                    itemNames.Add(text);
                }

                var subjects = new List<PublicTimelineSubject>();
                var subjectIds = new HashSet<string>(StringComparer.Ordinal);
                // Own-timeline rows can place subject links outside .info/.info_full,
                // unlike the public and friends feeds. Search the complete row so
                // single and multi-subject actions use the same link extraction.
                foreach (Match anchorMatch in Regex.Matches(row, @"<a\b[^>]*>", RegexOptions.IgnoreCase))
                {
                    var anchor = ExtractElementAt(row, anchorMatch.Index, "a");
                    if (string.IsNullOrWhiteSpace(anchor)) continue;
                    AddTimelineSubject(subjects, subjectIds, GetAttribute(anchor, "href"), StripMarkup(GetInnerMarkup(anchor)));
                }

                var targets = new List<PublicTimelineTarget>();
                var targetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var targetMarkup = row;
                foreach (var excludedClass in new[] { "comment", "status", "tml_comment", "likes_grid", "like_dropdown", "date", "avatar" })
                {
                    var excluded = ExtractElementByClass(targetMarkup, excludedClass);
                    if (!string.IsNullOrEmpty(excluded)) targetMarkup = targetMarkup.Replace(excluded, string.Empty);
                }
                foreach (Match anchorMatch in Regex.Matches(targetMarkup, @"<a\b[^>]*>", RegexOptions.IgnoreCase))
                {
                    var anchor = ExtractElementAt(targetMarkup, anchorMatch.Index, "a");
                    if (string.IsNullOrWhiteSpace(anchor)) continue;
                    AddTimelineTarget(targets, targetKeys, GetAttribute(anchor, "href"), StripMarkup(GetInnerMarkup(anchor)));
                }

                var card = ExtractElementByClass(info, "card") ?? string.Empty;
                var cardTitle = ExtractElementByClass(card, "title") ?? card;
                var cardTitleLink = Regex.Match(cardTitle,
                    @"<a\b[^>]*>[\s\S]*?</a\s*>", RegexOptions.IgnoreCase);
                var episodeText = itemNames.FirstOrDefault(name =>
                    Regex.IsMatch(name ?? string.Empty, @"^\s*ep\.\s*\d+", RegexOptions.IgnoreCase)) ?? string.Empty;
                var hasEpisodeReference = !string.IsNullOrWhiteSpace(episodeText);
                var subjectText = hasEpisodeReference
                    ? StripMarkup(GetInnerMarkup(cardTitleLink.Success ? cardTitleLink.Value : string.Empty))
                    : string.Empty;
                var subjectUrl = hasEpisodeReference && cardTitleLink.Success ? GetAttribute(cardTitleLink.Value, "href") : string.Empty;
                if (!string.IsNullOrWhiteSpace(subjectUrl))
                {
                    AddTimelineSubject(subjects, subjectIds, subjectUrl, subjectText);
                }
                var cardSubjectMatch = Regex.Match(subjectUrl ?? string.Empty, @"/subject/(?<id>\d+)", RegexOptions.IgnoreCase);
                if (!cardSubjectMatch.Success && subjects.Count > 0)
                {
                    var primarySubject = subjects[0];
                    subjectText = primarySubject.Name;
                    subjectUrl = primarySubject.Url;
                }
                var subjectIdMatch = Regex.Match(subjectUrl ?? string.Empty, @"/subject/(?<id>\d+)", RegexOptions.IgnoreCase);
                var hasTimelineId = long.TryParse(rowId, out var timelineNumericId) && timelineNumericId > 0;
                var likeGrid = ExtractElementByClass(row, "likes_grid") ?? string.Empty;
                if (!string.IsNullOrEmpty(likeGrid)) rowsWithLikeGrid++;
                var likeDropdown = ExtractElementByClass(row, "like_dropdown") ?? string.Empty;
                var gridId = GetAttribute(Regex.Match(likeGrid, @"<[^>]+>").Value, "id") ?? string.Empty;
                var likeRelatedId = Regex.Replace(gridId,
                    "^likes_grid_", string.Empty, RegexOptions.IgnoreCase);
                if (string.IsNullOrWhiteSpace(likeRelatedId))
                    likeRelatedId = GetAttribute(Regex.Match(likeDropdown, @"<[^>]+>").Value, "data-like-related-id");
                var dropdownMainId = GetAttribute(Regex.Match(likeDropdown, @"<[^>]+>").Value, "data-like-main-id");
                var likeTypeText = GetAttribute(Regex.Match(likeDropdown, @"<[^>]+>").Value, "data-like-type");
#if BANGUMI_DEBUG_OUTPUT
                var reactionMatchSource = "none";
#endif
                List<PublicTimelineReaction> rowReactions;
                if (!string.IsNullOrWhiteSpace(likeRelatedId) &&
                    likesParse.ByLookupId.TryGetValue(likeRelatedId, out var relatedReactions))
                {
                    rowReactions = relatedReactions;
#if BANGUMI_DEBUG_OUTPUT
                    reactionMatchSource = "related_id";
#endif
                }
                else if (!likesParse.ByLookupId.TryGetValue(rowId, out rowReactions))
                {
                    rowReactions = new List<PublicTimelineReaction>();
                }
#if BANGUMI_DEBUG_OUTPUT
                else reactionMatchSource = "row_id";
#endif
                if (rowReactions.Count > 0) rowsMatchedToReactions++;
                var likeMainId = !string.IsNullOrWhiteSpace(dropdownMainId)
                    ? dropdownMainId
                    : rowReactions.Count > 0 && !string.IsNullOrWhiteSpace(rowReactions[0].MainId)
                    ? rowReactions[0].MainId
                    : rowId;
#if BANGUMI_DEBUG_OUTPUT
                var mainSource = !string.IsNullOrWhiteSpace(dropdownMainId) ? "dropdown" :
                    rowReactions.Count > 0 && !string.IsNullOrWhiteSpace(rowReactions[0].MainId) ? "payload" : "row";
#endif
                foreach (var reaction in rowReactions)
                {
                    if (string.IsNullOrWhiteSpace(reaction.MainId)) reaction.MainId = likeMainId;
                    reaction.RelatedId = likeRelatedId;
                }
                var avatarElement = Regex.Match(row,
                    @"<[^>]*\bclass\s*=\s*['""][^'""]*\bavatarNeue\b[^'""]*['""][^>]*>", RegexOptions.IgnoreCase);
                var avatarStyle = GetAttribute(avatarElement.Value, "style");
                var avatarUrlMatch = Regex.Match(avatarStyle, @"url\(['""]?(?<url>[^)'""]+)", RegexOptions.IgnoreCase);
                var avatarUrl = avatarUrlMatch.Success ? avatarUrlMatch.Groups["url"].Value : string.Empty;
                if (string.IsNullOrEmpty(avatarUrl))
                {
                    var avatarLink = ExtractElementByClass(row, "avatar") ?? string.Empty;
                    avatarUrl = GetFirstImageUrl(avatarLink);
                    if (string.IsNullOrEmpty(avatarUrl))
                    {
                        var avatarImage = Regex.Match(row, @"<img\b[^>]*\bclass\s*=\s*['""][^'""]*\bavatar\b[^'""]*['""][^>]*>", RegexOptions.IgnoreCase);
                        avatarUrl = GetAttribute(avatarImage.Value, "src");
                    }
                }

                var header = dateHeaders.Cast<Match>().LastOrDefault(item => item.Index < match.Index);
                var date = StripMarkup(header?.Value ?? string.Empty);
                var time = StripMarkup(ExtractElementByClass(row, "titleTip") ?? string.Empty);
                var dateMeta = StripMarkup(ExtractElementByClass(row, "date") ?? string.Empty).ToLowerInvariant();
                if (dateMeta.Contains("mobile")) time += " · mobile";
                if (dateMeta.Contains("api")) time += " · api";
                time = time.Replace("小时", "时").Replace("分钟", "分");
                var comment = StripTimelineContent(ExtractElementByClass(row, "comment") ?? string.Empty);
                var rating = ExtractTimelineRating(row);
                var replyContent = StripTimelineContent(ExtractElementByClass(row, "status") ?? string.Empty);
                if (string.Equals(comment, replyContent, StringComparison.Ordinal)) replyContent = string.Empty;
                var replyAnchor = ExtractElementByClass(row, "tml_comment") ?? string.Empty;
                var replyCount = StripMarkup(replyAnchor);
                var replyUrl = NormalizeSiteUrl(GetAttribute(replyAnchor, "href"));
                var canViewReplies = IsBangumiPageUrl(replyUrl) && hasTimelineId;
                var hasSupportedLikeType = string.IsNullOrWhiteSpace(likeTypeText) || likeTypeText == "40" || likeTypeText == "50";
                var likeType = likeTypeText == "50" ? 50 : 40;
                var canLike = hasSupportedLikeType && long.TryParse(likeMainId, out timelineNumericId) && timelineNumericId > 0 &&
                    long.TryParse(likeRelatedId, out var relatedNumericId) && relatedNumericId > 0 &&
                    (!string.IsNullOrEmpty(likeDropdown) || !string.IsNullOrEmpty(likeGrid));
                // A subject link alone does not mean the timeline event supports replies.
                // Only expose the reply action when the page provides its reply endpoint.
                var canReply = canViewReplies;
                foreach (var reaction in rowReactions)
                {
                    reaction.CanInteract = canLike;
                    reaction.LikeType = likeType;
                }

#if BANGUMI_DEBUG_OUTPUT
                if (rowReactions.Count > 0)
                {
                    var relatedSource = !string.IsNullOrWhiteSpace(gridId) ? "grid" :
                        !string.IsNullOrWhiteSpace(likeRelatedId) ? "dropdown" : "missing";
                    var type = string.IsNullOrWhiteSpace(likeTypeText) ? "missing" :
                        int.TryParse(likeTypeText, out var numericType) ? numericType.ToString() : "invalid";
                    var mainValid = long.TryParse(likeMainId, out var parsedMainId) && parsedMainId > 0;
                    var relatedValid = long.TryParse(likeRelatedId, out var parsedRelatedId) && parsedRelatedId > 0;
                    var invalidReactionMain = rowReactions.Count(reaction => !long.TryParse(reaction.MainId, out var id) || id <= 0);
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Timeline.Reaction] ROW page={page} personal={isSelfTimeline} row={(hasTimelineId ? rowId : "invalid")} count={rowReactions.Count} match={reactionMatchSource} type={type} type_supported={hasSupportedLikeType} grid={!string.IsNullOrEmpty(likeGrid)} dropdown={!string.IsNullOrEmpty(likeDropdown)} grid_id_prefix={gridId.StartsWith("likes_grid_", StringComparison.OrdinalIgnoreCase)} main_source={mainSource} main_valid={mainValid} related_source={relatedSource} related_valid={relatedValid} reaction_main_invalid={invalidReactionMain} can_like={canLike}");
                }
#endif

                entries.Add(new PublicTimelineEntry
                {
                    Id = $"{page}|{rowId}",
                    TimelineId = rowId,
                    AuthorUserId = authorUserId,
                    DeleteUrl = NormalizeSiteUrl(GetAttribute(ExtractElementByClass(row, "tml_del"), "href")),
                    LikeMainId = likeMainId,
                    LikeRelatedId = likeRelatedId,
                    LikeType = likeType,
                    Date = date,
                    ShowDateHeader = !string.IsNullOrEmpty(date) && !string.Equals(previousDate, date, StringComparison.Ordinal),
                    UserName = userName,
                    UserUrl = NormalizeSiteUrl(userUrl),
                    FriendUserName = friendUserName,
                    FriendUserUrl = friendUserUrl,
                    AvatarUrl = NormalizeImageUrl(avatarUrl),
                    ActivityText = action,
                    EpisodeText = episodeText,
                    ItemsText = subjects.Count > 0 || targets.Count > 0 ? string.Empty : string.Join("、", itemNames.Distinct()),
                    Subjects = subjects,
                    Targets = targets,
                    SupplementalText = supplemental,
                    SubjectText = subjectText,
                    SubjectUrl = NormalizeSiteUrl(subjectUrl),
                    SubjectId = subjectIdMatch.Success ? subjectIdMatch.Groups["id"].Value : string.Empty,
                    // Episode entries expose the subject's named link in Subjects.
                    // Avoid rendering the legacy text-only subject card as a second style.
                    ShowSubjectCard = false,
                    Rating = rating,
                    Comment = comment,
                    ReplyContent = replyContent,
                    ReplyCount = replyCount,
                    ReplyButtonText = "查看回复 " + replyCount,
                    ReplyUrl = replyUrl,
                    CanReply = canReply,
                    CanViewReplies = canViewReplies,
                    CanLike = canLike,
                    ShowAvatar = !isSelfTimeline,
                    Reactions = rowReactions,
                    TimeText = time
                });
                if (!string.IsNullOrEmpty(date)) previousDate = date;
            }

            reactionDiagnostics = BuildReactionDiagnostics(likesParse, rowsWithLikeGrid, rowsMatchedToReactions);
            return entries;
        }

        private static bool IsFriendAdditionActivity(string action, string supplemental)
        {
            var text = (action ?? string.Empty) + " " + (supplemental ?? string.Empty);
            return text.IndexOf("好友", StringComparison.Ordinal) >= 0 &&
                (text.IndexOf("加为", StringComparison.Ordinal) >= 0 ||
                 text.IndexOf("添加", StringComparison.Ordinal) >= 0 ||
                 text.IndexOf("加入", StringComparison.Ordinal) >= 0 ||
                 text.IndexOf("成为", StringComparison.Ordinal) >= 0);
        }

        private static string FindFriendUserLink(string infoMarkup, IEnumerable<string> anchors, string authorUserId)
        {
            var userLinks = anchors.Where(anchor =>
                    !string.IsNullOrWhiteSpace(GetBangumiUserIdFromUrl(GetAttribute(anchor, "href"))))
                .ToList();
            var linkInActivity = userLinks.FirstOrDefault(anchor => IsFriendTargetAnchorPosition(infoMarkup, anchor));
            if (!string.IsNullOrWhiteSpace(linkInActivity)) return linkInActivity;
            return userLinks.FirstOrDefault(anchor =>
            {
                var userId = GetBangumiUserIdFromUrl(GetAttribute(anchor, "href"));
                return !string.Equals(userId, authorUserId, StringComparison.OrdinalIgnoreCase);
            });
        }

        private static bool IsFriendTargetAnchorPosition(string infoMarkup, string anchor)
        {
            if (string.IsNullOrWhiteSpace(infoMarkup) || string.IsNullOrWhiteSpace(anchor)) return false;
            var anchorIndex = infoMarkup.IndexOf(anchor, StringComparison.Ordinal);
            if (anchorIndex < 0) return false;
            var textBefore = StripMarkup(infoMarkup.Substring(0, anchorIndex));
            var textAfter = StripMarkup(infoMarkup.Substring(anchorIndex + anchor.Length));
            return Regex.IsMatch(textBefore, @"将\s*$") &&
                Regex.IsMatch(textAfter, @"^(?:加为|添加|加入|成为)(?:了)?好友");
        }

        private static string ExtractFriendUserNameFromInfoText(string infoText)
        {
            var match = Regex.Match(infoText ?? string.Empty,
                @"^\s*将\s*(?<name>.+?)\s*(?:加为|添加|加入|成为)(?:了)?好友\s*[。.!！]?\s*$");
            return match.Success ? match.Groups["name"].Value.Trim() : string.Empty;
        }

        private static void AddTimelineTarget(List<PublicTimelineTarget> targets, HashSet<string> keys, string url, string name)
        {
            if (string.IsNullOrWhiteSpace(name) ||
                !Uri.TryCreate(NormalizeSiteUrl(url), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
                !(string.Equals(uri.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(uri.Host, "bangumi.tv", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(uri.Host, "chii.in", StringComparison.OrdinalIgnoreCase))) return;
            var match = Regex.Match(uri.AbsolutePath, @"^/(?<kind>blog|character|person)/(?<id>\d+)/?$", RegexOptions.IgnoreCase);
            if (!match.Success || !int.TryParse(match.Groups["id"].Value, out var id) || id <= 0) return;
            var kind = match.Groups["kind"].Value.ToLowerInvariant();
            if (keys.Add(kind + ":" + id)) targets.Add(new PublicTimelineTarget { Kind = kind, Id = id, Name = name });
        }

        private static void AddTimelineSubject(List<PublicTimelineSubject> subjects, HashSet<string> subjectIds, string url, string name)
        {
            var match = Regex.Match(url ?? string.Empty, @"/subject/(?<id>\d+)", RegexOptions.IgnoreCase);
            if (!match.Success) return;
            var id = match.Groups["id"].Value;
            var existing = subjects.FirstOrDefault(subject => string.Equals(subject.Id, id, StringComparison.Ordinal));
            if (existing != null)
            {
                if (IsSubjectIdOnlyName(existing.Name, id) && !IsSubjectIdOnlyName(name, id))
                    existing.Name = name;
                return;
            }
            if (IsSubjectIdOnlyName(name, id) || !subjectIds.Add(id)) return;
            subjects.Add(new PublicTimelineSubject
            {
                Id = id,
                Name = name,
                Url = NormalizeSiteUrl(url)
            });
        }

        private static bool IsSubjectIdOnlyName(string name, string id)
        {
            return string.IsNullOrWhiteSpace(name) ||
                string.Equals(name.Trim(), id, StringComparison.Ordinal);
        }

        public static TimelineStatusDetail ParseTimelineStatus(string html, Uri uri)
        {
            var header = ExtractElementByClass(html, "statusHeader");
            if (string.IsNullOrWhiteSpace(header))
                throw new InvalidOperationException("无法读取这条吐槽，页面可能已删除或需要登录。");
            var author = Regex.Match(header, @"<h3\b[^>]*>[\s\S]*?<a\b[^>]*>[\s\S]*?</a\s*>", RegexOptions.IgnoreCase);
            var authorLink = Regex.Match(author.Value, @"<a\b[^>]*>[\s\S]*?</a\s*>", RegexOptions.IgnoreCase).Value;
            var authorUrl = NormalizeSiteUrl(GetAttribute(authorLink, "href"));
            if (string.IsNullOrWhiteSpace(GetBangumiUserIdFromUrl(authorUrl)))
            {
                var path = Regex.Match(uri.AbsolutePath, @"^/user/(?<user>[^/]+)/timeline/status/(?<id>[0-9]+)", RegexOptions.IgnoreCase);
                authorUrl = "https://bgm.tv/user/" + path.Groups["user"].Value;
            }
            var statusContent = ExtractElementByClass(html, "statusContent") ?? string.Empty;
            var text = ExtractElementByClass(statusContent, "p", "text") ??
                       ExtractElementByClass(ExtractElementByClass(html, "sub_info") ?? string.Empty, "comment") ?? string.Empty;
            var date = ExtractElementByClass(html, "p", "date") ?? string.Empty;
            var id = Regex.Match(uri.AbsolutePath, @"/status/(?<id>[0-9]+)", RegexOptions.IgnoreCase).Groups["id"].Value;
            var image = Regex.Match(header, @"<img\b[^>]*\bclass\s*=\s*['""][^'""]*\bavatar\b[^'""]*['""][^>]*>", RegexOptions.IgnoreCase);
            if (!image.Success) image = Regex.Match(html, @"<img\b[^>]*\bclass\s*=\s*['""][^'""]*\bavatar\b[^'""]*['""][^>]*>", RegexOptions.IgnoreCase);
            var entry = new PublicTimelineEntry
            {
                TimelineId = id,
                ReplyUrl = uri.GetLeftPart(UriPartial.Path),
                UserName = StripMarkup(GetInnerMarkup(authorLink)),
                UserUrl = authorUrl,
                AvatarUrl = NormalizeImageUrl(GetAttribute(image.Value, "src")),
                Comment = StripTimelineContent(text),
                TimeText = StripMarkup(date),
                CanReply = !string.IsNullOrWhiteSpace(ParseFormHash(html))
            };
            var likeGrid = ExtractElementByClass(statusContent, "likes_grid") ?? string.Empty;
            var dropdown = ExtractElementByClass(statusContent, "like_dropdown") ?? string.Empty;
            var related = Regex.Replace(GetAttribute(Regex.Match(likeGrid, @"<[^>]+>").Value, "id"), "^likes_grid_", string.Empty, RegexOptions.IgnoreCase);
            if (string.IsNullOrWhiteSpace(related)) related = GetAttribute(dropdown, "data-like-related-id");
            var main = GetAttribute(dropdown, "data-like-main-id");
            var typeText = GetAttribute(dropdown, "data-like-type");
            var reactions = ParseTimelineLikes(html);
            if (!string.IsNullOrWhiteSpace(related) && reactions.ByLookupId.TryGetValue(related, out var matched))
                entry.Reactions = matched;
            if (string.IsNullOrWhiteSpace(main) && entry.Reactions.Count > 0) main = entry.Reactions[0].MainId;
            if (string.IsNullOrWhiteSpace(main) && (!string.IsNullOrEmpty(likeGrid) || !string.IsNullOrEmpty(dropdown))) main = id;
            entry.LikeMainId = main;
            entry.LikeRelatedId = related;
            entry.LikeType = typeText == "50" ? 50 : 40;
            entry.CanLike = (string.IsNullOrEmpty(typeText) || typeText == "40" || typeText == "50") &&
                long.TryParse(main, out var mainNumber) && mainNumber > 0 && long.TryParse(related, out var relatedNumber) && relatedNumber > 0 &&
                (!string.IsNullOrEmpty(likeGrid) || !string.IsNullOrEmpty(dropdown));
            foreach (var reaction in entry.Reactions)
            {
                if (string.IsNullOrWhiteSpace(reaction.MainId)) reaction.MainId = main;
                reaction.RelatedId = related;
                reaction.LikeType = entry.LikeType;
                reaction.CanInteract = entry.CanLike;
            }
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Timeline.Status.Reaction] source=status grid={!string.IsNullOrEmpty(likeGrid)} dropdown={!string.IsNullOrEmpty(dropdown)} main_valid={long.TryParse(main, out _)} related_valid={long.TryParse(related, out _)} count={entry.Reactions.Count} can_like={entry.CanLike} {BuildReactionDiagnostics(reactions, 0, 0)}");
            return new TimelineStatusDetail { Entry = entry, Replies = ParseTimelineReplies(html) };
        }

        public static List<PublicTimelineReply> ParseTimelineReplies(string html)
        {
            var result = new List<PublicTimelineReply>();
            foreach (Match match in Regex.Matches(html ?? string.Empty, @"<li\b[^>]*\bclass\s*=\s*['""][^'""]*\breply_item\b[^'""]*['""][^>]*>", RegexOptions.IgnoreCase))
            {
                var row = ExtractElementAt(html, match.Index, "li");
                if (string.IsNullOrWhiteSpace(row)) continue;

                var replyAnchor = ExtractElementByClass(row, "cmt_reply") ?? string.Empty;
                var replyAnchorEnd = row.IndexOf(replyAnchor, StringComparison.Ordinal);
                var nameSearch = replyAnchorEnd >= 0 ? row.Substring(replyAnchorEnd + replyAnchor.Length) : row;
                var nameAnchor = Regex.Match(nameSearch,
                    @"<a\b[^>]*class\s*=\s*['""][^'""]*\bl\b[^'""]*['""][^>]*>[\s\S]*?</a\s*>", RegexOptions.IgnoreCase);
                var userName = StripMarkup(GetInnerMarkup(nameAnchor.Value));
                var userUrl = GetAttribute(nameAnchor.Value, "href");
                var userId = GetBangumiUserIdFromUrl(userUrl);

                var inner = GetInnerMarkup(row);
                var contentStart = Regex.Match(inner, @"-</span\s*>", RegexOptions.IgnoreCase);
                var contentMarkup = contentStart.Success
                    ? inner.Substring(contentStart.Index + contentStart.Length)
                    : inner;
                contentMarkup = Regex.Replace(contentMarkup,
                    @"<a\b[^>]*class\s*=\s*['""][^'""]*\bcmt_reply\b[^'""]*['""][^>]*>[\s\S]*?</a\s*>", " ", RegexOptions.IgnoreCase);
                contentMarkup = Regex.Replace(contentMarkup,
                    @"<a\b[^>]*class\s*=\s*['""][^'""]*\bl\b[^'""]*['""][^>]*>[\s\S]*?</a\s*>", " ", RegexOptions.IgnoreCase);
                var content = StripTimelineContent(contentMarkup);
                if (string.IsNullOrWhiteSpace(content)) continue;
                result.Add(new PublicTimelineReply
                {
                    UserId = userId,
                    UserName = userName,
                    Content = content
                });
            }
            return result;
        }

        private static string GetBangumiUserIdFromUrl(string url)
        {
            var normalized = NormalizeSiteUrl(url);
            if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri) ||
                !string.Equals(uri.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase))
                return string.Empty;
            var match = Regex.Match(uri.AbsolutePath, @"^/user/(?<id>[^/]+)", RegexOptions.IgnoreCase);
            return match.Success ? Uri.UnescapeDataString(match.Groups["id"].Value) : string.Empty;
        }

        private static bool IsBangumiPageUrl(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                string.Equals(uri.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        }

        private static string BuildReactionDiagnostics(
            TimelineLikesParseResult result, int rowsWithLikeGrid, int rowsMatchedToReactions)
        {
            var parseState = !result.MarkerFound ? "no_marker" :
                !result.PayloadFound ? "no_payload" :
                result.JsonParsed ? "ok" : "failed";
            return "marker=" + (result.MarkerFound ? 1 : 0) +
                " payload=" + (result.PayloadFound ? 1 : 0) +
                " payloadChars=" + result.PayloadChars +
                " json=" + parseState +
                (string.IsNullOrEmpty(result.ParseFailure) ? string.Empty : " parseError=" + result.ParseFailure) +
                " candidateRecords=" + result.CandidateRecords +
                " supportedValues=" + result.SupportedValues +
                " recordsWithMainId=" + result.RecordsWithMainId +
                " acceptedReactions=" + result.AcceptedReactions +
                " lookupIdGroups=" + result.ByLookupId.Count +
                " rowsWithLikeGrid=" + rowsWithLikeGrid +
                " rowsMatched=" + rowsMatchedToReactions;
        }

        public static string GetReplySourceSummary(string html)
        {
            html = html ?? string.Empty;
            return "sourceComments=" + CountClassElements(html, "comment") +
                " sourceReplyBodies=" + CountClassElements(html, "status") +
                " sourceReplyItems=" + CountClassElements(html, "reply_item") +
                " sourceReplyLinks=" + CountClassElements(html, "tml_comment");
        }

        public static Dictionary<string, List<PublicTimelineReaction>> ParseReactionsByFloorId(string html)
        {
            var parsed = ParseTimelineLikes(html);
            foreach (var pair in parsed.ByLookupId)
            {
                foreach (var reaction in pair.Value)
                {
                    reaction.RelatedId = pair.Key;
                    reaction.CanInteract = true;
                }
            }
            return parsed.ByLookupId;
        }

        public static string GetReactionParseDiagnostics(string html)
        {
            var parsed = ParseTimelineLikes(html);
            return BuildReactionDiagnostics(parsed, CountClassElements(html, "likes_grid"), 0) +
                " markers=" + Regex.Matches(html ?? string.Empty, @"data_likes_list\s*=\s*", RegexOptions.IgnoreCase).Count;
        }

        private static int CountClassElements(string html, string className)
        {
            var count = 0;
            foreach (Match match in Regex.Matches(html ?? string.Empty, @"<[a-z0-9]+\b[^>]*>", RegexOptions.IgnoreCase))
                if (HasClass(match.Value, className)) count++;
            return count;
        }

        private static TimelineLikesParseResult ParseTimelineLikes(string html)
        {
            var result = new TimelineLikesParseResult();
            var marker = Regex.Match(html ?? string.Empty, @"data_likes_list\s*=\s*", RegexOptions.IgnoreCase);
            result.MarkerFound = marker.Success;
            if (!marker.Success) return result;
            var start = html.IndexOf('{', marker.Index + marker.Length);
            if (start < 0) return result;

            var depth = 0;
            var inString = false;
            var escaped = false;
            var end = -1;
            for (var index = start; index < html.Length; index++)
            {
                var current = html[index];
                if (inString)
                {
                    if (escaped) escaped = false;
                    else if (current == '\\') escaped = true;
                    else if (current == '"') inString = false;
                    continue;
                }
                if (current == '"') inString = true;
                else if (current == '{') depth++;
                else if (current == '}' && --depth == 0)
                {
                    end = index;
                    break;
                }
            }
            if (end < start) return result;

            var raw = html.Substring(start, end - start + 1).Replace("'", "\"");
            result.PayloadFound = true;
            result.PayloadChars = raw.Length;
            raw = Regex.Replace(raw, "([{,]\\s*)([A-Za-z0-9_]+)(\\s*:)", "$1\"$2\"$3");
            raw = Regex.Replace(raw, ",\\s*([}\\]])", "$1");
            try
            {
                using (var document = JsonDocument.Parse(raw))
                {
                    if (document.RootElement.ValueKind != JsonValueKind.Object &&
                        document.RootElement.ValueKind != JsonValueKind.Array)
                    {
                        result.ParseFailure = "unexpected_root";
                        return result;
                    }
                    result.JsonParsed = true;
                    CollectTimelineReactions(document.RootElement, string.Empty, result);
                }
            }
            catch (JsonException exception)
            {
                result.ParseFailure = "JsonException" +
                    (exception.BytePositionInLine.HasValue ? "@" + exception.BytePositionInLine.Value : string.Empty);
            }
            return result;
        }

        private static void CollectTimelineReactions(
            JsonElement element, string fallbackLookupId, TimelineLikesParseResult result)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in element.EnumerateArray())
                    CollectTimelineReactions(child, fallbackLookupId, result);
                return;
            }
            if (element.ValueKind != JsonValueKind.Object) return;

            if (element.TryGetProperty("value", out var valueNode))
            {
                result.CandidateRecords++;
                var value = GetJsonString(element, "value", valueNode.ToString());
                var emojiIndex = EmojiIndexForValue(value);
                if (emojiIndex != 0) result.SupportedValues++;
                var mainId = GetJsonString(element, "main_id", string.Empty);
                if (!string.IsNullOrWhiteSpace(mainId)) result.RecordsWithMainId++;
                if (emojiIndex != 0 && (!string.IsNullOrWhiteSpace(mainId) || !string.IsNullOrWhiteSpace(fallbackLookupId)))
                {
                    var selected = GetJsonString(element, "selected", "false");
                    var reactionLookupId = !string.IsNullOrWhiteSpace(fallbackLookupId) ? fallbackLookupId : mainId;
                    if (!result.ByLookupId.TryGetValue(reactionLookupId, out var reactions))
                    {
                        reactions = new List<PublicTimelineReaction>();
                        result.ByLookupId[reactionLookupId] = reactions;
                    }
                    result.AcceptedReactions++;
                    reactions.Add(new PublicTimelineReaction
                    {
                        MainId = mainId,
                        Value = value,
                        Total = int.TryParse(GetJsonString(element, "total", "0"), out var total) ? total : 0,
                        IsSelected = string.Equals(selected, "true", StringComparison.OrdinalIgnoreCase) || selected == "1",
                        EmojiIndex = emojiIndex,
                        EmojiGlyph = EmojiGlyphForIndex(emojiIndex)
                    });
                }
                return;
            }

            foreach (var property in element.EnumerateObject())
            {
                var nextLookupId = fallbackLookupId;
                if (string.IsNullOrWhiteSpace(nextLookupId) && long.TryParse(property.Name, out _))
                    nextLookupId = property.Name;
                CollectTimelineReactions(property.Value, nextLookupId, result);
            }
        }

        private static string GetJsonString(JsonElement element, string propertyName, string fallback)
        {
            if (!element.TryGetProperty(propertyName, out var value)) return fallback;
            if (value.ValueKind == JsonValueKind.String) return value.GetString() ?? fallback;
            if (value.ValueKind == JsonValueKind.Number) return value.ToString();
            if (value.ValueKind == JsonValueKind.True) return "true";
            if (value.ValueKind == JsonValueKind.False) return "false";
            return fallback;
        }

        private static int EmojiIndexForValue(string value)
        {
            switch (value)
            {
                case "0": return 67;
                case "79": return 63;
                case "62": return 46;
                case "141": return 125;
                case "85": return 69;
                case "104": return 88;
                case "54": return 38;
                case "140": return 124;
                case "122": return 106;
                case "90": return 74;
                case "88": return 72;
                case "80": return 64;
                default: return 0;
            }
        }

        private static string EmojiGlyphForIndex(int index)
        {
            switch (index)
            {
                case 67: return "\uE043";
                case 63: return "\uE03F";
                case 46: return "\uE02E";
                case 125: return "\uE07D";
                case 69: return "\uE045";
                case 88: return "\uE058";
                case 38: return "\uE026";
                case 124: return "\uE07C";
                case 106: return "\uE06A";
                case 74: return "\uE04A";
                case 72: return "\uE048";
                case 64: return "\uE040";
                default: return string.Empty;
            }
        }

        public static string ParseFormHash(string html)
        {
            foreach (Match input in Regex.Matches(html ?? string.Empty, @"<input\b[^>]*>", RegexOptions.IgnoreCase))
            {
                if (!Regex.IsMatch(input.Value, @"\bname\s*=\s*['""]formhash['""]", RegexOptions.IgnoreCase)) continue;
                var value = Regex.Match(input.Value, @"\bvalue\s*=\s*(['""])(.*?)\1", RegexOptions.IgnoreCase);
                if (value.Success) return WebUtility.HtmlDecode(value.Groups[2].Value);
            }
            return string.Empty;
        }

        private static DirectParts GetDirectParts(string html)
        {
            var result = new DirectParts();
            if (string.IsNullOrEmpty(html)) return result;
            var position = 0;
            var depth = 0;
            while (position < html.Length)
            {
                var token = HtmlToken.Match(html, position);
                if (!token.Success) break;
                position = token.Index + token.Length;
                if (!token.Value.StartsWith("<", StringComparison.Ordinal))
                {
                    if (depth == 0)
                    {
                        var text = StripMarkup(token.Value);
                        if (!string.IsNullOrWhiteSpace(text)) result.Text.Add(text);
                    }
                    continue;
                }
                if (token.Value.StartsWith("<!--", StringComparison.Ordinal)) continue;
                var nameMatch = TagName.Match(token.Value);
                if (!nameMatch.Success) continue;
                var name = nameMatch.Groups["name"].Value;
                var closing = token.Value.StartsWith("</", StringComparison.Ordinal);
                if (closing)
                {
                    depth = Math.Max(0, depth - 1);
                    continue;
                }
                if (depth == 0 && string.Equals(name, "a", StringComparison.OrdinalIgnoreCase))
                {
                    var anchor = ExtractElementAt(html, token.Index, "a");
                    if (!string.IsNullOrEmpty(anchor))
                    {
                        result.Anchors.Add(anchor);
                        position = token.Index + anchor.Length;
                    }
                    continue;
                }
                if (!VoidTags.Contains(name) && !token.Value.EndsWith("/>", StringComparison.Ordinal)) depth++;
            }
            return result;
        }

        private static List<string> GetAnchorElements(string html)
        {
            var anchors = new List<string>();
            foreach (Match match in Regex.Matches(html ?? string.Empty, @"<a\b[^>]*>", RegexOptions.IgnoreCase))
            {
                var anchor = ExtractElementAt(html, match.Index, "a");
                if (!string.IsNullOrWhiteSpace(anchor)) anchors.Add(anchor);
            }
            return anchors;
        }

        private static bool HasClass(string element, string className)
        {
            var classes = GetAttribute(element, "class");
            return classes.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Any(value => string.Equals(value, className, StringComparison.OrdinalIgnoreCase));
        }

        private static string GetInnerMarkup(string element)
        {
            if (string.IsNullOrEmpty(element)) return string.Empty;
            var start = element.IndexOf('>');
            var end = element.LastIndexOf('<');
            return start >= 0 && end > start ? element.Substring(start + 1, end - start - 1) : string.Empty;
        }

        private static string ExtractElementById(string html, string tagName, string id)
        {
            foreach (Match match in Regex.Matches(html, "<" + tagName + "\\b[^>]*>", RegexOptions.IgnoreCase))
            {
                if (string.Equals(GetAttribute(match.Value, "id"), id, StringComparison.OrdinalIgnoreCase))
                    return ExtractElementAt(html, match.Index, tagName);
            }
            return null;
        }

        private static string ExtractElementByClass(string html, string tagName, string className)
        {
            foreach (Match match in Regex.Matches(html ?? string.Empty, "<" + tagName + "\\b[^>]*>", RegexOptions.IgnoreCase))
            {
                if (HasClass(match.Value, className)) return ExtractElementAt(html, match.Index, tagName);
            }
            return null;
        }

        private static string ExtractElementByClass(string html, string className)
        {
            foreach (Match match in Regex.Matches(html ?? string.Empty, @"<[a-z0-9]+\b[^>]*>", RegexOptions.IgnoreCase))
            {
                if (!HasClass(match.Value, className)) continue;
                var tagName = TagName.Match(match.Value).Groups["name"].Value;
                var element = ExtractElementAt(html, match.Index, tagName);
                if (!string.IsNullOrEmpty(element)) return element;
            }
            return null;
        }

        private static string ExtractElementAt(string html, int startIndex, string tagName)
        {
            var tagPattern = new Regex("</?" + tagName + "\\b[^>]*>", RegexOptions.IgnoreCase);
            var depth = 0;
            foreach (Match tag in tagPattern.Matches(html, startIndex))
            {
                var closing = tag.Value.StartsWith("</", StringComparison.Ordinal);
                var selfClosing = tag.Value.EndsWith("/>", StringComparison.Ordinal);
                if (closing)
                {
                    depth--;
                    if (depth == 0) return html.Substring(startIndex, tag.Index + tag.Length - startIndex);
                }
                else if (!selfClosing)
                {
                    depth++;
                }
            }
            return null;
        }

        private static string GetAttribute(string element, string name)
        {
            if (string.IsNullOrEmpty(element)) return string.Empty;
            var match = Regex.Match(element,
                "\\b" + Regex.Escape(name) + "\\s*=\\s*(?:\"(?<d>[^\"]*)\"|'(?<s>[^']*)'|(?<u>[^\\s>]+))",
                RegexOptions.IgnoreCase);
            if (!match.Success) return string.Empty;
            var value = match.Groups["d"].Success ? match.Groups["d"].Value :
                        match.Groups["s"].Success ? match.Groups["s"].Value : match.Groups["u"].Value;
            return WebUtility.HtmlDecode(value);
        }

        private static string GetFirstImageUrl(string html)
        {
            var match = Regex.Match(html ?? string.Empty, "<img\\b[^>]*>", RegexOptions.IgnoreCase);
            if (!match.Success) return string.Empty;
            var src = GetAttribute(match.Value, "src");
            return string.IsNullOrWhiteSpace(src) ? GetAttribute(match.Value, "data-src") : src;
        }

        private static string StripTimelineContent(string html)
        {
            var withCodes = Regex.Replace(html ?? string.Empty, @"<img\b[^>]*>", match =>
            {
                var alt = GetAttribute(match.Value, "alt");
                return Regex.IsMatch(alt, @"^\(bgm\d{1,3}\)$", RegexOptions.IgnoreCase) ? alt : string.Empty;
            }, RegexOptions.IgnoreCase);
            return StripMarkup(withCodes);
        }

        private static int? ExtractTimelineRating(string row)
        {
            var collectionInfo = ExtractElementByClass(row, "collectInfo") ?? string.Empty;
            var starElement = ExtractElementByClass(collectionInfo, "starlight") ?? string.Empty;
            var ratingMatch = Regex.Match(GetAttribute(starElement, "class"),
                @"(?:^|\s)stars(?<rating>10|[1-9])(?:\s|$)", RegexOptions.IgnoreCase);
            return ratingMatch.Success && int.TryParse(ratingMatch.Groups["rating"].Value, out var rating)
                ? rating
                : (int?)null;
        }

        private static string StripMarkup(string html)
        {
            if (string.IsNullOrEmpty(html)) return string.Empty;
            var text = Regex.Replace(html, "<(script|style)\\b[^>]*>[\\s\\S]*?</\\1\\s*>", " ", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "<br\\s*/?>|</(p|div|li|h[1-6])\\s*>", " ", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "<[^>]+>", " ");
            text = WebUtility.HtmlDecode(text);
            return Regex.Replace(text, "\\s+", " ").Trim();
        }

        private static string NormalizeImageUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;
            url = WebUtility.HtmlDecode(url.Trim());
            if (url.StartsWith("//", StringComparison.Ordinal)) return "https:" + url;
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return "https://" + url.Substring(7);
            if (url.StartsWith("/", StringComparison.Ordinal)) return "https://bgm.tv" + url;
            return url;
        }

        private static string NormalizeSiteUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;
            url = WebUtility.HtmlDecode(url.Trim());
            if (url.StartsWith("//", StringComparison.Ordinal)) return "https:" + url;
            if (url.StartsWith("/", StringComparison.Ordinal)) return "https://bgm.tv" + url;
            return url;
        }
    }
}

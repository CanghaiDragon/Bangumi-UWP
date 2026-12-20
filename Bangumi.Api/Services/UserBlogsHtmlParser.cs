using Bangumi.Api.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace Bangumi.Api.Services
{
    /// <summary>解析 /user/{username}/blog 列表页，只提取概览字段。</summary>
    internal static class UserBlogsHtmlParser
    {
        private static readonly Regex DivToken = new Regex(@"</?div\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ItemStart = new Regex(@"<div\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bitem\b)[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Anchor = new Regex(@"<a\b(?=[^>]*\bhref\s*=\s*['""](?<href>[^'""]+)['""])[^>]*>(?<text>[\s\S]*?)</a\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SubjectLink = new Regex(@"<a\b(?=[^>]*\bhref\s*=\s*['""](?<href>/subject/\d+)[^'""]*['""])[^>]*>(?<text>[\s\S]*?)</a\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ReplyStart = new Regex(@"<div\b(?=[^>]*\bid\s*=\s*['""](?:post|reply)_(?<id>\d+)['""])(?=[^>]*\bclass\s*=\s*['""][^'""]*\b(?:row_reply(?:clearit)?|sub_reply_bg(?:clearit)?)\b)[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Tag = new Regex("<[^>]+>", RegexOptions.Compiled);

        public static UserBlogDetail ParseDetail(string html, int blogId)
        {
            html = html ?? string.Empty;
            var entry = ExtractDivById(html, "viewEntry");
            // Bangumi page variants do not always nest entry_content inside viewEntry.
            // The Android parser queries #entry_content on the whole document as well.
            var content = ExtractElementById(html, "entry_content");
            var imageUrls = new List<string>();
            foreach (Match image in Regex.Matches(content, @"<img\b[^>]*>", RegexOptions.IgnoreCase))
            {
                var source = Regex.Match(image.Value, @"\bsrc\s*=\s*(['""])(.*?)\1",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (source.Success && UserProfileHtmlParser.TryNormalizeImageUri(
                    WebUtility.HtmlDecode(source.Groups[2].Value), out var imageUri) &&
                    !imageUrls.Contains(imageUri, StringComparer.OrdinalIgnoreCase))
                    imageUrls.Add(imageUri);
            }
            var titleHtml = ExtractTagByClass(entry, "h1", "title");
            if (string.IsNullOrWhiteSpace(titleHtml))
                titleHtml = ExtractTagByClass(html, "h1", "title");
            var authorHtml = ExtractTagByClass(ExtractClassMarkup(entry, "author"), "a", "l");
            if (string.IsNullOrWhiteSpace(authorHtml))
                authorHtml = ExtractTagByClass(html, "a", "l");
            var timeHtml = ExtractClassMarkup(entry, "time");
            if (string.IsNullOrWhiteSpace(timeHtml))
                timeHtml = ExtractClassMarkup(html, "time");
            if (string.IsNullOrWhiteSpace(content))
                throw new InvalidOperationException("日志页面中未找到正文区域（entry_content）。");

            return new UserBlogDetail
            {
                Id = blogId,
                Title = Text(titleHtml),
                Author = Text(authorHtml),
                Time = Text(timeHtml),
                FormHash = PublicTimelineHtmlParser.ParseFormHash(html),
                ImageUrls = imageUrls,
                RelatedSubjects = ParseRelatedSubjects(html),
                Replies = ParseReplies(html, blogId),
                ArticleReaction = ParseArticleReaction(html, blogId),
                ContentHtml = UserProfileHtmlParser.SanitizeMarkup(content, preserveImageReferences: true)
            };
        }

        private static List<BlogRelatedSubject> ParseRelatedSubjects(string html)
        {
            var result = new List<BlogRelatedSubject>();
            var searchAt = 0;
            foreach (Match opening in Regex.Matches(html ?? string.Empty,
                @"<div\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bsubject-card\b)[^>]*>", RegexOptions.IgnoreCase))
            {
                if (opening.Index < searchAt) continue;
                var card = ExtractDivAt(html, opening.Index, out var end);
                if (string.IsNullOrEmpty(card)) continue;
                searchAt = end;
                var titleMarkup = ExtractClassMarkup(card, "title");
                var subjectLinks = SubjectLink.Matches(titleMarkup).Cast<Match>()
                    .Concat(SubjectLink.Matches(card).Cast<Match>()).ToList();
                var link = subjectLinks.FirstOrDefault(candidate =>
                    !string.IsNullOrWhiteSpace(Text(candidate.Groups["text"].Value)))
                    ?? subjectLinks.FirstOrDefault();
                if (link == null) continue;
                var idMatch = Regex.Match(link.Groups["href"].Value, @"/subject/(?<id>\d+)", RegexOptions.IgnoreCase);
                if (!idMatch.Success) continue;
                var imageTag = Regex.Match(card, @"<img\b[^>]*>", RegexOptions.IgnoreCase);
                var imageSource = imageTag.Success
                    ? Regex.Match(imageTag.Value, @"\bsrc\s*=\s*(['""])(.*?)\1", RegexOptions.IgnoreCase | RegexOptions.Singleline)
                    : Match.Empty;
                var info = ExtractClassText(card, "info");
                var titleAnchor = Regex.Match(titleMarkup,
                    @"<a\b(?=[^>]*\bhref\s*=\s*['""]/subject/\d+)[^>]*>", RegexOptions.IgnoreCase);
                if (!titleAnchor.Success)
                    titleAnchor = Regex.Match(card,
                        @"<a\b(?=[^>]*\bhref\s*=\s*['""]/subject/\d+)[^>]*>", RegexOptions.IgnoreCase);
                var name = FirstNonEmpty(
                    info,
                    Text(link.Groups["text"].Value),
                    Text(GetAttribute(titleAnchor.Value, "title")),
                    Text(GetAttribute(titleAnchor.Value, "aria-label")),
                    Text(GetAttribute(imageTag.Value, "alt")),
                    Text(GetAttribute(imageTag.Value, "title")));
                if (string.IsNullOrWhiteSpace(name)) name = "条目 " + idMatch.Groups["id"].Value;
                var imageUrl = imageSource.Success &&
                    UserProfileHtmlParser.TryNormalizeImageUri(WebUtility.HtmlDecode(imageSource.Groups[2].Value), out var normalized)
                    ? normalized : string.Empty;
                result.Add(new BlogRelatedSubject { Id = idMatch.Groups["id"].Value, Name = name, ImageUrl = imageUrl });
            }
            return result;
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (var value in values)
                if (!string.IsNullOrWhiteSpace(value)) return value;
            return string.Empty;
        }

        private static List<BlogReplyEntry> ParseReplies(string html, int blogId)
        {
            var result = new List<BlogReplyEntry>();
            var reactionsByFloor = PublicTimelineHtmlParser.ParseReactionsByFloorId(html);
            var commentArea = ExtractElementById(html, "comment_list");
            Bangumi.Api.Common.DebugOutput.WriteLine("[Blog.ReactionSource] " + PublicTimelineHtmlParser.GetReactionParseDiagnostics(html));
            var dropdownCount = 0;
            var gridCount = 0;
            foreach (Match opening in ReplyStart.Matches(commentArea ?? string.Empty))
            {
                var row = ExtractDivAt(commentArea, opening.Index, out var end);
                if (string.IsNullOrEmpty(row)) continue;
                var nested = Regex.Match(row, @"<div\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bsub_reply_bg(?:clearit)?\b)[^>]*>", RegexOptions.IgnoreCase);
                if (nested.Success) row = row.Substring(0, nested.Index);
                var floorId = opening.Groups["id"].Value;
                var avatarLink = Regex.Match(row, @"<a\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bavatar\b)[^>]*>",
                    RegexOptions.IgnoreCase);
                var userUrl = GetAttribute(avatarLink.Value, "href");
                var userId = Regex.Match(userUrl ?? string.Empty, @"/user/(?<id>[^/?#]+)", RegexOptions.IgnoreCase).Groups["id"].Value;
                var nameLink = Regex.Match(row,
                    @"<a\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bl\b)[^>]*>[\s\S]*?</a\s*>", RegexOptions.IgnoreCase);
                var avatarTag = Regex.Match(row, @"<[^>]*\bclass\s*=\s*['""][^'""]*\bavatarNeue\b[^'""]*['""][^>]*>",
                    RegexOptions.IgnoreCase);
                var avatarStyle = GetAttribute(avatarTag.Value, "style");
                var avatarUrlMatch = Regex.Match(avatarStyle ?? string.Empty, @"url\(['""]?(?<url>[^)'""\s]+)", RegexOptions.IgnoreCase);
                UserProfileHtmlParser.TryNormalizeImageUri(avatarUrlMatch.Groups["url"].Value, out var avatarUrl);
                var timeTag = Regex.Match(row, @"<small\b[^>]*>[\s\S]*?</small\s*>", RegexOptions.IgnoreCase);
                var time = timeTag.Success ? timeTag.Value : string.Empty;
                var timeText = Text(time);
                var isSubReply = Regex.IsMatch(opening.Value, @"\bsub_reply_bg(?:clearit)?\b", RegexOptions.IgnoreCase);
                var replyLink = Regex.Match(row, @"<a\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bicon\b)(?=[^>]*\bonclick\s*=)[^>]*>", RegexOptions.IgnoreCase).Value;
                var replyArguments = GetAttribute(replyLink, "onclick").Split(',');
                var replyBlogId = replyArguments.Length >= 6 ? CleanReplyArgument(replyArguments[1]) : string.Empty;
                var replyRelatedId = replyArguments.Length >= 6 ? CleanReplyArgument(replyArguments[2]) : string.Empty;
                var replySubUserId = replyArguments.Length >= 6 ? CleanReplyArgument(replyArguments[4]) : string.Empty;
                var replyPostUserId = replyArguments.Length >= 6 ? CleanReplyArgument(replyArguments[5]) : string.Empty;
                var canReply = int.TryParse(replyBlogId, out var parsedBlogId) && parsedBlogId == blogId &&
                    long.TryParse(replyRelatedId, out var parsedRelated) && parsedRelated > 0 &&
                    long.TryParse(replySubUserId, out _) && long.TryParse(replyPostUserId, out _);
                var message = ExtractClassMarkup(row, isSubReply ? "cmt_sub_content" : "message");
                var dropdown = Regex.Match(row, @"<[^>]+\bclass\s*=\s*['""][^'""]*\blike_dropdown\b[^'""]*['""][^>]*>", RegexOptions.IgnoreCase).Value;
                var grid = Regex.Match(row, @"<[^>]+\bclass\s*=\s*['""][^'""]*\blikes_grid\b[^'""]*['""][^>]*>", RegexOptions.IgnoreCase).Value;
                var gridContent = ExtractClassMarkup(row, "likes_grid");
                var renderedReactionCount = Regex.Matches(gridContent ?? string.Empty, @"<a\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bitem\b)[^>]*>", RegexOptions.IgnoreCase).Count;
                if (!string.IsNullOrEmpty(dropdown)) dropdownCount++;
                if (!string.IsNullOrEmpty(grid)) gridCount++;
                var gridId = GetAttribute(grid, "id");
                var relatedId = Regex.Match(gridId, @"^likes_grid_(\d+)$", RegexOptions.IgnoreCase).Groups[1].Value;
                if (string.IsNullOrEmpty(relatedId)) relatedId = GetAttribute(dropdown, "data-like-related-id");
                var mainId = GetAttribute(dropdown, "data-like-main-id");
                var typeText = GetAttribute(dropdown, "data-like-type");
                var hasReactions = reactionsByFloor.TryGetValue(relatedId, out var found) || reactionsByFloor.TryGetValue(floorId, out found);
                var reactions = hasReactions
                    ? found : new List<PublicTimelineReaction>();
                if (string.IsNullOrEmpty(mainId) && reactions.Count > 0) mainId = reactions[0].MainId;
                if (string.IsNullOrEmpty(mainId) && (!string.IsNullOrEmpty(dropdown) || !string.IsNullOrEmpty(grid))) mainId = blogId.ToString();
                if (string.IsNullOrEmpty(relatedId) && !string.IsNullOrEmpty(dropdown)) relatedId = floorId;
                if (string.IsNullOrEmpty(typeText) && (!string.IsNullOrEmpty(dropdown) || !string.IsNullOrEmpty(grid))) typeText = "8";
                var canReact = (!string.IsNullOrEmpty(dropdown) || !string.IsNullOrEmpty(grid)) && long.TryParse(mainId, out var main) && main > 0 &&
                    long.TryParse(relatedId, out var related) && related > 0 && int.TryParse(typeText, out var parsedType) && (parsedType == 8 || parsedType == 20 || parsedType == 21);
                var likeType = int.TryParse(typeText, out var parsedLikeType) ? parsedLikeType : 0;
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Blog.ReplyReaction] dropdown={!string.IsNullOrEmpty(dropdown)} grid={!string.IsNullOrEmpty(grid)} grid_items={renderedReactionCount} main_valid={long.TryParse(mainId, out _)} related_valid={long.TryParse(relatedId, out _)} type={typeText} reactions={reactions.Count} reactable={canReact}");
                foreach (var reaction in reactions)
                {
                    if (string.IsNullOrWhiteSpace(reaction.MainId)) reaction.MainId = blogId.ToString();
                    reaction.RelatedId = relatedId;
                    reaction.LikeType = likeType;
                    reaction.CanInteract = canReact;
                }
                result.Add(new BlogReplyEntry
                {
                    Id = floorId,
                    DeleteUrl = GetAttribute(Regex.Match(row, @"<a\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\berase_post\b)[^>]*>", RegexOptions.IgnoreCase).Value, "href"),
                    UserId = WebUtility.HtmlDecode(userId),
                    UserName = Text(nameLink.Success ? nameLink.Value : string.Empty),
                    AvatarUrl = avatarUrl,
                    Time = timeText,
                    Content = Text(Regex.Replace(message ?? string.Empty, @"<img\b[^>]*>", image =>
                    {
                        var alt = GetAttribute(image.Value, "alt");
                        return Regex.IsMatch(alt, @"^\(bgm\d{1,3}\)$", RegexOptions.IgnoreCase) ? alt : string.Empty;
                    }, RegexOptions.IgnoreCase)),
                    CanReact = canReact,
                    LikeMainId = mainId,
                    LikeRelatedId = relatedId,
                    LikeType = likeType,
                    IsSubReply = isSubReply,
                    ReplyRelatedId = replyRelatedId,
                    ReplySubUserId = replySubUserId,
                    ReplyPostUserId = replyPostUserId,
                    CanReply = canReply,
                    Reactions = reactions
                });
            }
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Blog.Replies] comment_area={!string.IsNullOrEmpty(commentArea)} rows={result.Count} sub={result.Count(item => item.IsSubReply)} dropdowns={dropdownCount} grids={gridCount} reaction_rows={result.Count(item => item.Reactions.Count > 0)} reactable={result.Count(item => item.CanReact)} reaction_groups={reactionsByFloor.Count}");
            return result;
        }

        private static string CleanReplyArgument(string value)
        {
            return (value ?? string.Empty).Trim().Trim(' ', '\'', '"', ')', ';');
        }

        private static BlogReplyEntry ParseArticleReaction(string html, int blogId)
        {
            var commentStart = Regex.Match(html ?? string.Empty, @"<[^>]+\bid\s*=\s*['""]comment_list['""][^>]*>", RegexOptions.IgnoreCase);
            var article = commentStart.Success ? html.Substring(0, commentStart.Index) : html ?? string.Empty;
            var dropdown = Regex.Match(article, @"<[^>]+\bclass\s*=\s*['""][^'""]*\blike_dropdown\b[^'""]*['""][^>]*>", RegexOptions.IgnoreCase).Value;
            var grid = Regex.Match(article, @"<[^>]+\bclass\s*=\s*['""][^'""]*\blikes_grid\b[^'""]*['""][^>]*>", RegexOptions.IgnoreCase).Value;
            var relatedId = Regex.Match(GetAttribute(grid, "id"), @"^likes_grid_(\d+)$", RegexOptions.IgnoreCase).Groups[1].Value;
            if (string.IsNullOrEmpty(relatedId)) relatedId = GetAttribute(dropdown, "data-like-related-id");
            var mainId = GetAttribute(dropdown, "data-like-main-id");
            var typeText = GetAttribute(dropdown, "data-like-type");
            var groups = PublicTimelineHtmlParser.ParseReactionsByFloorId(html);
            var reactions = groups.TryGetValue(relatedId, out var found) ? found : new List<PublicTimelineReaction>();
            if (string.IsNullOrEmpty(mainId) && reactions.Count > 0) mainId = reactions[0].MainId;
            if (string.IsNullOrEmpty(mainId) && !string.IsNullOrEmpty(dropdown)) mainId = blogId.ToString();
            if (string.IsNullOrEmpty(typeText) && !string.IsNullOrEmpty(dropdown)) typeText = "8";
            var canReact = !string.IsNullOrEmpty(dropdown) && long.TryParse(mainId, out var main) && main > 0 &&
                long.TryParse(relatedId, out var related) && related > 0 && int.TryParse(typeText, out var type) && (type == 8 || type == 20 || type == 21);
            var likeType = int.TryParse(typeText, out var parsedLikeType) ? parsedLikeType : 0;
            foreach (var reaction in reactions)
            {
                reaction.RelatedId = relatedId;
                reaction.LikeType = likeType;
                reaction.CanInteract = canReact;
            }
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Blog.ArticleReaction] dropdown={!string.IsNullOrEmpty(dropdown)} grid={!string.IsNullOrEmpty(grid)} main_valid={long.TryParse(mainId, out _)} related_valid={long.TryParse(relatedId, out _)} type={typeText} reactions={reactions.Count} reactable={canReact} groups={groups.Count}");
            return new BlogReplyEntry { Id = blogId.ToString(), LikeMainId = mainId, LikeRelatedId = relatedId, LikeType = likeType, CanReact = canReact, Reactions = reactions };
        }

        private static string GetAttribute(string tag, string name)
        {
            var match = Regex.Match(tag ?? string.Empty, @"(?:^|\s)" + Regex.Escape(name) +
                @"\s*=\s*(['""])(.*?)\1", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            return match.Success ? WebUtility.HtmlDecode(match.Groups[2].Value) : string.Empty;
        }

        private static string ExtractDivAt(string html, int openingIndex, out int end)
        {
            end = openingIndex;
            html = html ?? string.Empty;
            if (openingIndex < 0 || openingIndex >= html.Length) return string.Empty;
            var opening = Regex.Match(html.Substring(openingIndex), @"^<div\b[^>]*>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
            if (!opening.Success) return string.Empty;
            var openingLength = opening.Length;
            var depth = 1;
            foreach (Match token in DivToken.Matches(html, openingIndex + openingLength))
            {
                if (token.Value.StartsWith("</", StringComparison.Ordinal)) depth--;
                else if (!token.Value.EndsWith("/>", StringComparison.Ordinal)) depth++;
                if (depth == 0)
                {
                    end = token.Index + token.Length;
                    return html.Substring(openingIndex + openingLength, token.Index - openingIndex - openingLength);
                }
            }
            return string.Empty;
        }

        public static List<UserBlogEntry> Parse(string html)
        {
            var result = new List<UserBlogEntry>();
            if (string.IsNullOrWhiteSpace(html)) return result;

            var searchAt = 0;
            foreach (Match start in ItemStart.Matches(html))
            {
                if (start.Index < searchAt) continue;
                var depth = 1;
                var endAt = start.Index + start.Length;
                var contentStart = endAt;
                foreach (Match token in DivToken.Matches(html, contentStart))
                {
                    if (token.Value.StartsWith("</", StringComparison.Ordinal)) depth--;
                    else if (!token.Value.EndsWith("/>", StringComparison.Ordinal)) depth++;
                    if (depth == 0)
                    {
                        endAt = token.Index;
                        searchAt = token.Index + token.Length;
                        break;
                    }
                }
                if (depth != 0) break;

                var row = html.Substring(contentStart, endAt - contentStart);
                var titleBlock = ExtractClassMarkup(row, "title");
                if (string.IsNullOrWhiteSpace(titleBlock)) titleBlock = row;
                Match title = Match.Empty;
                string idText = string.Empty;
                foreach (Match link in Anchor.Matches(titleBlock))
                {
                    var blogIdMatch = Regex.Match(link.Groups["href"].Value, @"/blog/(?<id>\d+)(?:[/?#]|$)", RegexOptions.IgnoreCase);
                    if (!blogIdMatch.Success) continue;
                    title = link;
                    idText = blogIdMatch.Groups["id"].Value;
                    break;
                }
                if (!title.Success) continue;
                if (!int.TryParse(idText, out var id)) continue;

                var summary = ExtractClassText(row, "content");
                var time = ExtractClassText(row, "time");
                var replies = Regex.Match(time, @"\d+\s*回复").Value;
                var subject = SubjectLink.Match(row);
                result.Add(new UserBlogEntry
                {
                    Id = id,
                    Title = Text(title.Groups["text"].Value),
                    Time = time,
                    Summary = summary,
                    Replies = replies,
                    RelatedSubject = subject.Success ? Text(subject.Groups["text"].Value) : string.Empty
                });
            }
            return result;
        }

        /// <summary>解析条目评论日志页（/subject/{id}/reviews/1.html），用于旧 API 未返回日志时兜底。</summary>
        public static List<Blog> ParseSubjectReviews(string html)
        {
            var result = new List<Blog>();
            if (string.IsNullOrWhiteSpace(html)) return result;

            var searchAt = 0;
            foreach (Match start in ItemStart.Matches(html))
            {
                if (start.Index < searchAt) continue;
                var depth = 1;
                var contentStart = start.Index + start.Length;
                var endAt = contentStart;
                foreach (Match token in DivToken.Matches(html, contentStart))
                {
                    if (token.Value.StartsWith("</", StringComparison.Ordinal)) depth--;
                    else if (!token.Value.EndsWith("/>", StringComparison.Ordinal)) depth++;
                    if (depth == 0)
                    {
                        endAt = token.Index;
                        searchAt = token.Index + token.Length;
                        break;
                    }
                }
                if (depth != 0) break;

                var row = html.Substring(contentStart, endAt - contentStart);
                var titleBlock = ExtractClassMarkup(row, "title");
                if (string.IsNullOrWhiteSpace(titleBlock)) titleBlock = row;
                Match title = Match.Empty;
                foreach (Match link in Anchor.Matches(titleBlock))
                {
                    if (!Regex.IsMatch(link.Groups["href"].Value, @"/blog/\d+(?:[/?#]|$)", RegexOptions.IgnoreCase)) continue;
                    title = link;
                    break;
                }
                if (!title.Success) continue;
                var idMatch = Regex.Match(title.Groups["href"].Value, @"/blog/(?<id>\d+)(?:[/?#]|$)", RegexOptions.IgnoreCase);
                if (!idMatch.Success || !int.TryParse(idMatch.Groups["id"].Value, out var blogId)) continue;

                var timeMarkup = ExtractClassMarkup(row, "time");
                var userLink = Anchor.Matches(timeMarkup).Cast<Match>().FirstOrDefault(link =>
                    Regex.IsMatch(link.Groups["href"].Value, @"/user/[^/?#]+", RegexOptions.IgnoreCase));
                var userId = userLink == null
                    ? string.Empty
                    : Regex.Match(userLink.Groups["href"].Value, @"/user/(?<id>[^/?#]+)", RegexOptions.IgnoreCase).Groups["id"].Value;
                var avatarTag = Regex.Match(row,
                    @"<img\b(?=[^>]*\bsrc\s*=\s*['""](?<src>[^'""]+)['""])[^>]*>", RegexOptions.IgnoreCase);
                var avatarUrl = avatarTag.Success && UserProfileHtmlParser.TryNormalizeImageUri(
                    WebUtility.HtmlDecode(avatarTag.Groups["src"].Value), out var normalizedAvatar)
                    ? normalizedAvatar : string.Empty;
                var timeText = ExtractClassText(row, "time");
                var replyCount = Regex.Match(timeText, @"(?<count>\d+)\s*回复").Groups["count"].Value;
                var timeParts = timeText.Split(new[] { '·' }, StringSplitOptions.RemoveEmptyEntries);
                var dateLine = timeParts.Length == 0 ? timeText : timeParts[timeParts.Length - 1].Trim();
                var summary = ExtractClassText(row, "content");
                var user = new User
                {
                    Id = int.TryParse(userId, out var numericUserId) ? numericUserId : 0,
                    UserName = userId,
                    NickName = userLink == null ? string.Empty : Text(userLink.Groups["text"].Value),
                    Url = string.IsNullOrWhiteSpace(userId) ? string.Empty : "https://bgm.tv/user/" + Uri.EscapeDataString(userId),
                    Avatar = new Images
                    {
                        Large = avatarUrl,
                        Medium = avatarUrl,
                        Small = avatarUrl
                    }
                };
                result.Add(new Blog
                {
                    Id = blogId,
                    Url = "https://bgm.tv/blog/" + blogId,
                    Title = Text(title.Groups["text"].Value),
                    Summary = summary,
                    Replies = int.TryParse(replyCount, out var replies) ? replies : 0,
                    DateLine = dateLine,
                    Timestamp = DateTimeOffset.TryParse(dateLine, out var publishedAt)
                        ? (int)publishedAt.ToUnixTimeSeconds() : 0,
                    User = user
                });
            }
            return result;
        }

        private static string ExtractClassText(string html, string className)
        {
            var start = Regex.Match(html, "<([a-z0-9]+)\\b(?=[^>]*\\bclass\\s*=\\s*['\"][^'\"]*\\b" +
                Regex.Escape(className) + "\\b)[^>]*>", RegexOptions.IgnoreCase);
            if (!start.Success) return string.Empty;
            var tagName = Regex.Match(start.Value, @"<(?<tag>[a-z0-9]+)", RegexOptions.IgnoreCase).Groups["tag"].Value;
            var close = Regex.Match(html, "</" + Regex.Escape(tagName) + @"\s*>", RegexOptions.IgnoreCase,
                TimeSpan.FromSeconds(1));
            if (!close.Success || close.Index < start.Index + start.Length) return string.Empty;
            return Text(html.Substring(start.Index + start.Length, close.Index - start.Index - start.Length));
        }

        private static string Text(string value)
        {
            var decoded = WebUtility.HtmlDecode(Tag.Replace(value ?? string.Empty, " "));
            return Regex.Replace(decoded, @"\s+", " ").Trim();
        }

        private static string ExtractDivById(string html, string id)
        {
            html = html ?? string.Empty;
            var opening = Regex.Match(html, @"<div\b(?=[^>]*\bid\s*=\s*['""]" + Regex.Escape(id) + @"['""])[^>]*>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!opening.Success) return string.Empty;
            var depth = 1;
            foreach (Match token in DivToken.Matches(html, opening.Index + opening.Length))
            {
                if (token.Value.StartsWith("</", StringComparison.Ordinal)) depth--;
                else if (!token.Value.EndsWith("/>", StringComparison.Ordinal)) depth++;
                if (depth == 0)
                    return html.Substring(opening.Index + opening.Length, token.Index - opening.Index - opening.Length);
            }
            return string.Empty;
        }

        private static string ExtractElementById(string html, string id)
        {
            html = html ?? string.Empty;
            var openingPattern = @"<(?<tag>[a-z][a-z0-9:-]*)\b(?=[^>]*\bid\s*=\s*['""]" +
                Regex.Escape(id) + @"['""])[^>]*>";
            var opening = Regex.Match(html, openingPattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!opening.Success) return string.Empty;

            var tagName = opening.Groups["tag"].Value;
            var depth = 1;
            var tokenPattern = @"</?" + Regex.Escape(tagName) + @"\b[^>]*>";
            foreach (Match token in Regex.Matches(html, tokenPattern, RegexOptions.IgnoreCase | RegexOptions.Singleline))
            {
                if (token.Index < opening.Index + opening.Length) continue;
                if (token.Value.StartsWith("</", StringComparison.Ordinal))
                    depth--;
                else if (!token.Value.EndsWith("/>", StringComparison.Ordinal))
                    depth++;
                if (depth == 0)
                    return html.Substring(opening.Index + opening.Length, token.Index - opening.Index - opening.Length);
            }
            return string.Empty;
        }

        private static string ExtractTagByClass(string html, string tagName, string className)
        {
            var openingPattern = "<" + Regex.Escape(tagName) + @"\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\b" +
                Regex.Escape(className) + @"\b[^'""]*['""])[^>]*>";
            var opening = Regex.Match(html ?? string.Empty, openingPattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!opening.Success) return string.Empty;
            var close = Regex.Match(html, "</" + Regex.Escape(tagName) + @"\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline,
                TimeSpan.FromSeconds(1));
            return close.Success && close.Index >= opening.Index + opening.Length
                ? html.Substring(opening.Index + opening.Length, close.Index - opening.Index - opening.Length)
                : string.Empty;
        }

        private static string ExtractClassMarkup(string html, string className)
        {
            var openingPattern = @"<(?<tag>[a-z0-9]+)\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\b" +
                Regex.Escape(className) + @"\b[^'""]*['""])[^>]*>";
            var opening = Regex.Match(html ?? string.Empty, openingPattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!opening.Success) return string.Empty;
            var tagName = opening.Groups["tag"].Value;
            if (string.Equals(tagName, "div", StringComparison.OrdinalIgnoreCase))
                return ExtractDivAt(html, opening.Index, out _);
            var contentStart = opening.Index + opening.Length;
            var close = Regex.Match(html.Substring(contentStart), "</" + Regex.Escape(tagName) + @"\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline,
                TimeSpan.FromSeconds(1));
            return close.Success ? html.Substring(contentStart, close.Index) : string.Empty;
        }
    }
}

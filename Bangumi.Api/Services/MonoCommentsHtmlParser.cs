using Bangumi.Api.Models;
using System;
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;

namespace Bangumi.Api.Services
{
    internal static class MonoCommentsHtmlParser
    {
        private static readonly Regex DivTokens = new Regex(@"</?div\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MainRows = new Regex(@"<div\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\brow_reply(?:clearit)?\b)[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SubRows = new Regex(@"<div\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bsub_reply_bg(?:clearit)?\b)[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static List<MonoComment> Parse(string html)
        {
            var result = new List<MonoComment>();
            var start = Regex.Match(html ?? string.Empty, @"<div\b(?=[^>]*\bid\s*=\s*['""]comment_list['""])[^>]*>", RegexOptions.IgnoreCase);
            if (!start.Success) throw new FormatException("Comment section was not found.");
            var area = ExtractDiv(html, start.Index, out _);
            var cursor = 0;
            foreach (Match match in MainRows.Matches(area))
            {
                if (match.Index < cursor) continue;
                var row = ExtractDiv(area, match.Index, out cursor);
                if (string.IsNullOrEmpty(row)) continue;
                var firstSub = SubRows.Match(row);
                var top = firstSub.Success ? row.Substring(0, firstSub.Index) : row;
                var comment = ParseRow(top, false);
                var subCursor = 0;
                foreach (Match subMatch in SubRows.Matches(row))
                {
                    if (subMatch.Index < subCursor) continue;
                    var sub = ExtractDiv(row, subMatch.Index, out subCursor);
                    if (!string.IsNullOrEmpty(sub)) comment.Replies.Add(ParseRow(sub, true));
                }
                if (!string.IsNullOrWhiteSpace(comment.Content) || comment.Replies.Count > 0) result.Add(comment);
            }
            result.Reverse();
            return result;
        }

        private static MonoComment ParseRow(string html, bool sub)
        {
            var user = Regex.Match(html, @"<a\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bl\b)(?=[^>]*\bhref\s*=\s*['""](?<url>[^'""]+)['""])[^>]*>(?<name>[\s\S]*?)</a\s*>", RegexOptions.IgnoreCase);
            var userId = Regex.Match(user.Groups["url"].Value, @"/user/(?<id>[^/?#]+)", RegexOptions.IgnoreCase).Groups["id"].Value;
            var avatarTag = Regex.Match(html, @"<[^>]*\bclass\s*=\s*['""][^'""]*\bavatarNeue\b[^'""]*['""][^>]*>", RegexOptions.IgnoreCase).Value;
            var avatar = Regex.Match(avatarTag, @"url\(\s*['""]?(?<url>[^)'""\s]+)", RegexOptions.IgnoreCase).Groups["url"].Value;
            UserProfileHtmlParser.TryNormalizeImageUri(WebUtility.HtmlDecode(avatar), out var avatarUrl);
            var action = ExtractClass(html, "action");
            var time = Regex.Match(action, @"<small\b[^>]*>(?<text>[\s\S]*?)</small\s*>", RegexOptions.IgnoreCase).Groups["text"].Value;
            var content = ExtractClass(html, sub ? "cmt_sub_content" : "message");
            var post = Regex.Match(html, @"\bid\s*=\s*['""](?:post|reply)_(?<id>\d+)", RegexOptions.IgnoreCase);
            var erase = Regex.Match(html, @"<a\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\berase_post\b)(?=[^>]*\bhref\s*=\s*['""](?<url>[^'""]+)['""])[^>]*>", RegexOptions.IgnoreCase);
            return new MonoComment { Id = post.Groups["id"].Value, DeleteUrl = WebUtility.HtmlDecode(erase.Groups["url"].Value), UserId = WebUtility.HtmlDecode(userId),
                UserName = Plain(user.Groups["name"].Value), AvatarUrl = avatarUrl, Time = Plain(time), Content = Plain(content) };
        }

        private static string ExtractClass(string html, string className)
        {
            var opening = Regex.Match(html ?? string.Empty, @"<div\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\b" + Regex.Escape(className) + @"\b)[^>]*>", RegexOptions.IgnoreCase);
            return opening.Success ? ExtractDiv(html, opening.Index, out _) : string.Empty;
        }

        private static string ExtractDiv(string html, int index, out int end)
        {
            end = html.Length;
            var depth = 0;
            foreach (Match token in DivTokens.Matches(html, index))
            {
                if (token.Value.StartsWith("</", StringComparison.Ordinal)) depth--;
                else if (!token.Value.EndsWith("/>", StringComparison.Ordinal)) depth++;
                if (depth == 0) { end = token.Index + token.Length; return html.Substring(index, end - index); }
            }
            return string.Empty;
        }

        private static string Plain(string html)
        {
            var text = Regex.Replace(html ?? string.Empty, @"<br\s*/?>|</p\s*>", "\n", RegexOptions.IgnoreCase);
            text = WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]*>", string.Empty));
            return Regex.Replace(text, @"[ \t\r]+", " ").Trim();
        }
    }
}

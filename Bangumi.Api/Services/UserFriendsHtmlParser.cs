using Bangumi.Api.Models;
using System;
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;

namespace Bangumi.Api.Services
{
    internal sealed class UserFriendsParseDiagnostics
    {
        public int RowCount { get; set; }
        public int FriendCount { get; set; }
        public int AvatarTagCount { get; set; }
        public int StyleAttributeCount { get; set; }
        public int CssUrlCount { get; set; }
        public int ValidAvatarUrlCount { get; set; }
        public int MissingOrInvalidAvatarUrlCount { get; set; }
    }

    internal static class UserFriendsHtmlParser
    {
        private static readonly Regex RowRegex = new Regex(
            "<li\\b(?=[^>]*\\bclass\\s*=\\s*['\"][^'\"]*\\buser\\b)[^>]*>([\\s\\S]*?)</li>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex LinkRegex = new Regex(
            "<a\\b(?=[^>]*\\bclass\\s*=\\s*['\"][^'\"]*\\bavatar\\b)[^>]*\\bhref\\s*=\\s*['\"](?<href>[^'\"]+)['\"][^>]*>(?<body>[\\s\\S]*?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ImageTagRegex = new Regex(
            "<[^>]*\\bclass\\s*=\\s*['\"][^'\"]*\\bavatarNeue\\b[^'\"]*['\"][^>]*>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex StyleRegex = new Regex(
            "\\bstyle\\s*=\\s*(?<quote>['\"])(?<style>[\\s\\S]*?)\\k<quote>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex UrlRegex = new Regex(
            "url\\(\\s*['\"]?(?<url>[^)'\"]+)['\"]?\\s*\\)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex TagRegex = new Regex("<[^>]+>", RegexOptions.Compiled);

        public static List<UserFriend> Parse(string html, out UserFriendsParseDiagnostics diagnostics)
        {
            diagnostics = new UserFriendsParseDiagnostics();
            var friends = new List<UserFriend>();
            if (string.IsNullOrWhiteSpace(html)) return friends;

            var rows = RowRegex.Matches(html);
            diagnostics.RowCount = rows.Count;
            foreach (Match row in rows)
            {
                var link = LinkRegex.Match(row.Groups[1].Value);
                if (!link.Success) continue;
                var userId = ExtractUserId(link.Groups["href"].Value);
                if (string.IsNullOrWhiteSpace(userId)) continue;

                var name = WebUtility.HtmlDecode(TagRegex.Replace(link.Groups["body"].Value, string.Empty)).Trim();
                var avatar = string.Empty;
                var image = ImageTagRegex.Match(row.Groups[1].Value);
                if (image.Success)
                {
                    diagnostics.AvatarTagCount++;
                    var style = StyleRegex.Match(image.Value);
                    if (style.Success) diagnostics.StyleAttributeCount++;
                    var styleValue = style.Success ? WebUtility.HtmlDecode(style.Groups["style"].Value) : string.Empty;
                    var url = style.Success ? UrlRegex.Match(styleValue) : Match.Empty;
                    if (url.Success)
                    {
                        diagnostics.CssUrlCount++;
                        avatar = NormalizeAvatar(url.Groups["url"].Value.Trim());
                    }
                }
                friends.Add(new UserFriend { UserId = userId, UserName = name, Avatar = avatar });
                if (string.IsNullOrWhiteSpace(avatar)) diagnostics.MissingOrInvalidAvatarUrlCount++;
                else diagnostics.ValidAvatarUrlCount++;
            }
            diagnostics.FriendCount = friends.Count;
            return friends;
        }

        private static string ExtractUserId(string href)
        {
            if (!Uri.TryCreate(new Uri("https://bgm.tv"), href, out var uri)) return null;
            var match = Regex.Match(uri.AbsolutePath, @"^/user/(?<id>[^/]+)/?$", RegexOptions.IgnoreCase);
            return match.Success ? Uri.UnescapeDataString(match.Groups["id"].Value) : null;
        }

        private static string NormalizeAvatar(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            if (value.StartsWith("//", StringComparison.Ordinal)) return "https:" + value;
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                return uri.Scheme == Uri.UriSchemeHttp ? "https" + value.Substring(4) : value;
            return string.Empty;
        }
    }
}

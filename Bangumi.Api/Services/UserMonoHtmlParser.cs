using Bangumi.Api.Models;
using System;
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;

namespace Bangumi.Api.Services
{
    internal static class UserMonoHtmlParser
    {
        private static readonly Regex ListStart = new Regex(@"<ul\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bcoverList\b)[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ListItem = new Regex(@"<li\b[^>]*>(?<body>[\s\S]*?)</li\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Title = new Regex(@"<a\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\btitle\b)(?=[^>]*\bhref\s*=\s*['""](?<href>[^'""]+)['""])[^>]*>(?<name>[\s\S]*?)</a\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static List<UserMonoItem> Parse(string html, bool isCharacter)
        {
            if (string.IsNullOrWhiteSpace(html) || !Regex.IsMatch(html, @"\bid\s*=\s*['""]columnA['""]", RegexOptions.IgnoreCase))
                throw new FormatException("Collection page content was not found.");
            var result = new List<UserMonoItem>();
            var list = ListStart.Match(html);
            if (!list.Success) return result;
            var end = html.IndexOf("</ul", list.Index + list.Length, StringComparison.OrdinalIgnoreCase);
            if (end < 0) throw new FormatException("Collection list is incomplete.");
            var body = html.Substring(list.Index + list.Length, end - list.Index - list.Length);
            var seen = new HashSet<int>();
            foreach (Match row in ListItem.Matches(body))
            {
                var markup = row.Groups["body"].Value;
                var title = Title.Match(markup);
                var path = WebUtility.HtmlDecode(title.Groups["href"].Value);
                var idMatch = Regex.Match(path, isCharacter ? @"^(?:https?://(?:bgm\.tv|bangumi\.tv|chii\.in))?/character/(?<id>\d+)(?:[/?#]|$)" : @"^(?:https?://(?:bgm\.tv|bangumi\.tv|chii\.in))?/person/(?<id>\d+)(?:[/?#]|$)", RegexOptions.IgnoreCase);
                if (!int.TryParse(idMatch.Groups["id"].Value, out var id) || id <= 0 || !seen.Add(id)) continue;
                var image = Regex.Match(markup, @"<img\b[^>]*\bsrc\s*=\s*['""](?<src>[^'""]+)['""]", RegexOptions.IgnoreCase).Groups["src"].Value;
                UserProfileHtmlParser.TryNormalizeImageUri(WebUtility.HtmlDecode(image), out var imageUrl);
                result.Add(new UserMonoItem { Id = id, IsCharacter = isCharacter,
                    Name = WebUtility.HtmlDecode(Regex.Replace(title.Groups["name"].Value, "<[^>]*>", string.Empty)).Trim(), ImageUrl = imageUrl });
            }
            return result;
        }
    }
}

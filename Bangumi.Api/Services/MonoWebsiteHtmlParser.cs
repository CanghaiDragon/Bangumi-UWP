using Bangumi.Api.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bangumi.Api.Services
{
    internal static class MonoWebsiteHtmlParser
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Singleline;

        public static MonoDetail Detail(string html, int id, bool isCharacter)
        {
            ValidateMainPage(html, id, isCharacter);
            var header = ByClass(html, "h1", "nameSingle");
            var title = Anchor(header, isCharacter ? "character" : "person");
            if (title.Id != id || string.IsNullOrWhiteSpace(title.Name)) throw new FormatException("人物网页标题无效。");
            var infobox = ById(html, "ul", "infobox") ?? string.Empty;
            var entries = new List<Dictionary<string, string>>();
            foreach (var row in Elements(infobox, "li", null))
            {
                var label = ByClass(row, "span", "tip");
                var key = Clean(label).TrimEnd(':', '：', ' ');
                var value = Clean(label == null ? row : row.Replace(label, string.Empty));
                if (key.Length > 0 && value.Length > 0)
                    entries.Add(new Dictionary<string, string> { ["key"] = key, ["value"] = value });
            }
            var image = Image(ByClass(html, "div", "infobox") ?? html);
            using (var json = JsonDocument.Parse(JsonSerializer.Serialize(entries)))
            {
                return new MonoDetail { Id = id, Name = title.Name, Summary = Clean(ByClass(html, "div", "detail")),
                    Images = MakeImages(image), Infobox = json.RootElement.Clone() };
            }
        }

        public static MonoSubjectPage PersonWorks(string html, int id, int page)
        {
            ValidateMainPage(html, id, false);
            var list = ById(html, "ul", "browserItemList");
            var result = new MonoSubjectPage { FromWebsite = true };
            if (list == null) return result;
            var seen = new HashSet<int>();
            foreach (var row in Elements(list, "li", "item"))
            {
                var title = Anchor(ByClass(row, "h3", null) ?? row, "subject");
                if (title.Id <= 0 || string.IsNullOrWhiteSpace(title.Name)) throw new FormatException("人物作品条目无效。");
                if (!seen.Add(title.Id)) continue;
                result.Items.Add(new MonoRelatedSubject { Id = title.Id, Name = title.Name,
                    NameCn = string.Empty, Image = Image(row), Staff = Clean(ByClass(row, "span", "badge_job")) });
            }
            result.HasMore = Regex.IsMatch(html, @"[?&](?:amp;)?page=" + (page + 1) + @"(?:[&#'""\s]|$)", Options) || result.Items.Count >= 24;
            return result;
        }

        public static List<MonoRelatedPerson> PersonVoices(string html, int id)
        {
            ValidateMainPage(html, id, false);
            var result = new List<MonoRelatedPerson>();
            var content = ById(html, "div", "columnCrtB");
            foreach (var list in Elements(content, "ul", "browserList"))
            {
                foreach (var row in Elements(list, "li", "item"))
                {
                    var left = ByClass(row, "div", "innerLeftItem");
                    var character = Anchor(left, "character");
                    if (character.Id <= 0 || string.IsNullOrWhiteSpace(character.Name)) throw new FormatException("人物出演角色无效。");
                    var subject = Anchor(ByClass(row, "ul", "innerRightList"), "subject");
                    result.Add(new MonoRelatedPerson { Id = character.Id, Name = character.Name, Images = MakeImages(Image(left)),
                        SubjectName = subject.Name, Staff = Clean(ByClass(row, "span", "badge_job")) });
                }
            }
            return result;
        }

        public static List<MonoRelatedSubject> CharacterSubjects(string html, int id)
        {
            ValidateMainPage(html, id, true);
            var list = ByAnyClass(html, "castTypeFilterList");
            var result = new List<MonoRelatedSubject>();
            if (list == null) return result;
            foreach (var row in Elements(list, "li", "item"))
            {
                var left = ByClass(row, "div", "innerLeftItem");
                var subject = Anchor(left, "subject");
                if (subject.Id <= 0 || string.IsNullOrWhiteSpace(subject.Name)) throw new FormatException("角色关联作品无效。");
                result.Add(new MonoRelatedSubject { Id = subject.Id, Name = subject.Name,
                    NameCn = Clean(ByClass(left, "small", "grey")), Image = Image(left), Staff = Clean(ByClass(row, "span", "badge_job")) });
            }
            return result;
        }

        public static List<MonoRelatedPerson> CharacterActors(string html, int id)
        {
            ValidateMainPage(html, id, true);
            var list = ByAnyClass(html, "castTypeFilterList");
            var result = new List<MonoRelatedPerson>();
            if (list == null) return result;
            foreach (var row in Elements(list, "li", "item"))
            {
                var subject = Anchor(ByClass(row, "div", "innerLeftItem"), "subject");
                var actors = ByClass(row, "ul", "innerRightList");
                foreach (var cast in Elements(actors, "li", null))
                {
                    var person = Anchor(cast, "person");
                    if (person.Id <= 0) continue;
                    if (string.IsNullOrWhiteSpace(person.Name)) throw new FormatException("角色配音演员名称无效。");
                    result.Add(new MonoRelatedPerson { Id = person.Id, Name = person.Name, Images = MakeImages(Image(cast)),
                        SubjectName = subject.Name, Staff = Clean(ByClass(cast, "small", "grey")) });
                }
            }
            return result;
        }

        private static void ValidateMainPage(string html, int id, bool isCharacter)
        {
            if (string.IsNullOrWhiteSpace(html) || ById(html, "div", "columnCrtB") == null ||
                Anchor(ByClass(html, "h1", "nameSingle"), isCharacter ? "character" : "person").Id != id)
                throw new FormatException("无法识别人物网页。");
        }

        private static (int Id, string Name) Anchor(string html, string kind)
        {
            var pattern = @"<a\b(?=[^>]*\bhref\s*=\s*['""](?:https?://(?:bgm\.tv|bangumi\.tv|chii\.in))?/" + kind + @"/(?<id>\d+)(?:[/?#][^'""]*)?['""])[^>]*>(?<v>[\s\S]*?)</a\s*>";
            var m = Regex.Match(html ?? string.Empty, pattern, Options);
            int.TryParse(m.Groups["id"].Value, out var id);
            var name = Clean(m.Groups["v"].Value);
            if (name.Length == 0) name = WebUtility.HtmlDecode(Regex.Match(m.Value, @"\btitle\s*=\s*['""](?<v>[^'""]+)['""]", Options).Groups["v"].Value).Trim();
            return (id, name);
        }

        private static string Image(string html)
        {
            var tag = Regex.Match(html ?? string.Empty, @"<img\b[^>]*>", Options).Value;
            var src = Regex.Match(tag, @"\bsrc\s*=\s*['""](?<v>[^'""]+)['""]", Options).Groups["v"].Value;
            UserProfileHtmlParser.TryNormalizeImageUri(WebUtility.HtmlDecode(src), out var uri);
            return uri;
        }

        private static Images MakeImages(string url) => string.IsNullOrEmpty(url) ? null :
            new Images { Large = url, Medium = url, Common = url, Small = url, Grid = url };
        private static string Clean(string html) => WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html ?? string.Empty, @"<br\s*/?>", "\n", Options), @"<[^>]+>", string.Empty)).Trim();
        private static string ById(string html, string tag, string id) => Element(html, tag, @"\bid\s*=\s*['""]" + Regex.Escape(id) + @"['""]");
        private static string ByClass(string html, string tag, string cls) => Element(html, tag, cls == null ? null : @"\bclass\s*=\s*['""][^'""]*\b" + Regex.Escape(cls) + @"\b[^'""]*['""]");
        private static string ByAnyClass(string html, string cls)
        {
            var match = Regex.Match(html ?? string.Empty, @"<(?<tag>[a-z][a-z0-9]*)\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\b" + Regex.Escape(cls) + @"\b)[^>]*>", Options);
            return match.Success ? Extract(html, match.Index, match.Groups["tag"].Value, out _) : null;
        }
        private static string Element(string html, string tag, string attribute)
        {
            var match = Regex.Match(html ?? string.Empty, @"<" + tag + @"\b" + (attribute == null ? "" : @"(?=[^>]*" + attribute + ")") + @"[^>]*>", Options);
            return match.Success ? Extract(html, match.Index, tag, out _) : null;
        }
        private static IEnumerable<string> Elements(string html, string tag, string cls)
        {
            if (string.IsNullOrEmpty(html)) yield break;
            var regex = new Regex(@"<" + tag + @"\b" + (cls == null ? "" : @"(?=[^>]*\bclass\s*=\s*['""][^'""]*\b" + Regex.Escape(cls) + @"\b)") + @"[^>]*>", Options);
            var cursor = 0;
            while (cursor < html.Length)
            {
                var match = regex.Match(html, cursor);
                if (!match.Success) yield break;
                var element = Extract(html, match.Index, tag, out var end);
                if (element == null) throw new FormatException("人物网页内容不完整。");
                cursor = end;
                yield return element;
            }
        }
        private static string Extract(string html, int start, string tag, out int end)
        {
            var depth = 0;
            foreach (Match match in Regex.Matches(html.Substring(start), @"</?" + tag + @"\b[^>]*>", Options))
            {
                if (match.Value.StartsWith("</", StringComparison.Ordinal)) depth--;
                else if (!match.Value.EndsWith("/>", StringComparison.Ordinal)) depth++;
                if (depth == 0) { end = start + match.Index + match.Length; return html.Substring(start, end - start); }
            }
            end = html.Length;
            return null;
        }
    }
}

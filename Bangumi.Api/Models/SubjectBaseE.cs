using Bangumi.Api.Common;
using System;
using System.Globalization;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Bangumi.Api.Models
{
    /// <summary>
    /// 条目（基础模型）2
    /// </summary>
    public class SubjectBaseE
    {
        [JsonPropertyName("subject_id")]
        public int SubjectId { get; set; }

        [JsonPropertyName("subject")]
        public SubjectBase Subject { get; set; }

        public int CollectionRating { get; set; }
        public string CollectionUpdatedAt { get; set; }
        public string CollectionComment { get; set; }
        public List<string> CollectionTags { get; set; }
        [JsonIgnore]
        public bool ShowCollectionDetails { get; set; }

        public double CollectionCardHeight => ShowCollectionDetails ? 195 : 120;

        public string CollectionTagsText
        {
            get
            {
                var tags = CollectionTags?.FindAll(tag => !string.IsNullOrWhiteSpace(tag));
                return tags == null || tags.Count == 0 ? "标签：无" : "标签：" + string.Join(" · ", tags);
            }
        }

        public double CollectionRatingStars => CollectionRating / 2.0;

        public string CollectionUpdatedAtText
        {
            get
            {
                if (!DateTimeOffset.TryParse(CollectionUpdatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var updatedAt))
                {
                    return string.Empty;
                }
                return updatedAt.ToLocalTime().ToString("yyyy-M-d", CultureInfo.CurrentCulture);
            }
        }

        public string CollectionCommentPreview
        {
            get
            {
                var comment = (CollectionComment ?? string.Empty).Trim();
                var textElements = StringInfo.ParseCombiningCharacters(comment);
                return textElements.Length > 30 ? comment.Substring(0, textElements[30]) + "…" : comment;
            }
        }

        // override object.Equals
        public override bool Equals(object obj)
        {
            if (obj == null || GetType() != obj.GetType())
            {
                return false;
            }

            SubjectBaseE s = (SubjectBaseE)obj;
            return SubjectId == s.SubjectId &&
                   Subject.EqualsExT(s.Subject) &&
                   CollectionRating == s.CollectionRating &&
                   CollectionUpdatedAt.EqualsExT(s.CollectionUpdatedAt) &&
                   CollectionComment.EqualsExT(s.CollectionComment);
        }

        // override object.GetHashCode
        public override int GetHashCode()
        {
            return SubjectId;
        }
    }
}

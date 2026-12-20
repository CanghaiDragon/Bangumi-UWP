using System;

using System.Collections.Generic;

namespace Bangumi.Api.Models
{
    public class PublicTimelineEntry
    {
        public string Id { get; set; }
        public string TimelineId { get; set; }
        public string DeleteUrl { get; set; }
        public string AuthorUserId { get; set; }
        public bool CanDelete { get; set; }
        public string LikeMainId { get; set; }
        public string LikeRelatedId { get; set; }
        public int LikeType { get; set; } = 40;
        public string Date { get; set; }
        public bool ShowDateHeader { get; set; }
        public string UserName { get; set; }
        public string UserUrl { get; set; }
        public string FriendUserName { get; set; }
        public string FriendUserUrl { get; set; }
        public string FriendUserLeadingSpace => string.IsNullOrWhiteSpace(FriendUserName) ? string.Empty : " ";
        public string FriendUserTrailingSpace => string.IsNullOrWhiteSpace(FriendUserName) ? string.Empty : " ";
        public string EpisodeLeadingSpace => string.IsNullOrWhiteSpace(FriendUserName) && !string.IsNullOrWhiteSpace(EpisodeText) ? " " : string.Empty;
        public string EpisodeTrailingSpace => !string.IsNullOrWhiteSpace(EpisodeText) ||
            (string.IsNullOrWhiteSpace(FriendUserName) && !string.IsNullOrWhiteSpace(SupplementalText)) ? " " : string.Empty;
        public string AvatarUrl { get; set; }
        public string ActivityText { get; set; }
        public string EpisodeText { get; set; }
        public string ItemsText { get; set; }
        public List<PublicTimelineSubject> Subjects { get; set; } = new List<PublicTimelineSubject>();
        public List<PublicTimelineTarget> Targets { get; set; } = new List<PublicTimelineTarget>();
        public string SupplementalText { get; set; }
        public string SubjectText { get; set; }
        public string SubjectUrl { get; set; }
        public string SubjectId { get; set; }
        public int? Rating { get; set; }
        public string RatingText => Rating?.ToString() ?? string.Empty;
        public string Comment { get; set; }
        public string ReplyContent { get; set; }
        public string ReplyCount { get; set; }
        public string ReplyButtonText { get; set; }
        public string ReplyUrl { get; set; }
        public bool CanReply { get; set; }
        public bool CanViewReplies { get; set; }
        public bool CanOpenStatus => Uri.TryCreate(ReplyUrl, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps && string.Equals(uri.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase) &&
            System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath, @"^/user/[^/]+/timeline/status/[0-9]+/?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        public bool CanLike { get; set; }
        public bool ShowAvatar { get; set; } = true;
        public bool ShowSubjectCard { get; set; }
        public List<PublicTimelineReaction> Reactions { get; set; } = new List<PublicTimelineReaction>();
        public string TimeText { get; set; }
    }

    public class TimelineStatusDetail
    {
        public PublicTimelineEntry Entry { get; set; }
        public List<PublicTimelineReply> Replies { get; set; } = new List<PublicTimelineReply>();
    }

    public class PublicTimelineSubject
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Url { get; set; }
    }

    public class PublicTimelineTarget
    {
        public string Kind { get; set; }
        public int Id { get; set; }
        public string Name { get; set; }
    }

    public class PublicTimelineReply
    {
        public string UserId { get; set; }
        public string UserName { get; set; }
        public string Content { get; set; }
    }

    public class PublicTimelineReaction
    {
        public int LikeType { get; set; } = 40;
        public string MainId { get; set; }
        public string RelatedId { get; set; }
        public string Value { get; set; }
        public int Total { get; set; }
        public bool IsSelected { get; set; }
        public bool CanInteract { get; set; }
        public int EmojiIndex { get; set; }
        public string EmojiGlyph { get; set; }
    }
}

using System.Collections.Generic;

namespace Bangumi.Api.Models
{
    /// <summary>用户日志列表中的一条概览信息。</summary>
    public sealed class UserBlogEntry
    {
        public int Id { get; set; }
        public string Title { get; set; }
        public string Time { get; set; }
        public string Summary { get; set; }
        public string Replies { get; set; }
        public string RelatedSubject { get; set; }
    }

    /// <summary>用户日志详情中的正文概览。</summary>
    public sealed class UserBlogDetail
    {
        public int Id { get; set; }
        public string Title { get; set; }
        public string Author { get; set; }
        public string Time { get; set; }
        public string ContentHtml { get; set; }
        public string FormHash { get; set; }
        public bool CanInteract { get; set; }
        public BlogReplyEntry ArticleReaction { get; set; }
        public List<string> ImageUrls { get; set; } = new List<string>();
        public List<BlogRelatedSubject> RelatedSubjects { get; set; } = new List<BlogRelatedSubject>();
        public List<BlogReplyEntry> Replies { get; set; } = new List<BlogReplyEntry>();
    }

    public sealed class BlogRelatedSubject
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ImageUrl { get; set; }
    }

    public sealed class BlogReplyEntry
    {
        public string Id { get; set; }
        public string UserId { get; set; }
        public string UserName { get; set; }
        public string AvatarUrl { get; set; }
        public string Time { get; set; }
        public string Content { get; set; }
        public bool CanInteract { get; set; }
        public string DeleteUrl { get; set; }
        public bool CanManage { get; set; }
        public bool CanReact { get; set; }
        public string LikeMainId { get; set; }
        public string LikeRelatedId { get; set; }
        public int LikeType { get; set; }
        public bool IsSubReply { get; set; }
        public string ReplyRelatedId { get; set; }
        public string ReplySubUserId { get; set; }
        public string ReplyPostUserId { get; set; }
        public bool CanReply { get; set; }
        public List<PublicTimelineReaction> Reactions { get; set; } = new List<PublicTimelineReaction>();
    }
}

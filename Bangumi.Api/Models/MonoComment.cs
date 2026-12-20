using System.Collections.Generic;

namespace Bangumi.Api.Models
{
    public sealed class MonoComment
    {
        public string Id { get; set; }
        public string UserId { get; set; }
        public string DeleteUrl { get; set; }
        public bool CanManage { get; set; }
        public string UserName { get; set; }
        public string AvatarUrl { get; set; }
        public string Time { get; set; }
        public string Content { get; set; }
        public List<MonoComment> Replies { get; set; } = new List<MonoComment>();
        public string ReplyText => string.Join("\n", Replies.ConvertAll(reply =>
            (string.IsNullOrWhiteSpace(reply.UserName) ? "用户" : reply.UserName) + "：" + reply.Content));
    }
}

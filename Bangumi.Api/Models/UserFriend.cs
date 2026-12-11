namespace Bangumi.Api.Models
{
    /// <summary>好友列表中的公开用户资料。</summary>
    public sealed class UserFriend
    {
        public string UserId { get; set; }
        public string UserName { get; set; }
        public string Avatar { get; set; }
    }
}

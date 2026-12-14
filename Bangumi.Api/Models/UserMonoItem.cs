namespace Bangumi.Api.Models
{
    public sealed class UserMonoItem
    {
        public int Id { get; set; }
        public bool IsCharacter { get; set; }
        public string Name { get; set; }
        public string ImageUrl { get; set; }
    }
}

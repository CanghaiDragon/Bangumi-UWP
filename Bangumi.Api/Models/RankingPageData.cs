using System.Collections.Generic;

namespace Bangumi.Api.Models
{
    public sealed class RankingItem
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string OriginalName { get; set; }
        public string Image { get; set; }
        public string Rank { get; set; }
        public string Score { get; set; }
        public string RatingCount { get; set; }
        public string Description { get; set; }
    }

    public sealed class RankingPageData
    {
        public List<RankingItem> Items { get; set; } = new List<RankingItem>();
        public bool HasMore { get; set; }
    }
}

using System.Collections.Generic;

namespace Bangumi.Api.Models
{
    public sealed class UserProfileHtml
    {
        public string Introduction { get; set; } = string.Empty;
        public string IntroductionHtml { get; set; } = string.Empty;
        public List<UserProfileStats> Statistics { get; set; } = new List<UserProfileStats>();
    }

    public sealed class UserProfileStats
    {
        public string Type { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string Total { get; set; } = string.Empty;
        public string Completed { get; set; } = string.Empty;
        public string CompletionRate { get; set; } = string.Empty;
        public string Average { get; set; } = string.Empty;
        public string StandardDeviation { get; set; } = string.Empty;
        public string Scored { get; set; } = string.Empty;
        public Dictionary<int, int> RatingDistribution { get; set; } = new Dictionary<int, int>();
    }
}

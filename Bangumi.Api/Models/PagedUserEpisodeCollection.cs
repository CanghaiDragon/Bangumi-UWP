using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Bangumi.Api.Models
{
    public class PagedUserEpisodeCollection
    {
        [JsonPropertyName("total")]
        public int? Total { get; set; }

        [JsonPropertyName("limit")]
        public int? Limit { get; set; }

        [JsonPropertyName("offset")]
        public int? Offset { get; set; }

        [JsonPropertyName("data")]
        public List<UserEpisodeCollection> Data { get; set; }
    }

    public class UserEpisodeCollection
    {
        [JsonPropertyName("episode")]
        public UserEpisode Episode { get; set; }

        [JsonPropertyName("type")]
        public int? Type { get; set; }
    }

    public class UserEpisode
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }
    }
}

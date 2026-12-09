using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Bangumi.Api.Models
{
    public class PagedUserCollection
    {
        [JsonPropertyName("total")]
        public int Total { get; set; }
        [JsonPropertyName("limit")]
        public int Limit { get; set; }
        [JsonPropertyName("offset")]
        public int Offset { get; set; }
        [JsonPropertyName("data")]
        public List<UserSubjectCollection> Data { get; set; }
    }
}

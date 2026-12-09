using System.Text.Json.Serialization;
using System.Collections.Generic;

namespace Bangumi.Api.Models
{
    public class UserSubjectCollection
    {
        [JsonPropertyName("subject_id")]
        public int SubjectId { get; set; }
        [JsonPropertyName("type")]
        public int Type { get; set; }
        [JsonPropertyName("rate")]
        public int Rating { get; set; }
        [JsonPropertyName("updated_at")]
        public string UpdatedAt { get; set; }
        [JsonPropertyName("comment")]
        public string Comment { get; set; }
        [JsonPropertyName("tags")]
        public List<string> Tags { get; set; }
        [JsonPropertyName("subject")]
        public SubjectBase Subject { get; set; }
    }
}

using System.Text.Json.Serialization;

namespace Bangumi.Api.Models
{
    public sealed class SubjectRelation
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("type")] public int Type { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("name_cn")] public string NameCn { get; set; }
        [JsonPropertyName("images")] public Images Images { get; set; }
        [JsonPropertyName("relation")] public string Relation { get; set; }
        public string DisplayName => string.IsNullOrWhiteSpace(NameCn) ? Name : NameCn;
        public string Image => Images?.Grid ?? Images?.Small ?? Images?.Common;
    }
}

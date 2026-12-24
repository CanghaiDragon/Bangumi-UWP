using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bangumi.Api.Models
{
    public sealed class MonoDetail
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("summary")] public string Summary { get; set; }
        [JsonPropertyName("images")] public Images Images { get; set; }
        [JsonPropertyName("infobox")] public JsonElement Infobox { get; set; }
    }

    public sealed class MonoRelatedSubject
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("name_cn")] public string NameCn { get; set; }
        [JsonPropertyName("staff")] public string Staff { get; set; }
        [JsonPropertyName("image")] public string Image { get; set; }
        public string DisplayName => string.IsNullOrWhiteSpace(NameCn) ? Name : NameCn;
    }

    public sealed class MonoSubjectPage
    {
        public List<MonoRelatedSubject> Items { get; set; } = new List<MonoRelatedSubject>();
        public bool HasMore { get; set; }
        public bool FromWebsite { get; set; }
    }

    public sealed class MonoRelatedPerson
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("images")] public Images Images { get; set; }
        [JsonPropertyName("subject_name")] public string SubjectName { get; set; }
        [JsonPropertyName("subject_name_cn")] public string SubjectNameCn { get; set; }
        [JsonPropertyName("staff")] public string Staff { get; set; }
        public string Image => Images?.Grid ?? Images?.Small;
        public string Context => string.IsNullOrWhiteSpace(SubjectNameCn) ? SubjectName : SubjectNameCn;
    }
}

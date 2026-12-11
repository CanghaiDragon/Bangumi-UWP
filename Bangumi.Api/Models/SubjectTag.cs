using System.Text.Json.Serialization;
using System;

namespace Bangumi.Api.Models
{
    /// <summary>
    /// 条目公共标签及其使用数量。
    /// </summary>
    public class SubjectTag
    {
        [JsonPropertyName("name")]
        public string Name { get; set; }

        [JsonPropertyName("count")]
        public int Count { get; set; }

        [JsonPropertyName("total_count")]
        public int TotalCount { get; set; }

        public override bool Equals(object obj)
        {
            return obj is SubjectTag other &&
                   string.Equals(Name, other.Name, StringComparison.Ordinal) &&
                   Count == other.Count &&
                   TotalCount == other.TotalCount;
        }

        public override int GetHashCode()
        {
            return (Name?.GetHashCode() ?? 0) ^ Count.GetHashCode() ^ TotalCount.GetHashCode();
        }
    }
}

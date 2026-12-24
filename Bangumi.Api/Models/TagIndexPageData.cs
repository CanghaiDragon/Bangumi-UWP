using System.Collections.Generic;

namespace Bangumi.Api.Models
{
    public sealed class TagIndexItem
    {
        public string Name { get; set; }
        public string Count { get; set; }
    }

    public sealed class TagIndexPageData
    {
        public List<TagIndexItem> Items { get; set; } = new List<TagIndexItem>();
        public bool HasMore { get; set; }
    }
}

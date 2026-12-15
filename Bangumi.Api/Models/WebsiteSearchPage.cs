using System.Collections.Generic;

namespace Bangumi.Api.Models
{
    public sealed class WebsiteSearchItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ImageUrl { get; set; }
        public string Description { get; set; }
        public bool IsCharacter { get; set; }
    }

    public sealed class WebsiteSearchPage
    {
        public List<WebsiteSearchItem> Items { get; set; } = new List<WebsiteSearchItem>();
        public bool HasMore { get; set; }
    }
}

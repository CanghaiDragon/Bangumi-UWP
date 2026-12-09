using System.Collections.Generic;

namespace Bangumi.Api.Services
{
    /// <summary>HTTP response returned by an application-selected transport.</summary>
    public sealed class ApiTransportResponse
    {
        public int StatusCode { get; set; }
        public IDictionary<string, string> Headers { get; set; }
        public byte[] Body { get; set; }
    }
}

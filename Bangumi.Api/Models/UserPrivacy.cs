using System.Text.Json.Serialization;

namespace Bangumi.Api.Models
{
    /// <summary>
    /// Bangumi account privacy preferences returned by the private website API.
    /// </summary>
    public class UserPrivacy
    {
        [JsonPropertyName("preferences")]
        public UserPreferences Preferences { get; set; }
    }

    public class UserPreferences
    {
        [JsonPropertyName("showNsfwSubject")]
        public bool ShowNsfwSubject { get; set; }

        [JsonPropertyName("canSetNsfwSubject")]
        public bool CanSetNsfwSubject { get; set; }

        [JsonPropertyName("allowNsfw")]
        public bool AllowNsfw { get; set; }
    }

    internal class UpdateNsfwPreferenceRequest
    {
        [JsonPropertyName("preferences")]
        public NsfwPreferenceUpdate Preferences { get; set; }
    }

    internal class NsfwPreferenceUpdate
    {
        [JsonPropertyName("showNsfwSubject")]
        public bool ShowNsfwSubject { get; set; }
    }
}

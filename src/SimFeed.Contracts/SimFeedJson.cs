using System.Text.Json;
using System.Text.Json.Serialization;

namespace SimFeed.Contracts
{
    public static class SimFeedJson
    {
        /// <summary>The JSON format of the API: camelCase names, and enums as camelCase words.</summary>
        public static readonly JsonSerializerOptions Options = Configure(new JsonSerializerOptions());

        public static JsonSerializerOptions Configure(JsonSerializerOptions o)
        {
            o.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            o.PropertyNameCaseInsensitive = true;
            o.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
            return o;
        }
    }
}

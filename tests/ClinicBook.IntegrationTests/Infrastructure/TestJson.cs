using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClinicBook.IntegrationTests.Infrastructure;

/// <summary>Same JSON settings as the API: camelCase and enums as strings ("Monday").</summary>
internal static class TestJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
}

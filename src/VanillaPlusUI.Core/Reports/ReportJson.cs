using System.Text.Json;
using System.Text.Json.Serialization;

namespace VanillaPlusUI.Core.Reports;

/// <summary>
///     Writes what the mod reports as JSON on one line.
/// </summary>
internal static class ReportJson
{
    private static readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>
    ///     Returns <paramref name="report"/> as JSON, without the properties that are
    ///     <see langword="null"/>.
    /// </summary>
    public static string Write<T>(T report)
    {
        return JsonSerializer.Serialize(report, options);
    }
}

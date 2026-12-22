using System.Text.Json;
using Doorking.Core.Models;

namespace Doorking.Core.Network;

internal static class ApiErrorReader
{
    internal static ApiErrorResponse? Parse(ReadOnlySpan<byte> utf8Json = default, string? text = null)
    {
        try
        {
            var type = DoorkingJsonContext.Default.ApiErrorResponse;
            if (!utf8Json.IsEmpty)
            {
                return JsonSerializer.Deserialize(utf8Json, type);
            }

            return string.IsNullOrWhiteSpace(text) ? null : JsonSerializer.Deserialize(text, type);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

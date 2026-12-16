using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Kafe2.Infrastructure.Persistence;

public readonly record struct RoutePoint(decimal Latitude, decimal Longitude)
{
    internal bool IsValid => Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180;
}
public enum RouteMode { Walking, Driving }
public enum RouteResultStatus { Disabled, Invalid, Available, NoRoute, QuotaOrDenied, Unavailable }
public sealed record RouteResult(RouteResultStatus Status, int? DistanceMetres = null, TimeSpan? Duration = null);
public interface IRouteLookup
{
    Task<RouteResult> FindAsync(RoutePoint origin, RoutePoint destination, RouteMode mode, CancellationToken ct = default);
}

/// <summary>Reads distance and duration only, using an externally supplied API key. Disabled by default.</summary>
public sealed class GoogleRouteConnector(HttpClient http, string? apiKey = null, bool enabled = false) : IRouteLookup
{
    internal const string Endpoint = "https://routes.googleapis.com/directions/v2:computeRoutes";
    public async Task<RouteResult> FindAsync(RoutePoint origin, RoutePoint destination, RouteMode mode, CancellationToken ct = default)
    {
        if (!enabled) return new(RouteResultStatus.Disabled);
        if (!origin.IsValid || !destination.IsValid || !Enum.IsDefined(mode)) return new(RouteResultStatus.Invalid);
        if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length < 10 || apiKey.Length > 120 ||
            apiKey.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            return new(RouteResultStatus.Disabled);
        static object Waypoint(RoutePoint x) => new { location = new { latLng = new { latitude = x.Latitude, longitude = x.Longitude } } };
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) {
            Content = JsonContent.Create(new { origin = Waypoint(origin), destination = Waypoint(destination),
                travelMode = mode is RouteMode.Walking ? "WALK" : "DRIVE" })
        };
        request.Headers.Add("X-Goog-Api-Key", apiKey);
        request.Headers.Add("X-Goog-FieldMask", "routes.distanceMeters,routes.duration");
        try
        {
            // Always avoid reading error bodies; they can contain request-specific data.
            using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (reply.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests)
                return new(RouteResultStatus.QuotaOrDenied);
            if (!reply.IsSuccessStatusCode || reply.Content.Headers.ContentLength is > 16384)
                return new(RouteResultStatus.Unavailable);
            await using var stream = await reply.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream(4096);
            var chunk = new byte[2048];
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(), ct)) > 0)
            {
                if (buffer.Length + read > 16384) return new(RouteResultStatus.Unavailable);
                buffer.Write(chunk, 0, read);
            }
            using var json = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), new JsonDocumentOptions { MaxDepth = 8 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _))
                return new(RouteResultStatus.Unavailable);
            if (!root.TryGetProperty("routes", out var routes)) return new(RouteResultStatus.NoRoute);
            if (routes.ValueKind != JsonValueKind.Array) return new(RouteResultStatus.Unavailable);
            if (routes.GetArrayLength() == 0) return new(RouteResultStatus.NoRoute);
            var first = routes[0];
            if (first.ValueKind != JsonValueKind.Object || !first.TryGetProperty("distanceMeters", out var d) ||
                d.ValueKind != JsonValueKind.Number || !d.TryGetInt32(out var distance) || distance < 0 ||
                !first.TryGetProperty("duration", out var time) || time.ValueKind != JsonValueKind.String ||
                time.GetString() is not { Length: > 1 } token || token[^1] != 's' ||
                !decimal.TryParse(token.AsSpan(0, token.Length - 1), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var seconds) || seconds is < 0 or > 604800)
                return new(RouteResultStatus.Unavailable);
            return new(RouteResultStatus.Available, distance, TimeSpan.FromSeconds((double)seconds));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException ||
                                  e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return new(RouteResultStatus.Unavailable);
        }
    }
}

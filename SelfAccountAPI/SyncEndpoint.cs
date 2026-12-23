using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace SelfAccountAPI;

internal static class SyncEndpoint
{
    public static async Task<IResult> HandleAsync(
        HttpContext context,
        ApiToken apiToken,
        SyncService syncService,
        CancellationToken cancellationToken)
    {
        if (!apiToken.Matches(context.Request.Headers["X-Sync-Token"]))
        {
            return Error(StatusCodes.Status401Unauthorized, "unauthorized");
        }

        if (!HasJsonContentType(context.Request.ContentType))
        {
            return Error(StatusCodes.Status400BadRequest, "Content-Type must be application/json.");
        }

        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(
                context.Request.Body,
                cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            return Error(StatusCodes.Status400BadRequest, "Malformed JSON body.");
        }
        catch (BadHttpRequestException exception)
            when (exception.StatusCode == StatusCodes.Status400BadRequest)
        {
            return Error(StatusCodes.Status400BadRequest, "Malformed JSON body.");
        }

        using (document)
        {
            if (!SyncRequestParser.TryParse(
                    document.RootElement,
                    out var request,
                    out var error))
            {
                return Error(StatusCodes.Status400BadRequest, error ?? "Invalid sync request.");
            }

            var response = await syncService.ProcessAsync(
                request!,
                cancellationToken);

            return Results.Json(
                response,
                JsonDefaults.Options,
                contentType: "application/json; charset=utf-8");
        }
    }

    private static bool HasJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var mediaType = contentType.Split(';', 2)[0].Trim();
        return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase);
    }

    private static IResult Error(int statusCode, string message)
    {
        return Results.Json(
            new ErrorResponse(message),
            JsonDefaults.Options,
            contentType: "application/json; charset=utf-8",
            statusCode: statusCode);
    }
}

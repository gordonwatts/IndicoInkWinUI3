using System.Net;
using System.Text.Json;

namespace IndicoInk.Core;

public enum IndicoFailureChoice { Cancel, Retry, TryAI }

public static class IndicoImport
{
    // Only failures of the Indico lookup belong here. A failed AI request
    // must not offer another fallback or suppress the original AI error.
    public static async Task<Conference> Load(
        Func<Task<Conference>> lookup,
        Func<string, Task<IndicoFailureChoice>> choose,
        Func<Task<Conference>> extract,
        CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await lookup();
            }
            catch (Exception error) when (Reason(error) is string reason)
            {
                ct.ThrowIfCancellationRequested();
                var choice = await choose(reason);
                ct.ThrowIfCancellationRequested();
                switch (choice)
                {
                    case IndicoFailureChoice.Retry:
                        continue;
                    case IndicoFailureChoice.TryAI:
                        return await extract();
                    default:
                        throw new OperationCanceledException();
                }
            }
        }
    }

    private static string? Reason(Exception error) => error switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.BadRequest } =>
            "The server rejected the request (HTTP 400, Bad Request).",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } =>
            "The server couldn’t find the agenda (HTTP 404, Not Found).",
        HttpRequestException { StatusCode: HttpStatusCode.MethodNotAllowed } =>
            "The server doesn’t allow this type of request (HTTP 405, Method Not Allowed).",
        JsonException => "The server returned a response that wasn’t valid JSON.",
        InvalidDataException invalid => invalid.Message,
        _ => null,
    };
}

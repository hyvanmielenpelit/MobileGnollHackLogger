using System.Collections.Concurrent;
using System.Net;

namespace MobileGnollHackLogger.Tests.Helpers;

/// <summary>
/// Stands in for Discord: records every request, with each part of a multipart body read out, and answers with the
/// scripted responses in order, then with 204.
/// </summary>
public sealed class RecordingHttpHandler : HttpMessageHandler
{
    /// <summary>One part of a recorded multipart body.</summary>
    public sealed record Part(string? Name, string? FileName, string? ContentType, byte[] Content)
    {
        public string Text => System.Text.Encoding.UTF8.GetString(Content);
    }

    public sealed record RecordedRequest(HttpMethod Method, Uri? Uri, IReadOnlyList<Part> Parts);

    private readonly ConcurrentQueue<Func<HttpResponseMessage>> _responses = new();

    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

    public void Enqueue(Func<HttpResponseMessage> response) => _responses.Enqueue(response);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var parts = new List<Part>();
        if (request.Content is MultipartContent multipart)
        {
            foreach (HttpContent part in multipart)
            {
                var disposition = part.Headers.ContentDisposition;
                parts.Add(new Part(disposition?.Name?.Trim('"'), disposition?.FileName?.Trim('"'),
                    part.Headers.ContentType?.MediaType, await part.ReadAsByteArrayAsync(cancellationToken)));
            }
        }
        Requests.Enqueue(new RecordedRequest(request.Method, request.RequestUri, parts));

        return _responses.TryDequeue(out var next) ? next() : new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    /// <summary>Handlers the client factory retires are disposed; this one keeps recording.</summary>
    protected override void Dispose(bool disposing)
    {
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Trackberry.Tests.Support;

/// <summary>A request as the fake server saw it (copied: the real one is reused across retries).</summary>
public sealed record SeenRequest(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers, string? Body)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

/// <summary>
/// The innermost handler of the tests: answers each request with the next scripted answer,
/// and records what it was sent. No network.
/// </summary>
public sealed class FakeHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _answers = new();

    public List<SeenRequest> Requests { get; } = new();

    public FakeHandler Answer(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        _answers.Enqueue((request, _) => Task.FromResult(answer(request)));
        return this;
    }

    public FakeHandler AnswerAsync(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
    {
        _answers.Enqueue(answer);
        return this;
    }

    public FakeHandler Json(HttpStatusCode status, string json, Action<HttpResponseMessage>? configure = null) =>
        Answer(_ =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            response.Headers.TryAddWithoutValidation("X-Request-Id", $"req_{Requests.Count}");
            configure?.Invoke(response);
            return response;
        });

    public FakeHandler Error(HttpStatusCode status, string type, string code, string message = "Something is wrong", string? param = null, Action<HttpResponseMessage>? configure = null) =>
        Json(status, Errors.Body(type, code, message, param), configure);

    public FakeHandler Throw(Exception exception) => Answer(_ => throw exception);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers)
            headers[header.Key] = string.Join(", ", header.Value);
        string? body = null;
        if (request.Content != null)
        {
            foreach (var header in request.Content.Headers)
                headers[header.Key] = string.Join(", ", header.Value);
            body = await request.Content.ReadAsStringAsync(cancellationToken);
        }
        Requests.Add(new SeenRequest(request.Method, request.RequestUri!, headers, body));

        if (_answers.Count == 0)
            throw new InvalidOperationException($"No answer scripted for request #{Requests.Count}: {request.Method} {request.RequestUri}");
        var response = await _answers.Dequeue()(request, cancellationToken);
        response.RequestMessage = request;
        return response;
    }
}

public static class Errors
{
    public static string Body(string type, string code, string message, string? param = null) =>
        System.Text.Json.JsonSerializer.Serialize(new { error = new { type, code, message, param } });
}

/// <summary>Builds clients over a <see cref="FakeHandler"/> whose waits are recorded, not slept.</summary>
public static class Clients
{
    public const string Token = "tb_0000000000000000000000000000000000000000";

    public static TrackberryClient Make(FakeHandler fake, List<TimeSpan>? delays = null, Action<TrackberryOptions>? configure = null, double jitter = 0.5)
    {
        var options = new TrackberryOptions { ApiToken = Token, HttpMessageHandler = fake };
        configure?.Invoke(options);
        return new TrackberryClient(options, retries =>
        {
            retries.Delay = (wait, _) =>
            {
                delays?.Add(wait);
                return Task.CompletedTask;
            };
            retries.Random = () => jitter;
        });
    }

    public static void RetryAfter(HttpResponseMessage response, int seconds) =>
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
}

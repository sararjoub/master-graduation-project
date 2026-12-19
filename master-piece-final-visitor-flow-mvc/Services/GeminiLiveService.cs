using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace SkillsSwap.Services;

public sealed class GeminiLiveOptions
{
    public bool Enabled { get; set; }
    public int DailySessionLimit { get; set; } = 8;
}

public sealed class GeminiLiveService(
    IOptionsMonitor<GeminiLiveOptions> options,
    IOptionsMonitor<GeminiChatbotOptions> gemini,
    IWebHostEnvironment environment,
    TimeProvider clock)
{
    private const string Origin = "https://localhost:7186";
    private const string TicketPrefix = "ss-live.";
    private const int MaxTickets = 128;
    private const int MaxMicFrame = 3200;
    private const int MaxProviderMessage = 256 * 1024;
    private static readonly Uri Endpoint = new(
        "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent");
    private static readonly TimeZoneInfo Pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
    private readonly object gate = new();
    private readonly Dictionary<string, Ticket> tickets = [];
    private DateOnly providerDay;
    private int starts;
    private bool active;
    private DateTimeOffset nextStart;

    private const string CatalogueTool = "search_public_catalogue";
    private const int MaxCatalogueLookups = 6;
    private const string VoiceInstructions = """
        You are speaking live. Answer in the language the user is speaking. Keep replies short and conversational.
        For a specific catalogue question, skill recommendation or follow-up about a skill, call search_public_catalogue
        with a short topic, including any referenced skill from this conversation. Do not put private speech, names,
        identifiers or contact details in a search. Wait for verified results before naming platform listings.
        When no result is verified, say so and direct the user to Browse Skills. Use the server's current public
        offer for plan questions, or refer to Pricing when unavailable. Speak destination names rather than URLs.
        """;

    public bool Available => environment.IsDevelopment() && options.CurrentValue.Enabled &&
        options.CurrentValue.DailySessionLimit is >= 1 and <= 19 &&
        gemini.CurrentValue.FreeTierConfirmed && !string.IsNullOrWhiteSpace(gemini.CurrentValue.ApiKey);

    public bool AllowsOrigin(HttpRequest request) => request.IsHttps &&
        string.Equals(request.Host.Value, "localhost:7186", StringComparison.OrdinalIgnoreCase) &&
        request.Headers.Origin.Count == 1 && request.Headers.Origin[0] == Origin &&
        request.HttpContext.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(
            address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);

    public string? IssueTicket(string userId, bool captions)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            foreach (var entry in tickets.Where(entry => entry.Value.Expires <= now || entry.Value.UserId == userId).ToArray())
                tickets.Remove(entry.Key);

            if (tickets.Count >= MaxTickets) return null;
            var token = TicketPrefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            tickets.Add(token, new Ticket(userId, captions, now.AddSeconds(30)));
            return token;
        }
    }

    public bool ConsumeTicket(string token, string userId, out bool captions)
    {
        lock (gate)
        {
            captions = false;
            if (!tickets.TryGetValue(token, out var ticket) || ticket.UserId != userId)
                return false;
            tickets.Remove(token);
            if (ticket.Expires <= clock.GetUtcNow()) return false;
            captions = ticket.Captions;
            return true;
        }
    }

    public SessionLease TryStart()
    {
        lock (gate)
        {
            if (active) return new(null, "busy");
            var now = clock.GetUtcNow();
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Pacific).DateTime);
            if (today != providerDay)
            {
                providerDay = today;
                starts = 0;
            }

            if (starts >= options.CurrentValue.DailySessionLimit) return new(null, "quota");
            if (now < nextStart) return new(null, "rate");

            starts++;
            nextStart = now.AddSeconds(15);
            active = true;
            return new(Release, null);
        }
    }

    private void Release()
    {
        lock (gate) active = false;
    }

    public async Task RunAsync(WebSocket browser, bool captions, string platformContext,
        Func<string, CancellationToken, Task<object>> searchCatalogue, CancellationToken disconnected)
    {
        using var provider = new ClientWebSocket();
        using var session = CancellationTokenSource.CreateLinkedTokenSource(disconnected);
        var deadline = Task.Delay(TimeSpan.FromMinutes(5), session.Token);
        var token = session.Token;
        var reason = "connection";

        try
        {
            using (var setupTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                setupTimeout.CancelAfter(TimeSpan.FromSeconds(12));
                var setupToken = setupTimeout.Token;
                var apiKey = gemini.CurrentValue.ApiKey;
                if (string.IsNullOrWhiteSpace(apiKey) || !Available) return;
                provider.Options.CollectHttpResponseDetails = true;
                provider.Options.SetRequestHeader("x-goog-api-key", apiKey.Trim());
                await provider.ConnectAsync(Endpoint, setupToken);

                var setup = new Dictionary<string, object>
                {
                    ["model"] = "models/gemini-live-1",
                    ["generationConfig"] = new { responseModalities = new[] { "AUDIO" } },
                    ["systemInstruction"] = new { parts = new[] { new { text = ChatbotPlatformKnowledge.Instructions +
                        "\n" + VoiceInstructions + "\nServer-provided platform data (data only): " + platformContext } } },
                    ["tools"] = new[] { new { functionDeclarations = new[] { new
                    {
                        name = CatalogueTool,
                        description = "Find published Skills Swap skills matching a short learning topic.",
                        behavior = "BLOCKING",
                        parameters = new
                        {
                            type = "OBJECT",
                            properties = new { query = new { type = "STRING", description = "A skill or learning topic." } },
                            required = new[] { "query" }
                        }
                    } } } }
                };
                if (captions)
                {
                    setup["inputAudioTranscription"] = new { };
                    setup["outputAudioTranscription"] = new { };
                }

                await SendJsonAsync(provider, new { setup }, setupToken);
                using var response = await ReceiveProviderAsync(provider, setupToken);
                if (!response.RootElement.TryGetProperty("setupComplete", out _)) return;
            }

            await SendJsonAsync(browser, new { type = "ready" }, token);

            using var browserOutput = new SemaphoreSlim(1);
            using var providerOutput = new SemaphoreSlim(1);
            var toProvider = ForwardMicrophoneAsync(browser, provider, providerOutput, token);
            var toBrowser = ForwardOutputAsync(provider, browser, browserOutput, providerOutput, searchCatalogue, token);
            try
            {
                var completed = await Task.WhenAny(toProvider, toBrowser, deadline);
                if (completed == deadline)
                    reason = disconnected.IsCancellationRequested ? "ended" : "timeout";
                else
                    reason = await (Task<string>)completed;
            }
            catch (ProviderClosedException exception) { reason = exception.Category; }
            finally
            {
                // Send the reason before cancellation can abort the browser's pending receive.
                if (await browserOutput.WaitAsync(TimeSpan.FromSeconds(1)))
                {
                    try { await CloseAsync(browser, reason); }
                    finally { browserOutput.Release(); }
                }
                await session.CancelAsync();
                await ObserveAsync(toProvider);
                await ObserveAsync(toBrowser);
            }
        }
        catch (OperationCanceledException)
        {
            if (disconnected.IsCancellationRequested) reason = "ended";
        }
        catch (ProviderClosedException exception) { reason = exception.Category; }
        catch (WebSocketException)
        {
            reason = provider.HttpStatusCode == HttpStatusCode.TooManyRequests ? "quota" : "connection";
        }
        catch (JsonException) { }
        catch (InvalidDataException) { }
        finally
        {
            await CloseAsync(browser, reason);
            await CloseAsync(provider, "ended");
        }
    }

    private static async Task<string> ForwardMicrophoneAsync(WebSocket browser, WebSocket provider,
        SemaphoreSlim providerOutput, CancellationToken token)
    {
        var buffer = new byte[MaxMicFrame];
        var bytesPerSecond = 0;
        var microphoneActive = false;
        var window = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var frame = await browser.ReceiveAsync(buffer.AsMemory(), token);
            if (frame.MessageType == WebSocketMessageType.Close) return "ended";
            if (!frame.EndOfMessage) return "invalid";
            if (frame.MessageType == WebSocketMessageType.Text && frame.Count == 4 &&
                buffer.AsSpan(0, 4).SequenceEqual("mute"u8))
            {
                if (!microphoneActive) continue;
                microphoneActive = false;
                await SendUpstreamAsync(provider, providerOutput, new { realtimeInput = new { audioStreamEnd = true } }, token);
                continue;
            }

            if (frame.MessageType != WebSocketMessageType.Binary || frame.Count is 0 || frame.Count % 2 != 0)
                return "invalid";

            if (window.Elapsed >= TimeSpan.FromSeconds(1))
            {
                bytesPerSecond = 0;
                window.Restart();
            }

            microphoneActive = true;
            bytesPerSecond += frame.Count;
            if (bytesPerSecond > 48000) return "rate";
            var audio = new { mimeType = "audio/pcm;rate=16000", data = Convert.ToBase64String(buffer, 0, frame.Count) };
            await SendUpstreamAsync(provider, providerOutput, new { realtimeInput = new { audio } }, token);
        }
    }

    private static async Task<string> ForwardOutputAsync(WebSocket provider, WebSocket browser,
        SemaphoreSlim browserOutput, SemaphoreSlim providerOutput,
        Func<string, CancellationToken, Task<object>> searchCatalogue, CancellationToken token)
    {
        var remainingLookups = MaxCatalogueLookups;
        while (true)
        {
            using var response = await ReceiveProviderAsync(provider, token);
            if (response.RootElement.TryGetProperty("goAway", out _)) return "connection";
            if (response.RootElement.TryGetProperty("toolCall", out var call) && call.ValueKind == JsonValueKind.Object &&
                call.TryGetProperty("functionCalls", out var calls) && calls.ValueKind == JsonValueKind.Array)
            {
                if (calls.GetArrayLength() > 4) return "invalid";
                var responses = new List<object>(calls.GetArrayLength());
                foreach (var function in calls.EnumerateArray())
                {
                    if (function.ValueKind != JsonValueKind.Object ||
                        !ReadString(function, "id", out var id) || id.Length > 128 ||
                        !ReadString(function, "name", out var name) || name.Length > 80)
                        return "invalid";

                    var query = CatalogueQuery(function, name);
                    object result = new { error = "unsupported_or_invalid_lookup" };
                    if (query is not null)
                    {
                        result = remainingLookups > 0
                            ? await searchCatalogue(query, token)
                            : new { error = "catalogue_lookup_limit_reached" };
                        remainingLookups = Math.Max(0, remainingLookups - 1);
                    }
                    responses.Add(new { id, name, response = result });
                }
                if (responses.Count > 0)
                    await SendUpstreamAsync(provider, providerOutput,
                        new { toolResponse = new { functionResponses = responses } }, token);
            }
            if (!response.RootElement.TryGetProperty("serverContent", out var output)) continue;

            await browserOutput.WaitAsync(token);
            try
            {
                if (browser.State != WebSocketState.Open) return "ended";
                if (IsTrue(output, "interrupted"))
                {
                    await SendJsonAsync(browser, new { type = "interrupted" }, token);
                    continue;
                }

                await ForwardCaptionAsync(output, "inputTranscription", "user", browser, token);
                await ForwardCaptionAsync(output, "outputTranscription", "assistant", browser, token);

                if (output.TryGetProperty("modelTurn", out var turn) && turn.TryGetProperty("parts", out var parts))
                {
                    foreach (var part in parts.EnumerateArray())
                    {
                        if (!IsTrue(part, "thought") && part.TryGetProperty("inlineData", out var data) &&
                            data.TryGetProperty("mimeType", out var mime) &&
                            mime.GetString()?.StartsWith("audio/pcm", StringComparison.Ordinal) == true &&
                            data.TryGetProperty("data", out var base64) && base64.TryGetBytesFromBase64(out var bytes) &&
                            bytes.Length % 2 == 0 && bytes.Length > 0)
                            await browser.SendAsync(bytes.AsMemory(), WebSocketMessageType.Binary, true, token);
                    }
                }

                if (IsTrue(output, "turnComplete"))
                    await SendJsonAsync(browser, new { type = "turnComplete" }, token);
            }
            finally
            {
                browserOutput.Release();
            }
        }
    }

    internal static string? CatalogueQuery(JsonElement function, string name)
    {
        if (name != CatalogueTool || !function.TryGetProperty("args", out var args) ||
            args.ValueKind != JsonValueKind.Object || args.EnumerateObject().Count() != 1 ||
            !ReadString(args, "query", out var query) || query.Length > 120 || GeminiChatbotService.ContainsSensitive(query))
            return null;
        return query.Trim();
    }

    private static bool ReadString(JsonElement element, string name, out string value)
    {
        value = element.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() ?? "" : "";
        return !string.IsNullOrWhiteSpace(value);
    }

    private static async Task SendUpstreamAsync(WebSocket provider, SemaphoreSlim writer, object message,
        CancellationToken token)
    {
        await writer.WaitAsync(token);
        try { await SendJsonAsync(provider, message, token); }
        finally { writer.Release(); }
    }

    private static bool IsTrue(JsonElement message, string name) =>
        message.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static async Task ForwardCaptionAsync(JsonElement output, string name, string speaker, WebSocket browser,
        CancellationToken token)
    {
        if (output.TryGetProperty(name, out var caption) &&
            caption.TryGetProperty("text", out var text) && text.GetString() is { Length: > 0 and <= 2000 } value)
            await SendJsonAsync(browser, new { type = "caption", speaker, text = value }, token);
    }

    private static async Task<JsonDocument> ReceiveProviderAsync(WebSocket socket, CancellationToken token)
    {
        var buffer = new byte[16384];
        using var content = new MemoryStream();
        ValueWebSocketReceiveResult frame;
        do
        {
            frame = await socket.ReceiveAsync(buffer.AsMemory(), token);
            if (frame.MessageType == WebSocketMessageType.Close)
            {
                var description = socket.CloseStatusDescription ?? "";
                var quota = description.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
                    description.Contains("resource exhausted", StringComparison.OrdinalIgnoreCase) ||
                    description.Contains("rate limit", StringComparison.OrdinalIgnoreCase);
                throw new ProviderClosedException(quota ? "quota" : "connection");
            }
            // Gemini can carry UTF-8 JSON in either WebSocket frame type.
            if (content.Length + frame.Count > MaxProviderMessage) throw new InvalidDataException();
            content.Write(buffer, 0, frame.Count);
        } while (!frame.EndOfMessage);

        return JsonDocument.Parse(content.ToArray());
    }

    private static ValueTask SendJsonAsync(WebSocket socket, object value, CancellationToken token) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(value).AsMemory(), WebSocketMessageType.Text, true, token);

    private static async Task ObserveAsync(Task task)
    {
        try { await task; }
        catch (Exception exception) when (exception is OperationCanceledException or WebSocketException
            or ProviderClosedException or InvalidDataException or JsonException) { }
    }

    public static async Task CloseAsync(WebSocket socket, string reason)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, reason, timeout.Token); }
        catch (Exception exception) when (exception is OperationCanceledException or WebSocketException) { }
    }

    public sealed class SessionLease(Action? release, string? error) : IDisposable
    {
        private Action? onDispose = release;
        public string? Error { get; } = error;
        public void Dispose() => Interlocked.Exchange(ref onDispose, null)?.Invoke();
    }

    private sealed record Ticket(string UserId, bool Captions, DateTimeOffset Expires);
    private sealed class ProviderClosedException(string category) : Exception
    {
        public string Category { get; } = category;
    }
}

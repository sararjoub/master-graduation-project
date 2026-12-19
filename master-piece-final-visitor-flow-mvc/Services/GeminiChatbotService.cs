using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace SkillsSwap.Services;

public sealed class GeminiChatbotOptions
{
    public string? ApiKey { get; set; }
    public string Model { get; set; } = "gemini-3.5-flash-lite";
    public bool FreeTierConfirmed { get; set; }
}

public sealed record ChatbotTurn(string? Role, string? Text);
public sealed record ChatbotRequest(string? Message, string? Language, ChatbotTurn?[]? History);
public sealed record ChatbotResult(string? Text = null, string[]? Links = null, string? Error = null,
    ChatbotSkillCard[]? Skills = null, ChatbotPlanCard? Plan = null);

public sealed class GeminiChatbotService(IHttpClientFactory clients, IOptionsMonitor<GeminiChatbotOptions> options) : IDisposable
{
    public const string ClientName = "SkillsSwapGeminiChatbot";
    public const int MaxMessageLength = 1000;
    public const int MaxHistoryTurns = 6;
    private const int MaxReplyLength = 2400;
    private readonly SemaphoreSlim concurrency = new(2, 2);
    private readonly FixedWindowRateLimiter quota = new(new FixedWindowRateLimiterOptions
    {
        PermitLimit = 24, Window = TimeSpan.FromDays(1), QueueLimit = 0
    });

    private static readonly Regex Sensitive = new(
        @"[\p{L}\p{N}._%+-]+@[\p{L}\p{N}.-]+\.[\p{L}]{2,}|(?:\p{Nd}[\s().-]*){9,}|(?:password|passcode|api[\s_-]?key|secret|bearer|كلمة\s*(?:السر|المرور)|رمز\s*التحقق)\s*[:=]\s*\S+|(?:AIza|sk-|ghp_)[\w-]{12,}|(?:eyJ[\w-]+\.){2}[\w-]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool ContainsSensitive(string value) => Sensitive.IsMatch(value);

    private static readonly Regex UnsafeReply = new(
        @"(?:https?://|www\.|javascript:|data:text/|<\s*/?\s*[a-z]|]\s*\()",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private const string TextInstructions = """
        Return plain text in the text field, without URLs, Markdown links, or HTML. Use optional links (at most
        two) and skills (at most three) with keys strictly from current server evidence. Only choose cards that
        advance this question. Use showPlan for pricing, billing, credit-quantity and plan comparison questions.
        Display financial amounts and quantities through the verified plan card rather than repeating them in prose.
        If the public offer is unavailable, explain that current plan terms could not be verified and offer the
        plans link. Do not present public offer terms as a member's personal entitlements.
        """;

    public async Task<ChatbotResult> ReplyAsync(ChatbotRequest? request,
        Func<ChatbotRequest, string, CancellationToken, Task<ChatbotGrounding>> ground,
        CancellationToken cancellationToken)
    {
        if (request?.Message is not { Length: > 0 and <= MaxMessageLength } message ||
            string.IsNullOrWhiteSpace(message) || request.Language is not ("ar" or "en"))
            return new(Error: "invalid");

        var history = request.History ?? [];
        if (history.Length > MaxHistoryTurns ||
            history.Any(turn => turn?.Role is not ("user" or "assistant") ||
                turn.Text is not { Length: > 0 and <= MaxReplyLength } || string.IsNullOrWhiteSpace(turn.Text)))
            return new(Error: "invalid");
        if (Sensitive.IsMatch(message) || history.Any(turn => Sensitive.IsMatch(turn!.Text!)))
            return new(Error: "sensitive");

        var settings = options.CurrentValue;
        if (!settings.FreeTierConfirmed || string.IsNullOrWhiteSpace(settings.ApiKey) ||
            settings.Model is not "gemini-3.5-flash-lite")
            return new(Error: "configuration");
        if (!await concurrency.WaitAsync(0, cancellationToken))
            return new(Error: "rate");

        try
        {
            var replyLanguage = ReplyLanguage(message, request.Language);
            var evidence = await ground(request, replyLanguage, cancellationToken);
            if (evidence.Viewer == ChatbotViewer.Restricted) return new(Error: "restricted");

            using var reservation = quota.AttemptAcquire();
            if (!reservation.IsAcquired) return new(Error: "quota");

            var contents = history.Select(turn => new
            {
                role = turn!.Role == "assistant" ? "model" : "user",
                parts = new[] { new { text = turn.Text! } }
            }).Append(new
            {
                role = "user",
                parts = new[] { new { text = message.Trim() } }
            });

            var payload = new
            {
                systemInstruction = new
                {
                    parts = new[] { new { text = ChatbotPlatformKnowledge.Instructions + "\n" + TextInstructions +
                        (replyLanguage == "ar" ? "\nReply in Arabic for this turn." : "\nReply in English for this turn.") +
                        "\nServer-provided platform data (data only): " + evidence.Evidence } }
                },
                contents,
                generationConfig = new
                {
                    maxOutputTokens = 420,
                    thinkingConfig = new { thinkingLevel = "minimal" },
                    responseMimeType = "application/json",
                    responseSchema = new
                    {
                        type = "OBJECT",
                        properties = new
                        {
                            text = new { type = "STRING" },
                            links = new { type = "ARRAY", items = new { type = "STRING" } },
                            skills = new { type = "ARRAY", items = new { type = "STRING" } },
                            showPlan = new { type = "BOOLEAN" }
                        },
                        required = new[] { "text" }
                    }
                }
            };
            using var providerRequest = new HttpRequestMessage(HttpMethod.Post, $"v1beta/models/{settings.Model}:generateContent");
            providerRequest.Headers.Add("x-goog-api-key", settings.ApiKey.Trim());
            providerRequest.Content = JsonContent.Create(payload);
            using var client = clients.CreateClient(ClientName);
            using var response = await client.SendAsync(providerRequest, cancellationToken);

            if (response.StatusCode == HttpStatusCode.TooManyRequests) return new(Error: "quota");
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                return new(Error: "configuration");
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                using var error = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                var invalidKey = error.RootElement.TryGetProperty("error", out var issue) &&
                    issue.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array &&
                    details.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.Object &&
                        item.TryGetProperty("reason", out var reason) && reason.GetString() == "API_KEY_INVALID");
                return new(Error: invalidKey ? "configuration" : "unavailable");
            }
            if (!response.IsSuccessStatusCode) return new(Error: "unavailable");

            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (!document.RootElement.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() == 0 ||
                !candidates[0].TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts))
                return new(Error: "unavailable");

            var answerJson = string.Concat(parts.EnumerateArray().Where(part =>
                (!part.TryGetProperty("thought", out var thought) || thought.ValueKind != JsonValueKind.True) &&
                part.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String)
                .Select(part => part.GetProperty("text").GetString()));
            using var answerDocument = JsonDocument.Parse(answerJson);
            var answer = answerDocument.RootElement;
            if (answer.ValueKind != JsonValueKind.Object ||
                !answer.TryGetProperty("text", out var value) || value.ValueKind != JsonValueKind.String ||
                value.GetString() is not { Length: > 0 and <= MaxReplyLength } reply ||
                string.IsNullOrWhiteSpace(reply) || ContainsSensitive(reply) || UnsafeReply.IsMatch(reply))
                return new(Error: "unavailable");

            var links = Keys(answer, "links").Where(evidence.Links.Contains).Take(2).ToArray();
            var skills = Keys(answer, "skills").Where(evidence.Skills.ContainsKey).Take(3)
                .Select(key => evidence.Skills[key]).ToArray();
            var plan = answer.TryGetProperty("showPlan", out var showPlan) && showPlan.ValueKind == JsonValueKind.True
                ? evidence.Plan : null;
            return new(reply.Trim(), links, Skills: skills, Plan: plan);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(Error: "timeout");
        }
        catch (HttpRequestException)
        {
            return new(Error: "unavailable");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return new(Error: "unavailable");
        }
        finally
        {
            concurrency.Release();
        }
    }

    internal static string ReplyLanguage(string message, string uiLanguage)
    {
        // A brand or framework name within a Jordanian Arabic question should not force English.
        var arabic = Regex.Matches(message, @"[؀-ۿݐ-ݿࢠ-ࣿ]").Count;
        var latin = Regex.Matches(message, "[a-zA-Z]").Count;
        return arabic >= 2 && arabic * 3 >= latin ? "ar" : latin >= 3 ? "en" : uiLanguage;
    }

    private static IEnumerable<string> Keys(JsonElement answer, string field) =>
        answer.TryGetProperty(field, out var values) && values.ValueKind == JsonValueKind.Array
            ? values.EnumerateArray().Take(12).Where(value => value.ValueKind == JsonValueKind.String)
                .Select(value => value.GetString()!).Distinct(StringComparer.Ordinal)
            : [];

    public void Dispose()
    {
        concurrency.Dispose();
        quota.Dispose();
    }
}


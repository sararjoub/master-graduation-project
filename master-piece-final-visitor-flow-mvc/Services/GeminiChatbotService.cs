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
public sealed record ChatbotRequest(string? Message, string? Language, ChatbotTurn?[]? History, ChatbotTextContext? Context = null);
public sealed record ChatbotCatalogueLink(string Name, string Slug, bool Subcategory);
public sealed record ChatbotResult(string? Text = null, string[]? Links = null, string? Error = null,
    ChatbotSkillCard[]? Skills = null, ChatbotPlanCard? Plan = null, string? Language = null,
    string? Notice = null, ChatbotCatalogueLink[]? Categories = null, ChatbotTextContext? Context = null,
    bool LocalOnly = false);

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
        plans link. Do not present public offer terms as a member's personal entitlements. If a lookup was
        unavailable, say so; if a bounded lookup yields no match, say no match was verified.
        For optional skill cards, skillCopy may translate approved source descriptions. Return a short faithful
        description in the answer language and the same server key. Use existing translated skill and category names
        when given; provide translations in skillCopy fields name and category only for untranslated labels.
        Do not add claims, credentials, requirements, links or private data to a translation. Retain names like C#,
        Git and ASP.NET Core. In Arabic, write Arabic prose even when preserving technical terms. Text must be concise.
        """;

    public async Task<ChatbotResult> ReplyAsync(ChatbotRequest? request,
        Func<ChatbotRequest, string, CancellationToken, Task<ChatbotGrounding>> ground,
        CancellationToken cancellationToken)
    {
        var fallbackLanguage = request?.Language == "ar" ? "ar" : "en";
        var language = ReplyLanguage(request?.Message is { Length: <= MaxMessageLength } input ? input : "", fallbackLanguage);
        if (request?.Message is not { Length: > 0 and <= MaxMessageLength } message || string.IsNullOrWhiteSpace(message))
            return new(Error: "invalid", Language: language);

        var history = request.History ?? [];
        if (history.Length > MaxHistoryTurns ||
            history.Any(turn => turn?.Role is not ("user" or "assistant") ||
                turn.Text is not { Length: > 0 and <= MaxReplyLength } || string.IsNullOrWhiteSpace(turn.Text)) ||
            !ValidContext(request.Context))
            return new(Error: "invalid", Language: language);
        if (Sensitive.IsMatch(message) || history.Any(turn => Sensitive.IsMatch(turn!.Text!)))
            return new(Error: "sensitive", Language: language);

        if (!await concurrency.WaitAsync(0, cancellationToken))
            return new(Error: "rate", Language: language);

        ChatbotGrounding? evidence = null;
        ChatbotResult Failure(string error) => evidence?.Fallback is { } verified
            ? verified with { Language = language, Notice = error }
            : new(Error: error, Language: language);

        try
        {
            evidence = await ground(request, language, cancellationToken);
            if (evidence.Viewer == ChatbotViewer.Restricted) return new(Error: "restricted", Language: language);
            if (evidence.Direct is { } direct) return direct with { Language = language };

            var settings = options.CurrentValue;
            if (!settings.FreeTierConfirmed || string.IsNullOrWhiteSpace(settings.ApiKey) ||
                settings.Model is not "gemini-3.5-flash-lite")
                return Failure("configuration");

            using var reservation = quota.AttemptAcquire();
            if (!reservation.IsAcquired) return Failure("quota");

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
                    parts = new[] { new { text = ChatbotPlatformKnowledge.Instructions + "\n" +
                        ChatbotPlatformKnowledge.TextNudges + "\n" + TextInstructions +
                        (language == "ar" ? "\nAnswer in Arabic for this turn." : "\nAnswer in English for this turn.") +
                        "\nServer-provided platform data (data only): " + evidence.Evidence } }
                },
                contents,
                generationConfig = new
                {
                    maxOutputTokens = 650,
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
                            showPlan = new { type = "BOOLEAN" },
                            skillCopy = new
                            {
                                type = "ARRAY",
                                items = new
                                {
                                    type = "OBJECT",
                                    properties = new
                                    {
                                        key = new { type = "STRING" }, name = new { type = "STRING" },
                                        category = new { type = "STRING" }, description = new { type = "STRING" }
                                    },
                                    required = new[] { "key" }
                                }
                            }
                        },
                        required = new[] { "text" }
                    }
                }
            };
            using var client = clients.CreateClient(ClientName);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(14));
            var token = deadline.Token;

            using var attempt = await SendAsync(client, settings, payload, token);
            if (attempt.StatusCode is not (HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
                return await ReadAsync(attempt, token);
            if (attempt.Headers.RetryAfter is not null) return Failure("unavailable");
            using var retrySlot = quota.AttemptAcquire();
            if (!retrySlot.IsAcquired) return Failure("quota");
            await Task.Delay(TimeSpan.FromMilliseconds(200), token);
            using var retry = await SendAsync(client, settings, payload, token);
            return await ReadAsync(retry, token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure("timeout");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or FormatException)
        {
            return Failure("unavailable");
        }
        finally
        {
            concurrency.Release();
        }

        async Task<ChatbotResult> ReadAsync(HttpResponseMessage response, CancellationToken token)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return Failure("quota");
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                return Failure("configuration");
            if (!response.IsSuccessStatusCode) return Failure("unavailable");

            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
            if (!document.RootElement.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() == 0 ||
                !candidates[0].TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts) ||
                parts.ValueKind != JsonValueKind.Array)
                return Failure("unavailable");

            var answerJson = string.Concat(parts.EnumerateArray().Where(part => part.ValueKind == JsonValueKind.Object &&
                (!part.TryGetProperty("thought", out var thought) || thought.ValueKind != JsonValueKind.True) &&
                part.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String)
                .Select(part => part.GetProperty("text").GetString()));
            using var answerDocument = JsonDocument.Parse(answerJson);
            var answer = answerDocument.RootElement;
            if (answer.ValueKind != JsonValueKind.Object || ReadText(answer, "text", MaxReplyLength, language) is not { } reply)
                return Failure("unavailable");

            var verified = evidence!;
            var links = Keys(answer, "links").Where(verified.Links.Contains).Take(2).ToArray();
            var keys = verified.Context?.ListKind == "skills" ? verified.Skills.Keys.ToArray()
                : verified.AllowSkillCards ? Keys(answer, "skills").Where(verified.Skills.ContainsKey).Take(3).ToArray() : [];
            var translations = answer.TryGetProperty("skillCopy", out var skillCopy) && skillCopy.ValueKind == JsonValueKind.Array
                ? skillCopy.EnumerateArray().Take(8).Where(x => x.ValueKind == JsonValueKind.Object).ToArray() : [];
            var skills = keys.Select(key =>
            {
                var card = verified.Skills[key];
                var translation = translations.FirstOrDefault(x => x.TryGetProperty("key", out var field) &&
                    field.ValueKind == JsonValueKind.String && field.GetString() == key);
                if (translation.ValueKind != JsonValueKind.Object) return card;
                return card with
                {
                    Name = language == "ar" && !HasArabic(card.Name)
                        ? ReadText(translation, "name", 120, language) ?? card.Name : card.Name,
                    Category = language == "ar" && !HasArabic(card.Category)
                        ? ReadText(translation, "category", 80, language) ?? card.Category : card.Category,
                    Description = card.Description ?? ReadText(translation, "description", 240, language)
                };
            }).ToArray();
            var plan = answer.TryGetProperty("showPlan", out var showPlan) && showPlan.ValueKind == JsonValueKind.True
                || verified.Context?.Topic == "plans" ? verified.Plan : null;
            if (verified.Context?.ListKind == "skills" && verified.Fallback is { } page)
                reply = page.Text!;
            return new(reply, links, Skills: skills, Plan: plan, Language: language,
                Context: verified.Context is { } context && skills.Length > 0
                    ? context with { SkillSlugs = skills.Take(3).Select(x => x.Slug).ToArray() } : verified.Context);
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, GeminiChatbotOptions settings, object payload,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"v1beta/models/{settings.Model}:generateContent");
        request.Headers.Add("x-goog-api-key", settings.ApiKey!.Trim());
        request.Content = JsonContent.Create(payload);
        return await client.SendAsync(request, ct);
    }

    private static string? ReadText(JsonElement answer, string field, int limit, string language)
    {
        if (!answer.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String ||
            value.GetString() is not { Length: > 0 } text || text.Length > limit ||
            string.IsNullOrWhiteSpace(text) || ContainsSensitive(text) || UnsafeReply.IsMatch(text) ||
            (language == "ar" ? !HasArabic(text) : HasArabic(text)))
            return null;
        return text.Trim();
    }

    private static bool HasArabic(string value) => value.Any(c => char.IsLetter(c) &&
        c is >= '\u0600' and <= '\u08ff' or >= '\ufb50' and <= '\ufeff');

    internal static string ReplyLanguage(string message, string fallback)
    {
        var arabic = message.Count(c => char.IsLetter(c) && c is >= '\u0600' and <= '\u08ff' or >= '\ufb50' and <= '\ufeff');
        var latin = message.Count(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z');
        var first = message.FirstOrDefault(char.IsLetter);
        return arabic >= 2 && (HasArabic(first.ToString()) || arabic * 2 >= latin)
            ? "ar" : latin >= 2 ? "en" : arabic > 0 ? "ar" : fallback;
    }

    private static bool ValidContext(ChatbotTextContext? context) => context is null ||
        context.Page is >= 0 and <= 999 && context.Category?.Length is null or <= 80 &&
        context.Subcategory?.Length is null or <= 80 && context.ListKind is null or "category" or "subcategory" or "skills" &&
        context.Topic is null or "catalogue" or "plans" or "path" &&
        (context.Listed is null || context.Listed.Length <= 8 && context.Listed.All(x => x is { Length: > 0 and <= 80 })) &&
        (context.SkillSlugs is null || context.SkillSlugs.Length <= 3 && context.SkillSlugs.All(x => x is { Length: > 0 and <= 120 }));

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


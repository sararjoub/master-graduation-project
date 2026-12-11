using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace SkillsSwap.Services;

public sealed class PayPalSandboxClient(HttpClient http, IOptions<PayPalSandboxOptions> options)
{
    public static bool IsProviderId(string? value) => value is { Length: > 0 and <= 64 } &&
        value.All(char.IsAsciiLetterOrDigit);

    public static string? ApprovalUrl(PayPalOrder order) =>
        order.Links?.Where(link => link.Rel is "payer-action" or "approve").Select(link => link.Href)
            .FirstOrDefault(IsApprovalUrl);

    public static bool IsApprovalUrl(string? value) => value is { Length: > 0 and <= 2048 } && !value.Contains('\\') && !value.Any(char.IsWhiteSpace) &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.IdnHost is "www.sandbox.paypal.com" or "sandbox.paypal.com";

    public Task<PayPalOrder?> CreateAsync(string reference, decimal amount, Guid requestId, CancellationToken ct)
    {
        var callback = PayPalSandboxOptions.Origin + "/subscription-payment/paypal/";
        return SendAsync(HttpMethod.Post, "v2/checkout/orders", requestId, new
        {
            intent = "CAPTURE",
            purchase_units = new[] { new {
                custom_id = reference,
                payee = new { merchant_id = options.Value.MerchantId },
                amount = new { currency_code = "USD", value = amount.ToString("0.00", CultureInfo.InvariantCulture) }
            } },
            payment_source = new { paypal = new { experience_context = new
            {
                shipping_preference = "NO_SHIPPING",
                user_action = "CONTINUE",
                return_url = callback + "return?reference=" + Uri.EscapeDataString(reference),
                cancel_url = callback + "cancel?reference=" + Uri.EscapeDataString(reference)
            } } }
        }, ct);
    }

    public Task<PayPalOrder?> ReadAsync(string orderId, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "v2/checkout/orders/" + OrderSegment(orderId), null, null, ct);

    public async Task<PayPalCaptureResult> CaptureAsync(string orderId, Guid requestId, CancellationToken ct)
    {
        var declined = false;
        var order = await SendAsync(HttpMethod.Post, "v2/checkout/orders/" + OrderSegment(orderId) + "/capture",
            requestId, new { }, ct, () => declined = true);
        return new(order, declined);
    }

    private static string OrderSegment(string orderId) =>
        IsProviderId(orderId) ? orderId : throw new ArgumentException("Invalid order identifier.");

    private async Task<PayPalOrder?> SendAsync(HttpMethod method, string path, Guid? requestId, object? body, CancellationToken ct, Action? onDecline = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        try
        {
            using var auth = new HttpRequestMessage(HttpMethod.Post, "v1/oauth2/token");
            var credentials = Encoding.UTF8.GetBytes(options.Value.ClientId + ":" + options.Value.ClientSecret);
            auth.Headers.Authorization = new("Basic", Convert.ToBase64String(credentials));
            auth.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "client_credentials" });
            using var authResponse = await http.SendAsync(auth, HttpCompletionOption.ResponseHeadersRead, token);
            if (!authResponse.IsSuccessStatusCode) return null;
            await authResponse.Content.LoadIntoBufferAsync(64 * 1024, token);
            var access = await authResponse.Content.ReadFromJsonAsync<PayPalToken>(cancellationToken: token);
            if (string.IsNullOrWhiteSpace(access?.AccessToken)) return null;

            using var request = new HttpRequestMessage(method, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.AccessToken);
            if (requestId is Guid id) request.Headers.Add("PayPal-Request-Id", id.ToString("D"));
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
                request.Headers.Add("Prefer", "return=representation");
            }
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (onDecline is not null && response.StatusCode == System.Net.HttpStatusCode.UnprocessableEntity)
            {
                await response.Content.LoadIntoBufferAsync(64 * 1024, token);
                var error = await response.Content.ReadFromJsonAsync<PayPalError>(cancellationToken: token);
                if (error?.Name == "UNPROCESSABLE_ENTITY" && error.Details is [{ Issue: "INSTRUMENT_DECLINED" }])
                    onDecline();
                return null;
            }
            if (!response.IsSuccessStatusCode) return null;
            await response.Content.LoadIntoBufferAsync(128 * 1024, token);
            return await response.Content.ReadFromJsonAsync<PayPalOrder>(cancellationToken: token);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or FormatException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private sealed record PayPalError(string? Name, PayPalErrorDetail[]? Details);
    private sealed record PayPalErrorDetail(string? Issue);

    private sealed record PayPalToken([property: JsonPropertyName("access_token")] string? AccessToken);
}

public sealed record PayPalCaptureResult(PayPalOrder? Order, bool Declined);
public sealed record PayPalOrder(string? Id, string? Status, string? Intent,
    [property: JsonPropertyName("purchase_units")] PayPalUnit[]? Units, PayPalLink[]? Links);
public sealed record PayPalUnit([property: JsonPropertyName("custom_id")] string? Reference,
    PayPalPayee? Payee, PayPalAmount? Amount, PayPalPayments? Payments);
public sealed record PayPalPayee([property: JsonPropertyName("merchant_id")] string? MerchantId);
public sealed record PayPalAmount([property: JsonPropertyName("currency_code")] string? Currency, string? Value);
public sealed record PayPalPayments(PayPalCapture[]? Captures);
public sealed record PayPalCapture(string? Id, string? Status, PayPalAmount? Amount,
    [property: JsonPropertyName("final_capture")] bool FinalCapture);
public sealed record PayPalLink(string? Rel, string? Href);


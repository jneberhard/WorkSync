using System.Net.Http.Headers;
using System.Net.Http.Json;
using WorkSync.Data;

namespace WorkSync.Services;

public interface IContactNotificationService
{
    Task<bool> SendAsync(
        ContactMessage contactMessage,
        CancellationToken cancellationToken = default);
}

public sealed class ResendContactNotificationService(
    HttpClient httpClient,
    IConfiguration configuration,
    ILogger<ResendContactNotificationService> logger)
    : IContactNotificationService
{
    public async Task<bool> SendAsync(
        ContactMessage contactMessage,
        CancellationToken cancellationToken = default)
    {
        var apiKey = configuration["RESEND_API_KEY"];
        var destination = configuration["CONTACT_TO_EMAIL"];
        var sender = configuration["CONTACT_FROM_EMAIL"];

        if (string.IsNullOrWhiteSpace(apiKey) ||
            string.IsNullOrWhiteSpace(destination) ||
            string.IsNullOrWhiteSpace(sender))
        {
            logger.LogWarning(
                "Contact email notification is not configured. Set RESEND_API_KEY, CONTACT_TO_EMAIL, and CONTACT_FROM_EMAIL.");
            return false;
        }

        var tenant = contactMessage.TenantId?.ToString() ?? "Public visitor";
        var company = string.IsNullOrWhiteSpace(contactMessage.Company)
            ? "Not provided"
            : contactMessage.Company;
        var body = $"""
            New WorkSync contact request

            Name: {contactMessage.Name}
            Company: {company}
            Email: {contactMessage.Email}
            Tenant: {tenant}
            Submitted: {contactMessage.CreatedAtUtc:yyyy-MM-dd HH:mm} UTC

            Subject:
            {contactMessage.Subject}

            Message:
            {contactMessage.Message}
            """;

        using var request = new HttpRequestMessage(HttpMethod.Post, "emails");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.TryAddWithoutValidation(
            "Idempotency-Key",
            $"worksync-contact-{contactMessage.Id}");
        request.Content = JsonContent.Create(new
        {
            from = sender,
            to = new[] { destination },
            reply_to = contactMessage.Email,
            subject = $"WorkSync contact: {contactMessage.Subject}",
            text = body
        });

        try
        {
            using var response = await httpClient.SendAsync(
                request,
                cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            logger.LogError(
                "Resend rejected contact notification {ContactMessageId} with status {StatusCode}.",
                contactMessage.Id,
                (int)response.StatusCode);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(
                "Resend timed out while sending contact notification {ContactMessageId}.",
                contactMessage.Id);
        }
        catch (HttpRequestException exception)
        {
            logger.LogError(
                exception,
                "Resend could not be reached for contact notification {ContactMessageId}.",
                contactMessage.Id);
        }

        return false;
    }
}

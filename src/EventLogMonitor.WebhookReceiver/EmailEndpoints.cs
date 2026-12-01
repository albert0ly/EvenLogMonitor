using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace EventLogMonitor.WebhookReceiver;

public static class EmailEndpoints
{
    private const long MaxAttachmentBytes = 3L * 1024 * 1024;
    private const long MaxRequestBytes = 10L * 1024 * 1024;

    public static void MapEmailEndpoints(this WebApplication app)
    {
        app.MapPost("/api/email/simplesend", SendAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            .WithName("SimpleSendEmail")
            .WithSummary("Send email through Microsoft Graph without saving a Sent Items copy")
            .WithDescription("Accepts multipart form fields To, Cc, Bcc, Subject, Body, IsHtml and Attachments.")
            .Accepts<SimpleSendEmailRequest>("multipart/form-data")
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status500InternalServerError);
    }

    private static async Task<Results<Accepted, BadRequest<string>, StatusCodeHttpResult>> SendAsync(
        HttpRequest httpRequest,
        IGraphEmailSender sender,
        CancellationToken cancellationToken)
    {
        if (!httpRequest.HasFormContentType)
            return TypedResults.BadRequest("A form request is required.");

        if (httpRequest.ContentLength > MaxRequestBytes)
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);

        IFormCollection form;
        try
        {
            form = await httpRequest.ReadFormAsync(cancellationToken);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
        catch (InvalidDataException)
        {
            return TypedResults.BadRequest("The form data is invalid.");
        }
        var isHtml = form["IsHtml"].ToString();
        if (!string.IsNullOrEmpty(isHtml) && !bool.TryParse(isHtml, out _))
            return TypedResults.BadRequest("IsHtml must be true or false.");

        var request = new SimpleSendEmailRequest
        {
            To = form["To"].Where(value => value is not null).Select(value => value!).ToList(),
            Cc = form["Cc"].Where(value => value is not null).Select(value => value!).ToList(),
            Bcc = form["Bcc"].Where(value => value is not null).Select(value => value!).ToList(),
            Subject = form["Subject"].ToString(),
            Body = form["Body"].ToString(),
            IsHtml = string.IsNullOrEmpty(isHtml) ? null : bool.Parse(isHtml),
            Attachments = form.Files.GetFiles("Attachments").ToList()
        };
        if (request.To is null || !request.To.Any(address => !string.IsNullOrWhiteSpace(address)))
            return TypedResults.BadRequest("At least one recipient is required.");
        if (string.IsNullOrWhiteSpace(request.Subject))
            return TypedResults.BadRequest("Subject is required.");
        if (request.Attachments is not null && request.Attachments.Any(file => file.Length > MaxAttachmentBytes))
            return TypedResults.BadRequest("Each attachment must be 3 MiB or smaller.");

        await sender.SendAsync(request, cancellationToken);
        return TypedResults.Accepted((string?)null);
    }
}

using System.Net.Http.Headers;
using SafetyNational.Pathfinders.Avro.Contracts;
using SafetyNational.Pathfinders.Avro.Wire;

namespace SafetyNational.Pathfinders.Avro.Api;

internal static class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = ContractMessage.MaximumBytes);
        var app = builder.Build();
        app.MapGet("/health", () => Results.Text("OK"));
        app.MapPost("/invoices", RecordPaymentAsync);
        app.Run();
    }

    /// <summary>Receives one binary InvoiceCreated record and returns one binary PaymentRecorded receipt.</summary>
    private static async Task<IResult> RecordPaymentAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var contentType)
            || !string.Equals(contentType.MediaType, ContractMessage.MediaType, StringComparison.OrdinalIgnoreCase))
            return Results.Text("Send a binary Avro invoice.", statusCode: StatusCodes.Status415UnsupportedMediaType);
        if (context.Request.ContentLength > ContractMessage.MaximumBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        InvoiceCreated invoice;
        try
        {
            byte[] bytes = await ContractMessage.ReadBodyAsync(context.Request.Body, cancellationToken);
            invoice = ContractMessage<InvoiceCreated>.Decode(bytes);
        }
        catch (MessageTooLargeException)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
        catch (InvalidDataException)
        {
            return Results.Text("Expected one compatible Avro invoice.", statusCode: StatusCodes.Status400BadRequest);
        }

        // Only the transport layer knows how Avro represents these values. The business decision uses plain C#.
        if (string.IsNullOrWhiteSpace(invoice.InvoiceNumber) || invoice.InvoiceNumber.Length > 100
            || invoice.AmountMinor <= 0 || invoice.Currency.Length != 3
            || invoice.Currency.Any(character => character is < 'A' or > 'Z'))
            return Results.Text("Invoice number, positive amount and three-letter currency are required.",
                statusCode: StatusCodes.Status422UnprocessableEntity);
        var payment = new PaymentRecorded
        {
            PaymentId = "PAY-" + invoice.InvoiceNumber,
            InvoiceNumber = invoice.InvoiceNumber,
            Accepted = true
        };

        // These two diagnostic headers make the mixed-version demo observable without changing the receipt schema.
        // In particular, a v1.1 reader obtains a null default from a v1.0 writer that never sent CustomerReference.
        context.Response.Headers["X-SafetyNational-Pathfinders-Avro-Contracts-Version"] = ContractMessage.PackageVersion;
        var optional = typeof(InvoiceCreated).GetProperty("CustomerReference");
        context.Response.Headers["X-SafetyNational-Pathfinders-Avro-Reader-CustomerReference"] =
            optional is null ? "absent" : optional.GetValue(invoice) is null ? "default-null" : "present";
        return Results.Bytes(ContractMessage<PaymentRecorded>.Encode(payment), ContractMessage.MediaType);
    }
}

using System.Net.Http.Headers;
using SafetyNational.Pathfinders.Avro.Contracts;
using SafetyNational.Pathfinders.Avro.Wire;

namespace SafetyNational.Pathfinders.Avro.Client;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        // An optional base address lets CI use a private port while the VS launch profile uses 5080.
        var endpoint = args.Length == 0 ? "http://localhost:5080/" : args[0];
        if (args.Length > 1 || !Uri.TryCreate(endpoint, UriKind.Absolute, out var address)
            || address.Scheme is not ("http" or "https"))
        {
            Console.Error.WriteLine("Usage: SafetyNational.Pathfinders.Avro.Console [http://localhost:5080/]");
            return 2;
        }
        try
        {
            await SendInvoiceAsync(address);
            Console.ReadLine();
            return 0;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        {
            Console.Error.WriteLine($"Binary exchange failed: {error.Message}");
            return 1;
        }
    }

    private static async Task SendInvoiceAsync(Uri address)
    {
        var invoice = new InvoiceCreated { InvoiceNumber = "INV-1042", AmountMinor = 12500, Currency = "USD" };
        // A single demo application can be rebuilt against either package. Normal business code uses typed members.
        var optional = typeof(InvoiceCreated).GetProperty("CustomerReference");
        optional?.SetValue(invoice, "PO-417");
        Console.WriteLine($"Client contract: {ContractMessage.PackageVersion}");
        Console.WriteLine($"Client POCO fields: {string.Join(", ", typeof(InvoiceCreated).GetProperties().Select(p => p.Name))}");
        Console.WriteLine($"Sending invoice {invoice.InvoiceNumber}: {invoice.AmountMinor} minor units, {invoice.Currency}");

        byte[] bytes = ContractMessage<InvoiceCreated>.Encode(invoice);
        using var client = new HttpClient { BaseAddress = address };
        using var message = new HttpRequestMessage(HttpMethod.Post, "/invoices");
        message.Content = new ByteArrayContent(bytes);
        message.Content.Headers.ContentType = new MediaTypeHeaderValue(ContractMessage.MediaType);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(ContractMessage.MediaType));
        Console.WriteLine($"Request: {bytes.Length} bytes, OCF magic {Convert.ToHexString(bytes.AsSpan(0, 4))}");

        // Stream the response with a bound even when the server omits its content length.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        response.EnsureSuccessStatusCode();
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, ContractMessage.MediaType, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The API did not send a binary Avro receipt.");
        using var responseBody = await response.Content.ReadAsStreamAsync(deadline.Token);
        byte[] receipt = await ContractMessage.ReadBodyAsync(responseBody, deadline.Token);
        var payment = ContractMessage<PaymentRecorded>.Decode(receipt);
        if (!payment.Accepted || payment.InvoiceNumber != invoice.InvoiceNumber || payment.PaymentId != "PAY-" + invoice.InvoiceNumber)
            throw new InvalidDataException("The decoded payment does not confirm this invoice.");

        Console.WriteLine($"Server contract: {Header(response, "X-SafetyNational-Pathfinders-Avro-Contracts-Version")}");
        Console.WriteLine($"Server reader CustomerReference: {Header(response, "X-SafetyNational-Pathfinders-Avro-Reader-CustomerReference")}");
        Console.WriteLine($"Response: {receipt.Length} bytes, OCF magic {Convert.ToHexString(receipt.AsSpan(0, 4))}");
        Console.WriteLine($"Decoded receipt: {payment.PaymentId}, invoice {payment.InvoiceNumber}, accepted {payment.Accepted}");
        Console.WriteLine("Binary round trip verified.");
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : "unreported";
}

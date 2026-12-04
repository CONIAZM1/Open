using System.Reflection;
using Avro;
using Avro.File;
using Avro.Generic;
using SafetyNational.Pathfinders.Avro.Contracts;

namespace SafetyNational.Pathfinders.Avro.Wire;

/// <summary>Transport conventions shared by the HTTP sender and receiver.</summary>
public static class ContractMessage
{
    public const string MediaType = "application/avro-binary";
    public const int MaximumBytes = 64 * 1024;

    // InformationalVersion carries the NuGet version and may also include a source revision after '+'.
    public static string PackageVersion => typeof(InvoiceCreated).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    /// <summary>Copies at most one bounded envelope, including when HTTP does not supply Content-Length.</summary>
    public static async Task<byte[]> ReadBodyAsync(Stream input, CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await input.ReadAsync(buffer, cancellationToken)) != 0)
        {
            if (output.Length + count > MaximumBytes)
                throw new MessageTooLargeException();
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }
}

/// <summary>Distinguishes HTTP 413 from an invalid Avro record (HTTP 400).</summary>
public sealed class MessageTooLargeException() : IOException("The message exceeds 64 KiB.");

/// <summary>Maps the POCO from this process's package to a single-record Avro Object Container File.</summary>
public static class ContractMessage<T> where T : class, new()
{
    // Each process loads its own reader schema from its pinned DLL. A deployment can decode a different writer version.
    private static readonly RecordSchema LocalSchema = LoadLocalSchema();
    private static readonly (string Name, PropertyInfo Property)[] Members = LocalSchema.Fields.Select(field =>
        (field.Name, typeof(T).GetProperty(field.Name) ?? throw new InvalidOperationException(
            $"The generated type {typeof(T).FullName} has no property for {field.Name}."))).ToArray();

    public static byte[] Encode(T value)
    {
        var record = new GenericRecord(LocalSchema);
        foreach (var member in Members)
            record.Add(member.Name, member.Property.GetValue(value));

        // The OCF header contains writer schema metadata. The datum inside the block is Apache Avro binary.
        using var output = new MemoryStream();
        using (var writer = DataFileWriter<GenericRecord>.OpenWriter(new GenericDatumWriter<GenericRecord>(LocalSchema), output, true))
            writer.Append(record);
        if (output.Length > ContractMessage.MaximumBytes)
            throw new MessageTooLargeException();
        return output.ToArray();
    }

    public static T Decode(byte[] bytes)
    {
        if (bytes.Length > ContractMessage.MaximumBytes)
            throw new MessageTooLargeException();

        using var input = new MemoryStream(bytes, writable: false);
        try
        {
            // Check untrusted block and field lengths before the Avro library allocates storage or opens a codec.
            EnvelopeBounds.Validate(input, LocalSchema.Fullname);
            input.Position = 0;
            using var reader = DataFileReader<GenericRecord>.OpenReader(input, LocalSchema);
            var resolved = reader.Next();
            var value = new T();
            // Apache resolves added fields from reader defaults and skips writer-only fields before this mapping.
            foreach (var member in Members)
                member.Property.SetValue(value, resolved[member.Name]);
            return value;
        }
        catch (Exception error) when (error is AvroException or EndOfStreamException or FormatException
            or System.Text.Json.JsonException or ArgumentException or OverflowException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("The binary envelope does not contain a compatible contract.", error);
        }
    }

    private static RecordSchema LoadLocalSchema()
    {
        string resource = typeof(T).FullName + ".avsc";
        using var input = typeof(T).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Contract package is missing {resource}.");
        using var text = new StreamReader(input);
        return (RecordSchema)Schema.Parse(text.ReadToEnd());
    }
}

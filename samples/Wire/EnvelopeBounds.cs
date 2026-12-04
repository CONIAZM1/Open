using System.Text;
using System.Text.Json;
using Avro.IO;

namespace SafetyNational.Pathfinders.Avro.Wire;

/// <summary>Checks the demo's one-record, uncompressed OCF profile before handing external bytes to Apache Avro.</summary>
internal static class EnvelopeBounds
{
    // Apache Avro writes a small metadata map, 16 sync bytes, then a count and byte length for each data block.
    // Validate declared lengths against available bytes. An HTTP size limit alone cannot constrain a forged length.
    internal static void Validate(MemoryStream input, string expectedName)
    {
        Span<byte> signature = stackalloc byte[4];
        input.ReadExactly(signature);
        if (!signature.SequenceEqual("Obj\x01"u8))
            throw new InvalidDataException("Expected an Avro Object Container File.");

        var decoder = new BinaryDecoder(input);
        byte[]? schema = null;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (long entries = decoder.ReadLong(); entries != 0; entries = decoder.ReadLong())
        {
            // Avro maps allow a negative count followed by the encoded size of that group of entries.
            long? groupEnd = null;
            if (entries < 0)
            {
                entries = checked(-entries);
                int size = ReadLength(input, decoder);
                groupEnd = input.Position + size;
            }
            if (entries > 16 - keys.Count)
                throw new InvalidDataException("The container header has too many metadata entries.");
            for (long i = 0; i < entries; i++)
            {
                string key = Encoding.UTF8.GetString(ReadBlob(input, decoder));
                byte[] value = ReadBlob(input, decoder);
                if (!keys.Add(key))
                    throw new InvalidDataException("Duplicate container metadata.");
                if (key == "avro.schema")
                    schema = value;
                if (key == "avro.codec" && !value.AsSpan().SequenceEqual("null"u8))
                    throw new InvalidDataException("This endpoint accepts uncompressed records.");
            }
            if (groupEnd.HasValue && groupEnd != input.Position)
                throw new InvalidDataException("Invalid metadata group length.");
        }
        if (schema is null || schema.Length > 16384)
            throw new InvalidDataException("Missing or oversized writer schema.");

        // Examine only the shallow, primitive record shapes published for these HTTP examples.
        // This bounds both schema complexity and every payload string before a general-purpose decoder is called.
        using var document = JsonDocument.Parse(schema, new JsonDocumentOptions { MaxDepth = 12 });
        var record = document.RootElement;
        if (record.ValueKind != JsonValueKind.Object || Text(record, "type") != "record")
            throw new InvalidDataException("Expected a record schema.");
        string name = Text(record, "name");
        string fullName = name.Contains('.') ? name : Text(record, "namespace") + "." + name;
        if (fullName != expectedName || !record.TryGetProperty("fields", out var fields)
            || fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() > 64)
            throw new InvalidDataException("Unexpected writer record.");

        Span<byte> sync = stackalloc byte[16];
        input.ReadExactly(sync);
        if (decoder.ReadLong() != 1)
            throw new InvalidDataException("Send exactly one record in the data block.");
        int length = ReadLength(input, decoder);
        long end = input.Position + length;
        foreach (var field in fields.EnumerateArray())
        {
            if (field.ValueKind != JsonValueKind.Object || !field.TryGetProperty("type", out var type))
                throw new InvalidDataException("A writer field is missing its type.");
            CheckValue(input, decoder, type);
        }
        Span<byte> trailer = stackalloc byte[16];
        if (input.Position != end)
            throw new InvalidDataException("The data block length differs from its encoded fields.");
        input.ReadExactly(trailer);
        if (!sync.SequenceEqual(trailer) || input.Position != input.Length)
            throw new InvalidDataException("Invalid sync marker or trailing records.");
    }

    private static string Text(JsonElement parent, string property)
    {
        if (parent.TryGetProperty(property, out var text) && text.ValueKind == JsonValueKind.String)
            return text.GetString()!;
        throw new InvalidDataException($"Missing schema property {property}.");
    }

    private static int ReadLength(MemoryStream input, BinaryDecoder decoder)
    {
        long length = decoder.ReadLong();
        if (length < 0 || length > input.Length - input.Position)
            throw new InvalidDataException("A declared length exceeds the available bytes.");
        return (int)length;
    }

    private static byte[] ReadBlob(MemoryStream input, BinaryDecoder decoder)
    {
        var bytes = new byte[ReadLength(input, decoder)];
        input.ReadExactly(bytes);
        return bytes;
    }

    private static void CheckValue(MemoryStream input, BinaryDecoder decoder, JsonElement type)
    {
        if (type.ValueKind == JsonValueKind.Array)
        {
            // Only two-branch nullable primitive unions belong to this example's wire profile.
            if (type.GetArrayLength() != 2 || type[0].ValueKind != JsonValueKind.String
                || type[0].GetString() != "null" || type[1].ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Unsupported writer union.");
            long branch = decoder.ReadLong();
            if (branch is < 0 or > 1)
                throw new InvalidDataException("Invalid union branch.");
            type = type[(int)branch];
        }
        if (type.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Expected a primitive field.");
        switch (type.GetString())
        {
            case "null": return;
            case "boolean": decoder.ReadBoolean(); return;
            case "int":
            case "long": decoder.ReadLong(); return;
            case "float": decoder.ReadFloat(); return;
            case "double": decoder.ReadDouble(); return;
            case "string":
                int size = ReadLength(input, decoder);
                input.Position += size;
                return;
            default: throw new InvalidDataException("Unsupported field type for the sample transport.");
        }
    }
}

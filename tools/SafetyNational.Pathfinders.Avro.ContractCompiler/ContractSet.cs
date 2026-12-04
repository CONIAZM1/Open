using System.Text.Json;
using System.Text.RegularExpressions;
using Avro;

namespace SafetyNational.Pathfinders.Avro.ContractCompiler;

/// <summary>One published record, its Apache schema for compatibility checks and its fields in wire order.</summary>
internal sealed record Contract(RecordSchema Schema, string Description, IReadOnlyList<ContractField> Fields);

/// <summary>One POCO property. Initializer is a C# literal assembled only from a validated Avro default.</summary>
internal sealed record ContractField(string Name, string Type, string? Initializer, string Description, bool HasDefault);

internal static partial class ContractSet
{
    // The package maps one Avro name directly to one .NET type and one embedded writer schema.
    private const string ContractNamespace = "SafetyNational.Pathfinders.Avro.Contracts";

    /// <summary>Read and validate the entire set before generating any source or accepting a release.</summary>
    internal static SortedDictionary<string, Contract> Load(string directory)
    {
        string root = Path.GetFullPath(directory);
        var contracts = new SortedDictionary<string, Contract>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(root, "*.avsc", SearchOption.AllDirectories))
        {
            try
            {
                // Reject nested paths explicitly: the package embeds the schemas directly from this folder.
                if (Path.GetDirectoryName(file) != root.TrimEnd(Path.DirectorySeparatorChar))
                    throw new InvalidDataException("Place top-level record files directly in the schemas directory.");
                string text = File.ReadAllText(file);
                using var document = JsonDocument.Parse(text);
                var definition = document.RootElement;
                if (definition.ValueKind != JsonValueKind.Object || Schema.Parse(text) is not RecordSchema record ||
                    record.Tag != Schema.Type.Record)
                    throw new InvalidDataException("Each file must contain one named Avro record.");

                if (record.Namespace != ContractNamespace || !Identifier().IsMatch(record.Name))
                    throw new InvalidDataException($"Use a valid record name in the {ContractNamespace} namespace.");
                if (Path.GetFileName(file) != record.Name + ".avsc")
                    throw new InvalidDataException($"The file name must be {record.Name}.avsc to match its embedded resource.");
                if (!definition.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("The record must declare a fields array.");

                var projected = new List<ContractField>();
                foreach (var field in fields.EnumerateArray())
                    projected.Add(ReadField(field, record.Name));

                if (!contracts.TryAdd(record.Fullname, new Contract(record, Description(definition), projected)))
                    throw new InvalidDataException($"Duplicate record name {record.Fullname}.");
            }
            catch (Exception error) when (error is AvroException or JsonException or InvalidDataException
                                               or InvalidOperationException or ArgumentException or FormatException or KeyNotFoundException)
            {
                throw new InvalidDataException($"{Path.GetFileName(file)}: {error.Message}", error);
            }
        }

        if (contracts.Count == 0)
            throw new InvalidDataException($"No .avsc contracts found in {root}.");
        return contracts;
    }

    /// <summary>The new schema is the reader; previously emitted bytes belong to the old writer.</summary>
    internal static void CheckBackwardCompatibility(IReadOnlyDictionary<string, Contract> released,
                                                    IReadOnlyDictionary<string, Contract> proposed)
    {
        foreach (var (name, previous) in released)
        {
            string file = $"schemas/{previous.Schema.Name}.avsc";
            if (!proposed.TryGetValue(name, out var next))
                throw new InvalidDataException($"{file}: previously published record {name} was removed or renamed. Restore it under its published name.");

            var matchedFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var writer in previous.Schema.Fields)
            {
                if (!next.Schema.TryGetField(writer.Name, out var reader) && !next.Schema.TryGetFieldAlias(writer.Name, out reader))
                    continue; // A reader may skip a field present only in the writer.

                matchedFields.Add(reader.Name);
                // A writer union can emit any branch. A shared null branch alone cannot establish compatibility.
                IEnumerable<Schema> writerTypes = writer.Schema is UnionSchema union ? union.Schemas : [writer.Schema];
                if (!writerTypes.All(reader.Schema.CanRead))
                    throw new InvalidDataException($"{file}: {name}.{reader.Name} was published with writer type {AvroType(writer.Schema)}. " +
                        $"The proposed reader type {AvroType(reader.Schema)} cannot read all previously written values. " +
                        "Restore the published type. If the new representation is needed, add it as a separate field with an Avro default.");
            }

            foreach (var field in next.Fields)
            {
                if (!matchedFields.Contains(field.Name) && !field.HasDefault)
                {
                    string fix = field.Type.EndsWith('?') ? "Set its Avro default to null." : "Add an Avro default matching its type.";
                    throw new InvalidDataException($"{file}: {name}.{field.Name} is new and needs an Avro default to read older data. {fix}");
                }
            }

            if (!next.Schema.CanRead(previous.Schema))
                throw new InvalidDataException($"{file}: the proposed reader for {name} cannot read the published writer schema. Restore the published record definition.");
        }
    }

    private static string AvroType(Schema schema) => schema is UnionSchema ? schema.ToString() : schema.Name;

    private static ContractField ReadField(JsonElement field, string recordName)
    {
        string name = field.GetProperty("name").GetString() ?? "";
        if (!Identifier().IsMatch(name) || name == recordName)
            throw new InvalidDataException($"'{name}' cannot be projected into a C# property on {recordName}.");

        JsonElement type = field.GetProperty("type");
        bool nullable = type.ValueKind == JsonValueKind.Array;
        if (nullable)
        {
            // One unambiguous optional field shape is supported by the generated public API.
            if (type.GetArrayLength() != 2 || type[0].ValueKind != JsonValueKind.String || type[0].GetString() != "null")
                throw new InvalidDataException($"{name}: optional fields must use [\"null\", <primitive>].");
            type = type[1];
        }
        if (type.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"{name}: nested, named and logical field types are outside the supported contract profile.");

        string csharp = type.GetString() switch
        {
            "string" => "string", "boolean" => "bool", "int" => "int", "long" => "long",
            "float" => "float", "double" => "double",
            var other => throw new InvalidDataException($"{name}: unsupported Avro field type '{other}'.")
        };

        bool hasDefault = field.TryGetProperty("default", out var value);
        string? initializer = hasDefault ? DefaultLiteral(name, csharp, nullable, value)
                                        : csharp == "string" && !nullable ? "string.Empty" : null;
        return new(name, csharp + (nullable ? "?" : ""), initializer, Description(field), hasDefault);
    }

    private static string DefaultLiteral(string field, string type, bool nullable, JsonElement value)
    {
        // Restrict the optional profile to a null default. Ordinary numeric defaults must fit the projected CLR type.
        if (nullable && value.ValueKind == JsonValueKind.Null) return "null";
        var numberFormat = System.Globalization.CultureInfo.InvariantCulture;
        string? literal = nullable ? null : (type, value.ValueKind) switch
        {
            ("string", JsonValueKind.String) => JsonSerializer.Serialize(value.GetString()),
            ("bool", JsonValueKind.True) => "true",
            ("bool", JsonValueKind.False) => "false",
            ("int", JsonValueKind.Number) when value.TryGetInt32(out int i) => i.ToString(numberFormat),
            ("long", JsonValueKind.Number) when value.TryGetInt64(out long l) => l.ToString(numberFormat) + "L",
            ("float", JsonValueKind.Number) when value.TryGetSingle(out float f) && float.IsFinite(f) => f.ToString("R", numberFormat) + "F",
            ("double", JsonValueKind.Number) when value.TryGetDouble(out double d) && double.IsFinite(d) => d.ToString("R", numberFormat) + "D",
            _ => null
        };
        if (literal is not null) return literal;
        string fix = nullable ? "Set its Avro default to null." : $"Use a JSON value representable as {type}.";
        throw new InvalidDataException($"{field}: invalid default {value.GetRawText()} for {(nullable ? "optional " : "")}{type}. {fix}");
    }

    private static string Description(JsonElement item) =>
        item.TryGetProperty("doc", out var value) ? value.GetString() ?? "" : "";

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();
}

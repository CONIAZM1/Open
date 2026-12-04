using System.Text.Json;
using Avro;

namespace SafetyNational.Pathfinders.Avro.ContractCompiler;

/// <summary>Commands used by the package build and the pull request or release compatibility check.</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args is not (["generate", _, _] or ["validate", _] or ["validate", _, _]))
        {
            Console.Error.WriteLine("Usage: SafetyNational.Pathfinders.Avro.ContractCompiler validate <schemas> [previous-schemas] | generate <schemas> <output.g.cs>");
            return 2;
        }

        try
        {
            var proposed = ContractSet.Load(args[1]);
            if (args[0] == "generate")
            {
                PocoWriter.Write(proposed, args[2]);
                Console.WriteLine($"Generated {proposed.Count} contract classes.");
            }
            else if (args.Length == 3)
            {
                var released = ContractSet.Load(args[2]);
                ContractSet.CheckBackwardCompatibility(released, proposed);
                Console.WriteLine($"{proposed.Count} contracts validated against {released.Count} previously published contracts.");
            }
            else
            {
                Console.WriteLine($"{proposed.Count} contracts validated.");
            }

            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or AvroException or JsonException
                                           or UnauthorizedAccessException or ArgumentException)
        {
            // CI needs an actionable error and a failing exit code. Do not produce a partial generated file.
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}

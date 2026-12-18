using System.Text.Json;

namespace PayLink.NfrHarness;

internal static class Program
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };
    internal static readonly JsonSerializerOptions LineJson = new(JsonSerializerDefaults.Web);

    private static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
                throw new ArgumentException("Use run, analyze, compare, or selftest.");
            var options = Parse(args.Skip(1).ToArray());
            switch (args[0])
            {
                case "run":
                    await LoadRunner.RunAsync(Required(options, "config"), Required(options, "accounts"),
                        Required(options, "output"));
                    break;
                case "analyze":
                    await CompletionAnalyzer.AnalyzeAsync(Required(options, "run"),
                        Required(options, "completions"), Required(options, "output"));
                    break;
                case "compare":
                    await CompletionAnalyzer.CompareAsync(Required(options, "healthy"),
                        Required(options, "outage"), Required(options, "output"));
                    break;
                case "selftest":
                    await LoadRunner.SelfTestAsync();
                    CompletionAnalyzer.SelfTest();
                    break;
                default:
                    throw new ArgumentException($"Unknown command {args[0]}.");
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        if (args.Length % 2 != 0) throw new ArgumentException("Options must be --name value pairs.");
        for (var index = 0; index < args.Length; index += 2)
        {
            if (!args[index].StartsWith("--", StringComparison.Ordinal) ||
                !options.TryAdd(args[index][2..], args[index + 1]))
                throw new ArgumentException($"Invalid or repeated option {args[index]}.");
        }
        return options;
    }

    private static string Required(IReadOnlyDictionary<string, string> options, string name) =>
        options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException($"--{name} is required.");
}

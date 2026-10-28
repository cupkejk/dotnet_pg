namespace Ledger.Cli;

/// <summary>
/// Tiny argument parser: positional values, --name value options and --flag switches.
/// </summary>
public sealed class CliArgs
{
    private static readonly HashSet<string> Flags = ["unsigned", "json", "help"];

    private readonly Dictionary<string, string> _options = new();
    private readonly HashSet<string> _flags = new();

    public CliArgs(IEnumerable<string> args)
    {
        var list = args.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            var arg = list[i];
            if (!arg.StartsWith("--"))
            {
                Positional.Add(arg);
                continue;
            }

            var name = arg[2..];
            if (Flags.Contains(name))
                _flags.Add(name);
            else if (i + 1 < list.Count)
                _options[name] = list[++i];
            else
                throw new CliException($"option --{name} requires a value");
        }
    }

    public List<string> Positional { get; } = new();

    public bool Has(string flag) => _flags.Contains(flag);

    public string? Get(string name) => _options.GetValueOrDefault(name);

    public string Require(string name) =>
        Get(name) ?? throw new CliException($"missing option --{name}");

    public string Arg(int index, string description) =>
        index < Positional.Count ? Positional[index] : throw new CliException($"missing argument: {description}");
}

public sealed class CliException(string message) : Exception(message);

using System.CommandLine;
using System.Text.Json;
using DamianH.HubSpot.Cli.Output;

namespace DamianH.HubSpot.Cli.Commands;

/// <summary>
/// Describes every runnable command without contacting HubSpot, so scripts and agents can discover
/// the CLI surface without parsing help text.
/// </summary>
internal static class CommandsCommand
{
    public static Command Create()
    {
        var command = new Command("commands", "List every runnable command with its arguments and options (no token required)");

        command.SetAction(parseResult =>
        {
            var root = parseResult.RootCommandResult.Command;
            var commands = new List<IDictionary<string, object?>>();
            Collect(root, [], commands);
            var output = parseResult.InvocationConfiguration.Output;
            var format = parseResult.GetValue(GlobalOptions.Output);

            if (format == OutputFormat.Json)
            {
                new JsonOutputFormatter().WriteObject(new Dictionary<string, object?>
                {
                    ["globalOptions"] = GlobalOptions.All.Select(DescribeOption).ToList(),
                    ["commands"] = commands,
                }, output);
                return;
            }

            var rows = commands
                .Select(c => (IDictionary<string, object?>)new Dictionary<string, object?>
                {
                    ["command"] = c["command"],
                    ["paginated"] = c["paginated"],
                    ["description"] = c["description"],
                })
                .ToList();
            OutputFormatterFactory.Create(format).WriteCollection(rows, output);
        });

        return command;
    }

    private static void Collect(Command command, List<string> path, List<IDictionary<string, object?>> results)
    {
        foreach (var child in command.Subcommands)
        {
            var childPath = new List<string>(path) { child.Name };
            if (child.Action is not null)
            {
                var options = child.Options.Where(o => !GlobalOptions.All.Contains(o) && o is not System.CommandLine.Help.HelpOption).ToList();
                results.Add(new Dictionary<string, object?>
                {
                    ["command"] = string.Join(' ', childPath),
                    ["description"] = child.Description,
                    ["paginated"] = options.Any(o => o.Name == "--after"),
                    ["arguments"] = child.Arguments.Select(DescribeArgument).ToList(),
                    ["options"] = options.Select(DescribeOption).ToList(),
                });
            }

            Collect(child, childPath, results);
        }
    }

    private static Dictionary<string, object?> DescribeArgument(Argument argument)
    {
        var result = new Dictionary<string, object?>
        {
            ["name"] = argument.Name,
            ["description"] = argument.Description,
            ["type"] = DescribeType(argument.ValueType),
            ["required"] = argument.Arity.MinimumNumberOfValues > 0,
            ["multiple"] = argument.Arity.MaximumNumberOfValues > 1,
        };
        AddAllowedValues(result, argument.ValueType);
        return result;
    }

    private static Dictionary<string, object?> DescribeOption(Option option)
    {
        var result = new Dictionary<string, object?>
        {
            ["name"] = option.Name,
            ["aliases"] = option.Aliases.ToList(),
            ["description"] = option.Description,
            ["type"] = DescribeType(option.ValueType),
            ["required"] = option.Required,
            ["multiple"] = option.Arity.MaximumNumberOfValues > 1,
        };
        AddAllowedValues(result, option.ValueType);
        return result;
    }

    private static void AddAllowedValues(Dictionary<string, object?> result, Type type)
    {
        var enumType = Nullable.GetUnderlyingType(type) ?? type;
        if (enumType.IsEnum)
        {
            result["allowedValues"] = Enum.GetNames(enumType).Select(JsonNamingPolicy.CamelCase.ConvertName).ToList();
        }
    }

    private static string DescribeType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type != typeof(string) && type.IsArray)
        {
            return DescribeType(type.GetElementType()!);
        }

        return type switch
        {
            _ when type == typeof(bool) => "boolean",
            _ when type == typeof(int) || type == typeof(long) => "integer",
            _ when type == typeof(double) || type == typeof(decimal) => "number",
            _ when type.IsEnum => "enum",
            _ => "string",
        };
    }
}

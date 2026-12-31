using System.CommandLine;
using System.CommandLine.Invocation;
using DamianH.HubSpot.Cli.Commands;
using DamianH.HubSpot.Cli.Output;

namespace DamianH.HubSpot.Cli;

internal static class CliApplication
{
    private static readonly RootCommand Root = CreateRoot();

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        var parsed = Root.Parse(args);
        var config = new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false,
            Output = output,
            Error = error,
        };

        if (parsed.Errors.Count > 0 && parsed.Action is ParseErrorAction)
        {
            var formatTokens = parsed.GetResult(GlobalOptions.Output)?.Tokens;
            var format = formatTokens is { Count: 1 } && Enum.TryParse<OutputFormat>(formatTokens[0].Value, true, out var value)
                ? value
                : OutputFormat.Json;

            if (format is not (OutputFormat.Table or OutputFormat.Csv))
            {
                return ErrorHandler.Write(error, OutputFormat.Json, 3, "invalid_arguments",
                    "Invalid command or arguments. Use --help to see accepted arguments.");
            }

            await parsed.InvokeAsync(config, cancellationToken);
            return 3;
        }

        if (parsed.Action is not null && parsed.Action != parsed.CommandResult.Command.Action)
        {
            // Option actions such as --help and --version run even when other options are invalid.
            return await parsed.InvokeAsync(config, cancellationToken);
        }

        var outputFormat = parsed.GetValue(GlobalOptions.Output);
        if (outputFormat is not (OutputFormat.Json or OutputFormat.Table or OutputFormat.Csv))
        {
            return ErrorHandler.Write(error, OutputFormat.Json, 3, "invalid_arguments",
                "Output format must be json, table, or csv.");
        }

        try
        {
            return await parsed.InvokeAsync(config, cancellationToken);
        }
        catch (Exception ex)
        {
            return ErrorHandler.Handle(ex, error, outputFormat, parsed.GetValue(GlobalOptions.Verbose));
        }
    }

    private static RootCommand CreateRoot()
    {
        var root = new RootCommand("HubSpot CLI - interact with the HubSpot API from the command line");
        foreach (var option in GlobalOptions.All)
        {
            option.Recursive = true;
            root.Add(option);
        }

        root.Add(CrmCommand.Create());
        root.Add(MarketingCommand.Create());
        root.Add(CmsCommand.Create());
        root.Add(FilesCommand.Create());
        root.Add(WebhooksCommand.Create());
        root.Add(ConfigCommand.Create());
        root.Add(CommandsCommand.Create());
        return root;
    }
}

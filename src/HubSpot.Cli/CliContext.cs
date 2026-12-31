using System.CommandLine;
using DamianH.HubSpot.Cli.Auth;
using DamianH.HubSpot.Cli.Output;
using Microsoft.Kiota.Abstractions;

namespace DamianH.HubSpot.Cli;

internal sealed class CliContext
{
    public required IRequestAdapter Adapter { get; init; }

    public required IOutputFormatter Formatter { get; init; }

    public required bool Quiet { get; init; }

    public required bool IsJson { get; init; }

    public required TextWriter Out { get; init; }

    public required TextWriter Error { get; init; }

    public void WritePage(IReadOnlyList<IDictionary<string, object?>> items, string? nextCursor, string? emptyMessage = null)
    {
        if (IsJson)
        {
            Formatter.WriteObject(new Dictionary<string, object?> { ["items"] = items, ["nextCursor"] = nextCursor }, Out);
            return;
        }

        if (items.Count == 0 && emptyMessage is not null)
        {
            Formatter.WriteMessage(emptyMessage, Out);
        }
        else
        {
            Formatter.WriteCollection(items, Out);
        }

        if (nextCursor is not null)
        {
            WriteInfo($"Next page cursor: {nextCursor}");
        }
    }

    public void WriteInfo(string message)
    {
        if (!IsJson && !Quiet)
        {
            Error.WriteLine(message);
        }
    }

    public static CliContext FromParseResult(ParseResult parseResult)
    {
        var token = HubSpotAuth.ResolveToken(parseResult.GetValue(GlobalOptions.Token))
            ?? throw new CliFailure(3, "missing_token",
                "No access token found. Set HUBSPOT_ACCESS_TOKEN, configure a token, or pass --token.");
        var outputFormat = parseResult.GetValue(GlobalOptions.Output);
        var config = parseResult.InvocationConfiguration;

        return new CliContext
        {
            Adapter = HubSpotAuth.CreateAdapter(token, parseResult.GetValue(GlobalOptions.BaseUrl)),
            Formatter = OutputFormatterFactory.Create(outputFormat),
            IsJson = outputFormat == OutputFormat.Json,
            Quiet = parseResult.GetValue(GlobalOptions.Quiet),
            Out = config.Output,
            Error = config.Error,
        };
    }
}

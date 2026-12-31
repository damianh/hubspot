using System.CommandLine;
using DamianH.HubSpot.Cli.Auth;
using DamianH.HubSpot.Cli.Output;

namespace DamianH.HubSpot.Cli.Commands;

internal static class ConfigCommand
{
    public static Command Create()
    {
        var command = new Command("config", "Manage CLI configuration");

        command.Add(CreateSetTokenCommand());
        command.Add(CreateShowCommand());
        command.Add(CreateClearCommand());

        return command;
    }

    private static Command CreateSetTokenCommand()
    {
        var command = new Command("set-token", "Save an access token to ~/.hubspot/config.json");
        var tokenArg = new Argument<string>("token") { Description = "HubSpot access token to save" };
        command.Add(tokenArg);

        command.SetAction(parseResult =>
        {
            ConfigFileLoader.SaveToken(parseResult.GetValue(tokenArg)!);
            WriteMessage(parseResult, $"Token saved to {ConfigFileLoader.GetConfigPath()}");
        });

        return command;
    }

    private static Command CreateShowCommand()
    {
        var command = new Command("show", "Display current configuration");

        command.SetAction(parseResult =>
        {
            var configPath = ConfigFileLoader.GetConfigPath();
            var tokenConfigured = !string.IsNullOrEmpty(ConfigFileLoader.LoadToken());
            var environmentTokenSet = HubSpotAuth.HasEnvironmentToken;
            var output = parseResult.InvocationConfiguration.Output;

            if (parseResult.GetValue(GlobalOptions.Output) == OutputFormat.Json)
            {
                new JsonOutputFormatter().WriteObject(new Dictionary<string, object?>
                {
                    ["configPath"] = configPath,
                    ["tokenConfigured"] = tokenConfigured,
                    ["environmentTokenSet"] = environmentTokenSet,
                }, output);
            }
            else
            {
                output.WriteLine($"Config file: {configPath}");
                output.WriteLine(tokenConfigured ? "Token: set" : "Token: (not set)");
                output.WriteLine(environmentTokenSet ? "Env var HUBSPOT_ACCESS_TOKEN: set" : "Env var HUBSPOT_ACCESS_TOKEN: not set");
            }
        });

        return command;
    }

    private static Command CreateClearCommand()
    {
        var command = new Command("clear", "Remove the configuration file");

        command.SetAction(parseResult =>
        {
            ConfigFileLoader.Clear();
            WriteMessage(parseResult, "Configuration cleared");
        });

        return command;
    }

    private static void WriteMessage(ParseResult parseResult, string message)
    {
        var formatter = OutputFormatterFactory.Create(parseResult.GetValue(GlobalOptions.Output));
        formatter.WriteMessage(message, parseResult.InvocationConfiguration.Output);
    }
}

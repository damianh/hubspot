using DamianH.HubSpot.Cli.Output;
using Microsoft.Kiota.Abstractions;

namespace DamianH.HubSpot.Cli;

internal static class ErrorHandler
{
    public static int Handle(Exception ex, TextWriter error, OutputFormat format, bool verbose)
    {
        if (ex is CliFailure failure)
        {
            return Write(error, format, failure.ExitCode, failure.Code, failure.Message);
        }

        if (format != OutputFormat.Json && verbose && ex is not ArgumentException)
        {
            error.WriteLine(ex.ToString());
        }

        return ex switch
        {
            ApiException api => Write(error, format, 2, "api_error",
                format == OutputFormat.Json ? "HubSpot rejected the request." : api.Message, api.ResponseStatusCode),
            ArgumentException => Write(error, format, 3, "invalid_input", ex.Message),
            OperationCanceledException => Write(error, format, 1, "cancelled", "The operation was cancelled."),
            _ => Write(error, format, 1, "unexpected_error",
                format == OutputFormat.Json ? "The command could not complete." : ex.Message),
        };
    }

    public static int Write(TextWriter error, OutputFormat format, int exitCode, string code, string message, int? status = null)
    {
        if (format == OutputFormat.Json)
        {
            var details = new Dictionary<string, object?> { ["code"] = code, ["message"] = message };
            if (status is > 0)
            {
                details["httpStatus"] = status;
            }

            new JsonOutputFormatter().WriteObject(details, error);
        }
        else
        {
            error.WriteLine(status is > 0 ? $"API Error: {status} - {message}" : $"Error: {message}");
        }

        return exitCode;
    }
}

internal sealed class CliFailure : Exception
{
    public CliFailure()
        : this(1, "unexpected_error", "The command could not complete.")
    {
    }

    public CliFailure(string message)
        : this(1, "unexpected_error", message)
    {
    }

    public CliFailure(string message, Exception innerException)
        : base(message, innerException)
    {
        ExitCode = 1;
        Code = "unexpected_error";
    }

    public CliFailure(int exitCode, string code, string message)
        : base(message)
    {
        ExitCode = exitCode;
        Code = code;
    }

    public int ExitCode { get; }

    public string Code { get; }
}

using System.Globalization;
using System.Text.Json;
using DamianH.HubSpot.Cli;
using DamianH.HubSpot.MockServer;

namespace DamianH.HubSpot.Tests.Cli;

public class CliContractTests
{
    [Fact]
    public async Task MutationsAndPagesProduceOneJsonValueAndTheCursorCanBeResumed()
    {
        await using var server = await HubSpotMockServer.StartNew();
        var target = new[] { "--base-url", server.Uri.ToString(), "--token", "simulator-only", "--quiet" };

        var empty = ReadSuccess(await RunAsync([.. target, "crm", "companies", "list"]));
        empty.GetProperty("items").GetArrayLength().ShouldBe(0);
        empty.GetProperty("nextCursor").ValueKind.ShouldBe(JsonValueKind.Null);

        var firstId = await CreateCompanyAsync(target, "First company");
        var secondId = await CreateCompanyAsync(target, "Second company");

        var first = ReadSuccess(await RunAsync([.. target, "crm", "companies", "list", "--limit", "1"]));
        first.GetProperty("items").GetArrayLength().ShouldBe(1);
        var cursor = first.GetProperty("nextCursor").GetString();
        cursor.ShouldNotBeNullOrEmpty();

        var last = ReadSuccess(await RunAsync([.. target, "crm", "companies", "list", "--limit", "1", "--after", cursor!]));
        last.GetProperty("items").GetArrayLength().ShouldBe(1);
        last.GetProperty("nextCursor").ValueKind.ShouldBe(JsonValueKind.Null);

        var ids = new[] { ReadFirstId(first), ReadFirstId(last) };
        ids.ShouldContain(firstId);
        ids.ShouldContain(secondId);
    }

    [Fact]
    public async Task QuietJsonApiFailureReturnsHttpStatusAndNoStdout()
    {
        await using var server = await HubSpotMockServer.StartNew();

        var result = await RunAsync(["--base-url", server.Uri.ToString(), "--token", "simulator-only",
            "--quiet", "--verbose", "crm", "companies", "get", "999999"]);

        AssertError(result, 2, "api_error").GetProperty("httpStatus").GetInt32().ShouldBe(404);
    }

    [Theory]
    [InlineData("get", 3, "invalid_arguments")]
    [InlineData("not-a-command", 3, "invalid_arguments")]
    public async Task ParseFailuresAreJsonErrors(string action, int exitCode, string code)
    {
        AssertError(await RunAsync(["crm", "companies", action]), exitCode, code);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("--help", "--output", "invalid")]
    [InlineData("crm", "companies", "list", "--help", "--output", "invalid")]
    public async Task HelpSucceedsWithHumanReadableText(params string[] args)
    {
        var result = await RunAsync(args);

        result.ExitCode.ShouldBe(0);
        result.Stdout.ShouldContain("Usage:");
        result.Stderr.ShouldBeEmpty();
    }

    [Fact]
    public async Task CommandsDescribesTheCliWithoutAToken()
    {
        var result = ReadSuccess(await RunAsync(["commands"]));

        var output = result.GetProperty("globalOptions").EnumerateArray()
            .Single(o => o.GetProperty("name").GetString() == "--output");
        output.GetProperty("allowedValues").EnumerateArray().Select(v => v.GetString())
            .ShouldBe(["json", "table", "csv"], ignoreOrder: true);

        var commands = result.GetProperty("commands").EnumerateArray()
            .ToDictionary(c => c.GetProperty("command").GetString()!);
        var list = commands["crm companies list"];
        list.GetProperty("paginated").GetBoolean().ShouldBeTrue();
        list.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("name").GetString())
            .ShouldContain("--after");
        list.GetProperty("options").EnumerateArray().ShouldNotContain(o => o.GetProperty("name").GetString() == "--token");

        var get = commands["crm companies get"];
        get.GetProperty("paginated").GetBoolean().ShouldBeFalse();
        var id = get.GetProperty("arguments")[0];
        id.GetProperty("name").GetString().ShouldBe("id");
        id.GetProperty("required").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task InvalidOwnerIdIsAnInputErrorWithoutMakingARequest()
    {
        AssertError(await RunAsync(["--token", "simulator-only", "crm", "owners", "get", "not-a-number"]),
            3, "invalid_input");
    }

    [Fact]
    public async Task ConfigShowReportsOnlyPathAndTokenPresence()
    {
        var result = ReadSuccess(await RunAsync(["config", "show"]));

        result.EnumerateObject().Count().ShouldBe(3);
        result.GetProperty("configPath").GetString().ShouldNotBeNullOrEmpty();
        result.GetProperty("tokenConfigured").ValueKind.ShouldBeOneOf(JsonValueKind.True, JsonValueKind.False);
        result.GetProperty("environmentTokenSet").ValueKind.ShouldBeOneOf(JsonValueKind.True, JsonValueKind.False);
    }

    [Theory]
    [InlineData("table")]
    [InlineData("csv")]
    public async Task HumanFormatsStillReportTheNextCursorOnStderr(string format)
    {
        await using var server = await HubSpotMockServer.StartNew();
        var target = new[] { "--base-url", server.Uri.ToString(), "--token", "simulator-only" };
        await CreateCompanyAsync(target, "First company");
        await CreateCompanyAsync(target, "Second company");

        var result = await RunAsync([.. target, "--output", format, "crm", "companies", "list", "--limit", "1"]);

        result.ExitCode.ShouldBe(0);
        result.Stdout.TrimStart().ShouldNotStartWith("{");
        result.Stdout.ShouldContain("id");
        result.Stderr.ShouldStartWith("Next page cursor: ");
    }

    private static async Task<string> CreateCompanyAsync(string[] target, string name)
    {
        var company = ReadSuccess(await RunAsync([.. target, "crm", "companies", "create", "-p", $"name={name}"]));
        var id = company.GetProperty("id").GetString();
        id.ShouldNotBeNullOrEmpty();
        return id!;
    }

    private static string? ReadFirstId(JsonElement page) => page.GetProperty("items")[0].GetProperty("id").GetString();

    private static JsonElement ReadSuccess(CliResult result)
    {
        result.ExitCode.ShouldBe(0, result.Stderr);
        result.Stderr.ShouldBeEmpty();
        return ReadJson(result.Stdout);
    }

    private static JsonElement AssertError(CliResult result, int exitCode, string code)
    {
        result.ExitCode.ShouldBe(exitCode);
        result.Stdout.ShouldBeEmpty();
        var error = ReadJson(result.Stderr);
        error.GetProperty("code").GetString().ShouldBe(code);
        error.GetProperty("message").GetString().ShouldNotBeNullOrEmpty();
        return error;
    }

    private static JsonElement ReadJson(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static async Task<CliResult> RunAsync(string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await CliApplication.RunAsync(args, output, error, TestContext.Current.CancellationToken);
        return new CliResult(exit, output.ToString(), error.ToString());
    }

    private sealed record CliResult(int ExitCode, string Stdout, string Stderr);
}

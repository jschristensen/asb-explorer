using System.Diagnostics;
using AsbExplorer.Services;
using Azure;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;

namespace AsbExplorer.Tests;

public class CommandLineTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory().FullName;
    private string Profiles => Path.Combine(_home, ".config", "asb-explorer", "connections.json");

    public void Dispose() => Directory.Delete(_home, true);

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args)
    {
        // Run the real entry point using the test host’s framework and dependencies.
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = AppContext.BaseDirectory,
            ArgumentList = { "exec", "--runtimeconfig", "AsbExplorer.Tests.runtimeconfig.json",
                "--depsfile", "AsbExplorer.Tests.deps.json", "asb-explorer.dll" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in args) start.ArgumentList.Add(argument);
        start.Environment["HOME"] = _home;
        start.Environment.Remove("ASB_EXPLORER_UNSET_4DC71F");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        return (process.ExitCode, await output, await error);
    }

    [Theory]
    [InlineData("--help", "connections list")]
    [InlineData("--startup-smoke", "Startup OK")]
    public async Task StartupCommands_BypassProfileLoading(string argument, string expected)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Profiles)!);
        await File.WriteAllTextAsync(Profiles, "invalid");
        var result = await RunAsync(argument);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains(expected, result.Output);
        Assert.Empty(result.Error);
    }

    [Theory]
    [InlineData("unknown-secret")]
    [InlineData("dlq", "list", "--connection", "--secret")]
    [InlineData("dlq", "list", "--connection", "Endpoint=sb://secret/;SharedAccessKey=secret")]
    [InlineData("connections", "list", "Endpoint=sb://secret/")]
    public async Task InvalidArguments_ReturnUsageErrorWithoutEchoing(params string[] args)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Profiles)!);
        await File.WriteAllTextAsync(Profiles, "invalid");
        var result = await RunAsync(args);
        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains("--help", result.Error);
        Assert.DoesNotContain("secret", result.Error);
    }

    private async Task<(int ExitCode, string Output, string Error)> ListAsync(string? json)
    {
        if (json != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Profiles)!);
            await File.WriteAllTextAsync(Profiles, json);
        }
        // Windows resolves UserProfile through the shell, not HOME. Never read the developer's store.
        var result = OperatingSystem.IsWindows()
            ? await ListWithExplicitPathAsync("connections", "list")
            : await RunAsync("connections", "list");
        if (json == null) Assert.False(File.Exists(Profiles));
        else Assert.Equal(json, await File.ReadAllTextAsync(Profiles));
        return result;
    }

    private async Task<(int ExitCode, string Output, string Error)> ListWithExplicitPathAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var profiles = new ConnectionStore(Profiles);
        await using var clients = new ConnectionClients(profiles, _ => throw new NotSupportedException(), key => new Admin(key));
        var exitCode = await CommandLine.RunAsync(args, profiles, clients, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private sealed class Admin(string key) : ServiceBusAdministrationClient
    {
        private static AsyncPageable<T> Items<T>(params T[] items) where T : notnull =>
            AsyncPageable<T>.FromPages([Page<T>.FromValues(items, null, null!)]);

        public override AsyncPageable<QueueRuntimeProperties> GetQueuesRuntimePropertiesAsync(CancellationToken cancellationToken) =>
            key == "denied-secret" ? throw new RequestFailedException(403, key) :
            Items(ServiceBusModelFactory.QueueRuntimeProperties("orders", activeMessageCount: 9, deadLetterMessageCount: 3),
                ServiceBusModelFactory.QueueRuntimeProperties("empty", deadLetterMessageCount: 0));

        public override AsyncPageable<TopicProperties> GetTopicsAsync(CancellationToken cancellationToken) =>
            Items(Topic("events"), Topic("sales"));

        private static TopicProperties Topic(string name) => ServiceBusModelFactory.TopicProperties(name,
            defaultMessageTimeToLive: TimeSpan.FromDays(1), autoDeleteOnIdle: TimeSpan.FromDays(1),
            duplicateDetectionHistoryTimeWindow: TimeSpan.FromMinutes(10));

        public override AsyncPageable<SubscriptionRuntimeProperties> GetSubscriptionsRuntimePropertiesAsync(
            string topicName, CancellationToken cancellationToken) =>
            Items(ServiceBusModelFactory.SubscriptionRuntimeProperties(topicName, "orders", activeMessageCount: 9,
                deadLetterMessageCount: topicName == "events" ? 0 : 7));
    }

    [Fact]
    public async Task DlqList_ListsEveryQueueAndSubscriptionIncludingEmptyOnes()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Profiles)!);
        await File.WriteAllTextAsync(Profiles, """[{"Name":"prod","ConnectionString":"secret"}]""");
        var result = await ListWithExplicitPathAsync("dlq", "list", "--connection", "PROD");
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Error);
        Assert.Equal("""
            {"connection":"prod","queue":"orders","deadLetterMessageCount":3}
            {"connection":"prod","queue":"empty","deadLetterMessageCount":0}
            {"connection":"prod","topic":"events","subscription":"orders","deadLetterMessageCount":0}
            {"connection":"prod","topic":"sales","subscription":"orders","deadLetterMessageCount":7}

            """, result.Output.ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("denied-secret")]
    [InlineData("env:secret_UNSET_4DC71F")]
    public async Task DlqList_DiscoveryFailureDoesNotExposeProfileOrException(string input)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Profiles)!);
        await File.WriteAllTextAsync(Profiles, $$"""[{"Name":"prod","ConnectionString":"{{input}}"}]""");
        var result = await ListWithExplicitPathAsync("dlq", "list", "--connection", "prod");
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.NotEmpty(result.Error);
        Assert.DoesNotContain("secret", result.Error);
    }

    [Fact]
    public async Task DlqList_UnknownProfileFailsWithoutEchoingName()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Profiles)!);
        await File.WriteAllTextAsync(Profiles, """[{"Name":"prod","ConnectionString":"offline"}]""");
        var result = await ListWithExplicitPathAsync("dlq", "list", "--connection", "secret");
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains("profile", result.Error);
        Assert.DoesNotContain("secret", result.Error);
    }

    [Fact]
    public async Task List_EmitsOnlyNamesWithoutResolvingProfileInputs()
    {
        var result = await ListAsync("""
            [{"Name":"prod","ConnectionString":"Endpoint=sb://private/;SharedAccessKey=secret"},
             {"Name":"test\nregion","ConnectionString":"env:ASB_EXPLORER_UNSET_4DC71F"}]
            """);
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Error);
        Assert.Equal("{\"name\":\"prod\"}\n{\"name\":\"test\\nregion\"}\n", result.Output.ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("[]")]
    public async Task List_EmptyStoreProducesNoOutput(string? json)
    {
        Assert.Equal((0, "", ""), await ListAsync(json));
    }

    [Theory]
    [InlineData("[secret")]
    [InlineData("""[{"Name":"prod","ConnectionString":"env:secret!"}]""")]
    public async Task List_InvalidProfilesReturnSanitizedFailure(string json)
    {
        var result = await ListAsync(json);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains("profiles", result.Error);
        Assert.DoesNotContain("secret", result.Error);
        Assert.DoesNotContain(Profiles, result.Error);
    }
}

using System.Text.Json;
using AsbExplorer.Services;
using Azure.Messaging.ServiceBus;

namespace AsbExplorer.Tests;

public sealed class DlqPeekTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    private readonly Client _client = new();
    private bool _brokerAccess;
    public void Dispose() => _dir.Delete(true);

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args)
    {
        var path = Path.Combine(_dir.FullName, "profiles.json");
        await File.WriteAllTextAsync(path, """[{"Name":"prod","ConnectionString":"secret"}]""");
        var profiles = new ConnectionStore(path);
        await using var pool = new ConnectionClients(profiles, _ => { _brokerAccess = true; return _client; },
            _ => throw new NotSupportedException("No discovery permission"));
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CommandLine.RunAsync(["dlq", "peek", .. args], profiles, pool, output, error);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task EmptyQueuePeeksDefaultPageWithoutDiscovery()
    {
        Assert.Equal((0, "", ""), await RunAsync("--connection", "PROD", "--queue", "orders"));
        Assert.Equal((null, "orders", SubQueue.DeadLetter), _client.Route);
        Assert.Equal([(50, (long?)null)], _client.Receiver.Calls);
    }

    [Theory]
    [InlineData("--queue orders")]
    [InlineData("--connection prod")]
    [InlineData("--connection prod --topic events")]
    [InlineData("--connection prod --subscription billing")]
    [InlineData("--connection prod --queue orders --topic events --subscription billing")]
    [InlineData("--connection prod --queue orders --subscription billing")]
    [InlineData("--connection prod --queue orders --queue other")]
    [InlineData("--connection prod --queue orders --all")]
    [InlineData("--connection prod --queue orders --limit 0")]
    [InlineData("--connection prod --queue orders --limit 1.5")]
    [InlineData("--connection prod --queue orders --from-sequence -1")]
    [InlineData("--connection prod --queue orders --from-sequence 9223372036854775808")]
    [InlineData("--connection Endpoint=sb://secret/ --queue orders")]
    public async Task InvalidArgumentsFailBeforeBrokerAccess(string command)
    {
        var result = await RunAsync(command.Split(' '));
        Assert.Equal(2, result.ExitCode);
        Assert.False(_brokerAccess);
        Assert.Empty(result.Output);
        Assert.DoesNotContain("secret", result.Error);
    }

    [Theory]
    [InlineData("secret-unknown")]
    [InlineData("prod")]
    public async Task UnknownProfileOrBrokerFailureIsNotAnEmptySuccess(string profile)
    {
        _client.Receiver.Denied = true;
        var result = await RunAsync("--connection", profile, "--queue", "orders");
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(profile == "prod", _brokerAccess);
        Assert.Empty(result.Output);
        Assert.NotEmpty(result.Error);
        Assert.DoesNotContain("secret", result.Error);
    }

    [Fact]
    public async Task SubscriptionIncludesDiagnosticsAndLosslessSequenceButNoBody()
    {
        var time = DateTimeOffset.Parse("2026-03-01T10:00:00Z");
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "m", sequenceNumber: 9007199254740993,
            subject: "test", contentType: "text/plain", correlationId: "corr", sessionId: "session", deliveryCount: 5,
            enqueuedTime: time, body: BinaryData.FromString("hidden"), properties: new Dictionary<string, object>
            {
                ["DeadLetterReason"] = "Invalid", ["DeadLetterErrorDescription"] = "one\ntwo",
                ["attempt"] = 2, ["bytes"] = new byte[] { 0, 255 }, ["retry"] = true
            });
        _client.Receiver.Messages = [message];
        var result = await RunAsync("--topic", "events", "--subscription", "billing", "--connection", "PROD",
            "--from-sequence", "9007199254740993", "--limit", "1");
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Error);
        Assert.Equal(("events", "billing", SubQueue.DeadLetter), _client.Route);
        Assert.Equal([(1, (long?)9007199254740993)], _client.Receiver.Calls);
        var row = JsonElement.Parse(Assert.Single(result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)));
        Assert.Equal("prod", row.GetProperty("connection").GetString());
        Assert.Equal("events", row.GetProperty("topic").GetString());
        Assert.Equal("billing", row.GetProperty("subscription").GetString());
        Assert.False(row.TryGetProperty("queue", out _));
        Assert.Equal("m", row.GetProperty("messageId").GetString());
        Assert.Equal("9007199254740993", row.GetProperty("sequenceNumber").GetString());
        Assert.Equal(time, row.GetProperty("enqueuedTime").GetDateTimeOffset());
        Assert.Equal("test", row.GetProperty("subject").GetString());
        Assert.Equal(message.DeliveryCount, row.GetProperty("deliveryCount").GetInt32());
        Assert.Equal("text/plain", row.GetProperty("contentType").GetString());
        Assert.Equal("corr", row.GetProperty("correlationId").GetString());
        Assert.Equal("session", row.GetProperty("sessionId").GetString());
        Assert.Equal("Invalid", row.GetProperty("deadLetterReason").GetString());
        Assert.Equal("one\ntwo", row.GetProperty("deadLetterErrorDescription").GetString());
        var properties = row.GetProperty("applicationProperties");
        Assert.Equal(2, properties.GetProperty("attempt").GetInt32());
        Assert.True(properties.GetProperty("retry").GetBoolean());
        Assert.Equal("AP8=", properties.GetProperty("bytes").GetString());
        Assert.False(row.TryGetProperty("connectionGeneration", out _));
        Assert.False(row.TryGetProperty("body", out _));
        Assert.False(row.TryGetProperty("bodyEncoding", out _));
    }

    [Fact]
    public async Task QueueContinuesAtLastSequencePlusOneAcrossBatchesUntilLimit()
    {
        _client.Receiver.Messages = Enumerable.Range(0, 300).Select(i =>
            ServiceBusModelFactory.ServiceBusReceivedMessage(sequenceNumber: i * 2, messageId: $"m{i}")).ToArray();
        var result = await RunAsync("--connection", "prod", "--queue", "orders", "--from-sequence", "0", "--limit", "252");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal([(250, (long?)0), (2, (long?)499)], _client.Receiver.Calls);
        var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var rows = lines.Select(line => JsonElement.Parse(line)).ToArray();
        Assert.Equal(Enumerable.Range(0, 252).Select(i => (i * 2).ToString()),
            rows.Select(row => row.GetProperty("sequenceNumber").GetString()));
        var last = rows[^1];
        Assert.Equal("orders", last.GetProperty("queue").GetString());
        Assert.False(last.TryGetProperty("topic", out _));
    }

    [Fact]
    public async Task OptInBodiesRoundTripOnSeparateLinesAndShortBatchContinuesUntilEmpty()
    {
        const string text = "héllo\r\nworld";
        byte[] binary = [0xff, 0, 10];
        _client.Receiver.Messages = [
            ServiceBusModelFactory.ServiceBusReceivedMessage(sequenceNumber: 8, body: BinaryData.FromString(text)),
            ServiceBusModelFactory.ServiceBusReceivedMessage(sequenceNumber: 9, body: BinaryData.FromBytes(binary))
        ];
        var result = await RunAsync("--connection", "prod", "--queue", "orders", "--include-body");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal([(50, (long?)null), (48, (long?)10)], _client.Receiver.Calls);
        var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        var first = JsonElement.Parse(lines[0]);
        Assert.Equal("utf8", first.GetProperty("bodyEncoding").GetString());
        Assert.Equal(text, first.GetProperty("body").GetString());
        var second = JsonElement.Parse(lines[1]);
        Assert.Equal("base64", second.GetProperty("bodyEncoding").GetString());
        Assert.Equal(binary, second.GetProperty("body").GetBytesFromBase64());
    }

    [Fact]
    public async Task MaximumSequenceEndsPaginationWithoutWrapping()
    {
        _client.Receiver.Messages = [ServiceBusModelFactory.ServiceBusReceivedMessage(sequenceNumber: long.MaxValue)];
        var result = await RunAsync("--connection", "prod", "--queue", "orders", "--limit", "2");
        Assert.Equal(0, result.ExitCode);
        Assert.Single(_client.Receiver.Calls);
        Assert.Equal("9223372036854775807", JsonElement.Parse(result.Output).GetProperty("sequenceNumber").GetString());
    }

    private sealed class Client : ServiceBusClient
    {
        public (string?, string, SubQueue) Route;
        public readonly Receiver Receiver = new();
        public override ServiceBusReceiver CreateReceiver(string queueName, ServiceBusReceiverOptions options)
        {
            Route = (null, queueName, options.SubQueue);
            return Receiver;
        }
        public override ServiceBusReceiver CreateReceiver(string topicName, string subscriptionName, ServiceBusReceiverOptions options)
        {
            Route = (topicName, subscriptionName, options.SubQueue);
            return Receiver;
        }
        public override ValueTask DisposeAsync() => default;
    }

    private sealed class Receiver : ServiceBusReceiver
    {
        public ServiceBusReceivedMessage[] Messages = [];
        public bool Denied;
        public readonly List<(int, long?)> Calls = [];
        public override Task<IReadOnlyList<ServiceBusReceivedMessage>> PeekMessagesAsync(int maxMessages,
            long? fromSequenceNumber, CancellationToken cancellationToken)
        {
            Calls.Add((maxMessages, fromSequenceNumber));
            if (Denied) throw new UnauthorizedAccessException("secret");
            return Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>(Messages
                .Where(m => m.SequenceNumber >= (fromSequenceNumber ?? 0)).Take(maxMessages).ToArray());
        }
        public override ValueTask DisposeAsync() => default;
    }
}

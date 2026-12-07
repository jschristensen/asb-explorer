using AsbExplorer.Models;
using AsbExplorer.Services;
using Microsoft.Data.Sqlite;

namespace AsbExplorer.Tests.Services;

public class MessageExportServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly MessageExportService _service;

    public MessageExportServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"export-test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDir);
        _service = new MessageExportService();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private Task ExportLoaded(IReadOnlyList<PeekedMessage> messages, IEnumerable<string> columns, string path)
    {
        var snapshot = new ExportSnapshot(new BrokerAddress("test", "queue", null, false), messages, []);
        var options = new ExportOptions(true, columns.Select(c => new ColumnConfig(c, true, !CoreColumnRegistry.IsCore(c))).ToList());
        return _service.ExportAsync(snapshot, options, path);
    }

    private static PeekedMessage CreateMessage(
        long sequenceNumber = 1,
        string? messageId = null,
        string? body = "{}",
        IReadOnlyDictionary<string, object>? appProps = null)
    {
        return new PeekedMessage(
            MessageId: messageId ?? Guid.NewGuid().ToString(),
            SequenceNumber: sequenceNumber,
            EnqueuedTime: DateTimeOffset.UtcNow,
            Subject: "Test Subject",
            DeliveryCount: 1,
            ContentType: "application/json",
            CorrelationId: "corr-123",
            SessionId: null,
            TimeToLive: TimeSpan.FromHours(1),
            ScheduledEnqueueTime: null,
            ApplicationProperties: appProps ?? new Dictionary<string, object>(),
            Body: BinaryData.FromString(body ?? "{}")
        );
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RenamedExport_RetainsCapturedSourceScopeAndRows(bool dlq, bool selected)
    {
        var first = CreateMessage(1);
        var second = CreateMessage(2);
        var source = new BrokerAddress("incident", "orders", dlq ? "sales" : null, dlq);
        var session = new MessageBrowseSession((_, _) => Task.FromResult<IReadOnlyList<PeekedMessage>>([first, second]),
            _ => Task.FromResult(2L));
        await session.LoadAsync(source, 2);
        Assert.Null(session.CaptureExport([second with { }]));
        var snapshot = session.CaptureExport([second]);
        Assert.NotNull(snapshot);
        await session.LoadAsync(null, 2);
        Assert.Null(session.CaptureExport([second]));

        var original = Path.Combine(_tempDir, "original.db");
        var renamed = Path.Combine(_tempDir, "renamed.db");
        var before = DateTimeOffset.UtcNow;
        await _service.ExportAsync(snapshot, new ExportOptions(!selected, [new("SequenceNumber", true)]), original);
        File.Move(original, renamed);
        await using var db = new SqliteConnection($"Data Source={renamed};Mode=ReadOnly");
        await db.OpenAsync();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT connection_name, entity_path, topic_name, is_dead_letter, scope, exported_at_utc, format_version FROM export_metadata";
        using (var row = await cmd.ExecuteReaderAsync())
        {
            Assert.True(await row.ReadAsync());
            Assert.Equal("incident", row.GetString(0));
            Assert.Equal("orders", row.GetString(1));
            Assert.Equal(dlq ? "sales" : null, row.IsDBNull(2) ? null : row.GetString(2));
            Assert.Equal(dlq, row.GetBoolean(3));
            Assert.Equal(selected ? "selected" : "loaded", row.GetString(4));
            Assert.InRange(DateTimeOffset.Parse(row.GetString(5)), before, DateTimeOffset.UtcNow);
            Assert.Equal(2, row.GetInt32(6));
            Assert.False(await row.ReadAsync());
        }
        cmd.CommandText = "SELECT sequence_number FROM messages ORDER BY sequence_number";
        using var rows = await cmd.ExecuteReaderAsync();
        var sequences = new List<long>();
        while (await rows.ReadAsync()) sequences.Add(rows.GetInt64(0));
        Assert.Equal(selected ? new long[] { 2 } : [1, 2], sequences);
    }

    [Fact]
    public async Task ExportAsync_SingleMessage_CreatesValidDatabase()
    {
        var messages = new[] { CreateMessage(sequenceNumber: 42) };
        var columns = new[] { "SequenceNumber", "MessageId", "Subject" };
        var filePath = Path.Combine(_tempDir, "test.db");

        await ExportLoaded(messages, columns, filePath);

        Assert.True(File.Exists(filePath));

        await using var connection = new SqliteConnection($"Data Source={filePath}");
        await connection.OpenAsync();

        // Verify table exists
        var tableCmd = connection.CreateCommand();
        tableCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='messages'";
        var tableName = await tableCmd.ExecuteScalarAsync();
        Assert.Equal("messages", tableName);

        // Verify row count
        var countCmd = connection.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM messages";
        var count = (long)(await countCmd.ExecuteScalarAsync())!;
        Assert.Equal(1, count);

        // Verify sequence number
        var seqCmd = connection.CreateCommand();
        seqCmd.CommandText = "SELECT sequence_number FROM messages";
        var seqNum = (long)(await seqCmd.ExecuteScalarAsync())!;
        Assert.Equal(42, seqNum);
    }

    [Fact]
    public async Task ExportAsync_WithBody_IncludesBodyAndEncoding()
    {
        var messages = new[] { CreateMessage(body: """{"test": "value"}""") };
        var columns = new[] { "SequenceNumber" };
        var filePath = Path.Combine(_tempDir, "body.db");

        await ExportLoaded(messages, columns, filePath);

        await using var connection = new SqliteConnection($"Data Source={filePath}");
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT body, body_encoding FROM messages";
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();

        Assert.Contains("test", reader.GetString(0));
        Assert.Equal("text", reader.GetString(1));
    }

    [Fact]
    public async Task ExportAsync_BinaryBody_Base64Encodes()
    {
        var binaryData = new byte[] { 0x00, 0x01, 0xFF, 0xFE };
        var msg = new PeekedMessage(
            MessageId: "binary-msg",
            SequenceNumber: 1,
            EnqueuedTime: DateTimeOffset.UtcNow,
            Subject: null,
            DeliveryCount: 1,
            ContentType: null,
            CorrelationId: null,
            SessionId: null,
            TimeToLive: TimeSpan.FromHours(1),
            ScheduledEnqueueTime: null,
            ApplicationProperties: new Dictionary<string, object>(),
            Body: BinaryData.FromBytes(binaryData)
        );
        var filePath = Path.Combine(_tempDir, "binary.db");

        await ExportLoaded(new[] { msg }, new[] { "SequenceNumber" }, filePath);

        await using var connection = new SqliteConnection($"Data Source={filePath}");
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT body, body_encoding FROM messages";
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();

        var body = reader.GetString(0);
        var encoding = reader.GetString(1);

        Assert.Equal("base64", encoding);
        Assert.Equal(Convert.ToBase64String(binaryData), body);
    }

    [Fact]
    public async Task ExportAsync_WithApplicationProperties_CreatesPropertyColumns()
    {
        var appProps = new Dictionary<string, object>
        {
            ["CustomerId"] = "cust-123",
            ["OrderType"] = "urgent"
        };
        var messages = new[] { CreateMessage(appProps: appProps) };
        var columns = new[] { "SequenceNumber", "CustomerId", "OrderType" };
        var filePath = Path.Combine(_tempDir, "props.db");

        await ExportLoaded(messages, columns, filePath);

        await using var connection = new SqliteConnection($"Data Source={filePath}");
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT prop_customerid, prop_ordertype FROM messages";
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();

        Assert.Equal("cust-123", reader.GetString(0));
        Assert.Equal("urgent", reader.GetString(1));
    }

    [Fact]
    public async Task CollidingProperties_RoundTripOriginalNamesAndValues()
    {
        var props = new Dictionary<string, object>
        {
            ["error-code"] = "hyphen", ["error_code"] = "underscore", ["error_code_2"] = "ordinary",
            ["Subject"] = "custom subject"
        };
        var snapshot = new ExportSnapshot(new("profile", "queue", null, false), [CreateMessage(appProps: props)], []);
        var columns = props.Keys.Select(k => new ColumnConfig(k, true, true)).ToList();
        columns.Add(new("Subject", true));
        var path = Path.Combine(_tempDir, "properties.db");
        await _service.ExportAsync(snapshot, new(true, columns), path);

        await using var db = new SqliteConnection($"Data Source={path};Mode=ReadOnly");
        await db.OpenAsync();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT original_name, column_name FROM application_property_columns";
        var mapping = new Dictionary<string, string>();
        using (var rows = await cmd.ExecuteReaderAsync())
            while (await rows.ReadAsync()) mapping.Add(rows.GetString(0), rows.GetString(1));
        Assert.Equal(props.Count, mapping.Count);
        Assert.Equal("prop_error_code_2", mapping["error_code_2"]);
        foreach (var (name, value) in props)
        {
            cmd.CommandText = $"SELECT [{mapping[name]}] FROM messages";
            Assert.Equal(value, await cmd.ExecuteScalarAsync());
        }
        cmd.CommandText = "SELECT subject FROM messages";
        Assert.Equal("Test Subject", await cmd.ExecuteScalarAsync());
    }

    [Fact]
    public async Task ExportAsync_MultipleMessages_InsertsAll()
    {
        var messages = Enumerable.Range(1, 100)
            .Select(i => CreateMessage(sequenceNumber: i))
            .ToList();
        var columns = new[] { "SequenceNumber" };
        var filePath = Path.Combine(_tempDir, "multi.db");

        await ExportLoaded(messages, columns, filePath);

        await using var connection = new SqliteConnection($"Data Source={filePath}");
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM messages";
        var count = (long)(await cmd.ExecuteScalarAsync())!;

        Assert.Equal(100, count);
    }

    [Fact]
    public async Task ExportAsync_DateTimeFields_FormattedAsIso8601()
    {
        var enqueuedTime = new DateTimeOffset(2026, 1, 22, 14, 30, 52, TimeSpan.Zero);
        var scheduledTime = new DateTimeOffset(2026, 1, 23, 10, 0, 0, TimeSpan.Zero);
        var msg = new PeekedMessage(
            MessageId: "time-msg",
            SequenceNumber: 1,
            EnqueuedTime: enqueuedTime,
            Subject: null,
            DeliveryCount: 1,
            ContentType: null,
            CorrelationId: null,
            SessionId: null,
            TimeToLive: TimeSpan.FromHours(1),
            ScheduledEnqueueTime: scheduledTime,
            ApplicationProperties: new Dictionary<string, object>(),
            Body: BinaryData.FromString("{}")
        );
        var filePath = Path.Combine(_tempDir, "times.db");

        await ExportLoaded(new[] { msg }, new[] { "SequenceNumber", "Enqueued", "ScheduledEnqueue" }, filePath);

        await using var connection = new SqliteConnection($"Data Source={filePath}");
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT enqueued_time, scheduled_enqueue_time FROM messages";
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();

        Assert.Equal("2026-01-22T14:30:52.0000000+00:00", reader.GetString(0));
        Assert.Equal("2026-01-23T10:00:00.0000000+00:00", reader.GetString(1));
    }
}

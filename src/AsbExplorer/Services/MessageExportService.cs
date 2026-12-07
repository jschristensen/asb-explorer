using System.Text;
using AsbExplorer.Helpers;
using AsbExplorer.Models;
using Microsoft.Data.Sqlite;

namespace AsbExplorer.Services;

public class MessageExportService
{
    public async Task ExportAsync(
        ExportSnapshot snapshot,
        ExportOptions options,
        string filePath)
    {
        var messageList = options.ExportAll ? snapshot.Loaded : snapshot.Selected;
        var coreColumnsToInclude = options.SelectedColumns.Where(c => !c.IsApplicationProperty).Select(c => c.Name).ToList();
        var appPropsToInclude = MapApplicationProperties(options.SelectedColumns.Where(c => c.IsApplicationProperty).Select(c => c.Name));

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Pooling = false
        }.ToString());
        await connection.OpenAsync();

        await using var transaction = await connection.BeginTransactionAsync();

        await using (var metadata = connection.CreateCommand())
        {
            metadata.CommandText = """
                CREATE TABLE application_property_columns (original_name TEXT PRIMARY KEY, column_name TEXT NOT NULL UNIQUE);
                CREATE TABLE export_metadata (
                    connection_name TEXT NOT NULL, entity_path TEXT NOT NULL, topic_name TEXT,
                    is_dead_letter INTEGER NOT NULL, scope TEXT NOT NULL, exported_at_utc TEXT NOT NULL,
                    format_version INTEGER NOT NULL);
                INSERT INTO export_metadata VALUES ($connection, $entity, $topic, $dlq, $scope, $timestamp, 2);
                """;
            metadata.Parameters.AddWithValue("$connection", snapshot.Source.ConnectionName);
            metadata.Parameters.AddWithValue("$entity", snapshot.Source.EntityPath);
            metadata.Parameters.AddWithValue("$topic", (object?)snapshot.Source.TopicName ?? DBNull.Value);
            metadata.Parameters.AddWithValue("$dlq", snapshot.Source.IsDeadLetter);
            metadata.Parameters.AddWithValue("$scope", options.ExportAll ? "loaded" : "selected");
            metadata.Parameters.AddWithValue("$timestamp", DateTimeOffset.UtcNow.ToString("O"));
            await metadata.ExecuteNonQueryAsync();
        }

        await using (var mapping = connection.CreateCommand())
        {
            mapping.CommandText = "INSERT INTO application_property_columns VALUES ($original, $column)";
            foreach (var prop in appPropsToInclude)
            {
                mapping.Parameters.Clear();
                mapping.Parameters.AddWithValue("$original", prop.Name);
                mapping.Parameters.AddWithValue("$column", prop.SqlName);
                await mapping.ExecuteNonQueryAsync();
            }
        }

        // Create table
        var createTableSql = BuildCreateTableSql(coreColumnsToInclude, appPropsToInclude);
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = createTableSql;
            await cmd.ExecuteNonQueryAsync();
        }

        // Insert messages
        var insertSql = BuildInsertSql(coreColumnsToInclude, appPropsToInclude);
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = insertSql;

            foreach (var msg in messageList)
            {
                cmd.Parameters.Clear();
                AddParameters(cmd, msg, coreColumnsToInclude, appPropsToInclude);
                await cmd.ExecuteNonQueryAsync();
            }
        }

        await transaction.CommitAsync();
    }

    private sealed record PropertyColumn(string Name, string SqlName);

    private static List<PropertyColumn> MapApplicationProperties(IEnumerable<string> names)
    {
        var groups = names.Order(StringComparer.Ordinal).GroupBy(ExportColumnHelper.NormalizePropertyName).ToList();
        // Reserve every ordinary name first, so generated suffixes cannot displace another property.
        var reserved = groups.Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var columns = new List<PropertyColumn>();
        foreach (var group in groups)
        {
            var suffix = 1;
            foreach (var name in group)
            {
                var column = group.Key;
                if (suffix > 1)
                {
                    while (!reserved.Add(column = $"{group.Key}_{suffix}")) suffix++;
                }
                columns.Add(new(name, column));
                suffix++;
            }
        }
        return columns;
    }

    private static string BuildCreateTableSql(List<string> coreColumns, List<PropertyColumn> appProps)
    {
        var sb = new StringBuilder();
        sb.AppendLine("CREATE TABLE messages (");

        var columnDefs = new List<string>();

        foreach (var col in coreColumns)
        {
            var def = CoreColumnRegistry.Get(col)!;
            var constraint = col == "SequenceNumber" ? " PRIMARY KEY" : "";
            columnDefs.Add($"    {def.SqlName} {def.SqlType}{constraint}");
        }

        // Body columns are always included
        columnDefs.Add("    body TEXT");
        columnDefs.Add("    body_encoding TEXT");

        foreach (var prop in appProps)
        {
            var sqlName = prop.SqlName;
            columnDefs.Add($"    {sqlName} TEXT");
        }

        sb.AppendLine(string.Join(",\n", columnDefs));
        sb.Append(')');

        return sb.ToString();
    }

    private static string BuildInsertSql(List<string> coreColumns, List<PropertyColumn> appProps)
    {
        var columnNames = new List<string>();

        foreach (var col in coreColumns)
        {
            columnNames.Add(CoreColumnRegistry.Get(col)!.SqlName);
        }

        columnNames.Add("body");
        columnNames.Add("body_encoding");

        foreach (var prop in appProps)
        {
            columnNames.Add(prop.SqlName);
        }

        var paramNames = columnNames.Select(c => $"@{c}").ToList();

        return $"INSERT INTO messages ({string.Join(", ", columnNames)}) VALUES ({string.Join(", ", paramNames)})";
    }

    private static void AddParameters(
        SqliteCommand cmd,
        PeekedMessage msg,
        List<string> coreColumns,
        List<PropertyColumn> appProps)
    {
        foreach (var col in coreColumns)
        {
            var sqlName = CoreColumnRegistry.Get(col)!.SqlName;
            var value = CoreColumnValueExtractor.GetExportValue(msg, col);
            cmd.Parameters.AddWithValue($"@{sqlName}", value ?? DBNull.Value);
        }

        // Body - detect encoding
        var (bodyContent, bodyEncoding) = EncodeBody(msg.Body);
        cmd.Parameters.AddWithValue("@body", bodyContent);
        cmd.Parameters.AddWithValue("@body_encoding", bodyEncoding);

        foreach (var prop in appProps)
        {
            var sqlName = prop.SqlName;
            var value = msg.ApplicationProperties.TryGetValue(prop.Name, out var v) ? v?.ToString() : null;
            cmd.Parameters.AddWithValue($"@{sqlName}", (object?)value ?? DBNull.Value);
        }
    }

    private static (string Content, string Encoding) EncodeBody(BinaryData body)
    {
        try
        {
            var bytes = body.ToArray();
            var text = Encoding.UTF8.GetString(bytes);

            // Check for invalid UTF-8 sequences (replacement char)
            if (text.Contains('\uFFFD'))
            {
                return (Convert.ToBase64String(bytes), "base64");
            }

            return (text, "text");
        }
        catch
        {
            return (Convert.ToBase64String(body.ToArray()), "base64");
        }
    }
}

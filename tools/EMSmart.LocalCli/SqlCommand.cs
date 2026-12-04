using System.Globalization;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace EMSmart.LocalCli;

internal static class SqlCommand
{
    internal static async Task<int> RunAsync(CliOptions options, ProcessRunner processes, ConsoleOutput output,
        CancellationToken cancellationToken)
    {
        var db = Postgres.RequireSafeDatabase(options.ExplicitDb ?? throw new CliException("sql requires --db <db>."));
        var limit = options.IntegerOption("--limit", 50);
        var query = options.Value("--query");
        var file = options.Value("--file");
        if ((query is null) == (file is null))
        {
            throw new CliException("sql requires exactly one of --query or --file.");
        }

        var (statement, useJson) = PrepareQuery(query ?? await File.ReadAllTextAsync(file!, cancellationToken), limit);
        var result = await processes.RunAsync(BuildArguments(db, statement, useJson), timeoutSeconds: 45);
        if (!result.Ok)
        {
            throw new CliException($"Read-only SQL failed ({db}): {result.ErrorOutput.Trim()}");
        }

        var rows = useJson
            ? ParseJsonRows(result.Stdout)
            : ReadCsv(result.Stdout, limit);
        var truncated = rows.Length > limit;
        if (truncated)
        {
            rows = rows[..limit];
        }
        output.Result(new { ok = true, db, rowCount = rows.Length, truncated, rows }, FormatRows(rows, truncated));
        return 0;
    }

    internal static string[] BuildArguments(string db, string statement, bool useJson) =>
    [
        "docker", "exec", "-i", Postgres.Container, "psql", "-X", "-q", "-w", "-U", "postgres",
        "-d", Postgres.RequireSafeDatabase(db), "-v", "ON_ERROR_STOP=1",
        .. (useJson ? new[] { "-At" } : ["--csv", "-P", "footer=off"]),
        "-c", "SET SESSION CHARACTERISTICS AS TRANSACTION READ ONLY;",
        "-c", "SET standard_conforming_strings = on; SET SESSION AUTHORIZATION pg_read_all_data;",
        "-c", "BEGIN READ ONLY; SET LOCAL statement_timeout = '30s';",
        "-c", statement,
        "-c", "ROLLBACK;"
    ];

    internal static (string Statement, bool UseJson) PrepareQuery(string sql, int limit)
    {
        var (statement, command) = ParseStatement(sql);
        if (command is "SELECT" or "WITH" or "VALUES" or "TABLE")
        {
            return ($"""
                SELECT coalesce(pg_catalog.json_agg(_row), '[]'::json)
                FROM (
                    SELECT * FROM (
                        {statement}
                    ) AS _query
                    LIMIT {((long)limit + 1).ToString(CultureInfo.InvariantCulture)}
                ) AS _row;
                """, true);
        }
        if (command is "SHOW" or "EXPLAIN" or "INSERT" or "UPDATE" or "DELETE" or "MERGE" or "CREATE" or "ALTER" or "DROP" or "TRUNCATE")
        {
            // psql -c sends SQL directly to the server. Keep the prefix even for fallback commands.
            return ("/* e2 sql */\n" + statement, false);
        }
        throw new CliException("sql accepts SELECT, WITH, VALUES, TABLE, SHOW, or EXPLAIN queries.");
    }

    private static (string Statement, string Command) ParseStatement(string sql)
    {
        if (sql.Contains('\0'))
        {
            throw new CliException("SQL cannot contain a NUL character.");
        }
        string? command = null;
        var terminator = sql.Length;
        for (var i = 0; i < sql.Length;)
        {
            if (IsWhitespace(sql[i]))
            {
                i++;
                continue;
            }
            if (sql.AsSpan(i).StartsWith("--", StringComparison.Ordinal))
            {
                i = SkipLineComment(sql, i);
                continue;
            }
            if (sql.AsSpan(i).StartsWith("/*", StringComparison.Ordinal))
            {
                i = SkipBlockComment(sql, i + 2);
                continue;
            }
            if (terminator < sql.Length)
            {
                throw new CliException("sql accepts one statement. Remove the extra statement or semicolon.");
            }
            if (sql[i] == ';')
            {
                terminator = i++;
                continue;
            }
            if (sql[i] == '\\')
            {
                throw new CliException("psql commands are unavailable in e2 sql.");
            }
            if (IsIdentifierStart(sql[i]))
            {
                var start = i++;
                while (i < sql.Length && (IsIdentifierStart(sql[i]) || char.IsAsciiDigit(sql[i]) || sql[i] == '$'))
                {
                    i++;
                }
                var token = sql[start..i];
                command ??= token.ToUpperInvariant();
                if (token is "e" or "E" && i < sql.Length && sql[i] == '\'')
                {
                    i = SkipQuoted(sql, i, escape: true);
                }
                continue;
            }
            command ??= "";
            i = sql[i] switch
            {
                '\'' or '"' => SkipQuoted(sql, i, escape: false),
                '$' => SkipDollarQuoted(sql, i),
                _ => i + 1
            };
        }
        if (command is null)
        {
            throw new CliException("Provide a SQL query with --query or --file.");
        }
        return (sql[..terminator].Trim(), command);
    }

    private static bool IsIdentifierStart(char value) => char.IsAsciiLetter(value) || value == '_' || value >= '\u0080';

    private static bool IsWhitespace(char value) => value is ' ' or '\t' or '\r' or '\n' or '\f';

    private static int SkipLineComment(string sql, int index)
    {
        var end = sql.AsSpan(index).IndexOfAny('\r', '\n');
        return end < 0 ? sql.Length : index + end;
    }

    private static int SkipBlockComment(string sql, int index)
    {
        var depth = 1;
        while (index < sql.Length)
        {
            var rest = sql.AsSpan(index);
            if (rest.StartsWith("/*", StringComparison.Ordinal))
            {
                depth++;
                index += 2;
            }
            else if (rest.StartsWith("*/", StringComparison.Ordinal))
            {
                index += 2;
                if (--depth == 0)
                {
                    return index;
                }
            }
            else
            {
                index++;
            }
        }
        throw new CliException("Unterminated SQL block comment.");
    }

    private static int SkipQuoted(string sql, int index, bool escape)
    {
        var quote = sql[index++];
        while (index < sql.Length)
        {
            var current = sql[index++];
            if (escape && current == '\\')
            {
                index++;
            }
            else if (current == quote)
            {
                if (index == sql.Length || sql[index] != quote)
                {
                    if (escape && ContinueEscapeString(sql, index) is int next)
                    {
                        index = next;
                        continue;
                    }
                    return index;
                }
                index++;
            }
        }
        throw new CliException("Unterminated quoted SQL value.");
    }

    private static int? ContinueEscapeString(string sql, int index)
    {
        // PostgreSQL keeps the E-string escape rules across newline-separated literals.
        var newline = false;
        while (index < sql.Length)
        {
            if (IsWhitespace(sql[index]))
            {
                newline |= sql[index++] is '\r' or '\n';
            }
            else if (sql.AsSpan(index).StartsWith("--", StringComparison.Ordinal))
            {
                index = SkipLineComment(sql, index);
            }
            else
            {
                return newline && sql[index] == '\'' ? index + 1 : null;
            }
        }
        return null;
    }

    private static int SkipDollarQuoted(string sql, int index)
    {
        var end = index + 1;
        if (end < sql.Length && IsIdentifierStart(sql[end]))
        {
            do
            {
                end++;
            } while (end < sql.Length && (IsIdentifierStart(sql[end]) || char.IsAsciiDigit(sql[end])));
        }
        if (end == sql.Length || sql[end] != '$')
        {
            return index + 1;
        }
        var delimiter = sql[index..(end + 1)];
        var close = sql.IndexOf(delimiter, end + 1, StringComparison.Ordinal);
        return close >= 0 ? close + delimiter.Length : throw new CliException("Unterminated dollar-quoted SQL value.");
    }

    internal static JsonElement[] ParseJsonRows(string stdout) =>
        string.IsNullOrWhiteSpace(stdout)
            ? []
            : JsonSerializer.Deserialize<JsonElement[]>(stdout) ?? [];

    private static JsonElement[] ReadCsv(string csv, int limit)
    {
        using var text = new StringReader(csv);
        using var parser = new TextFieldParser(text) { TrimWhiteSpace = false };
        parser.SetDelimiters(",");
        var columns = parser.ReadFields() ?? [];
        var rows = new List<JsonElement>();
        while (!parser.EndOfData && rows.Count <= limit && parser.ReadFields() is { } values)
        {
            var row = new Dictionary<string, string>();
            for (var i = 0; i < columns.Length; i++)
            {
                row[columns[i]] = values[i];
            }
            rows.Add(JsonSerializer.SerializeToElement(row));
        }
        return [.. rows];
    }

    private static string FormatRows(JsonElement[] rows, bool truncated)
    {
        if (rows.Length == 0)
        {
            return "(0 rows)";
        }
        var lines = rows.Select(row => row.EnumerateObject().Select(property =>
            property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString()!.Replace("\r", "\\r").Replace("\n", "\\n")
                : property.Value.GetRawText()).ToArray()).ToList();
        lines.Insert(0, rows[0].EnumerateObject().Select(property => property.Name).ToArray());
        var widths = Enumerable.Range(0, lines[0].Length).Select(i => lines.Max(line => line[i].Length)).ToArray();
        var table = lines.Select(line => string.Join(" | ", line.Select((cell, i) => cell.PadRight(widths[i])))).ToList();
        table.Insert(1, string.Join("-+-", widths.Select(width => new string('-', width))));
        table.Add($"({rows.Length} rows{(truncated ? ", more available" : "")})");
        return string.Join(Environment.NewLine, table);
    }
}

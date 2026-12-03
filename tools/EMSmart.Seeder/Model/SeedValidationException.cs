using Microsoft.EntityFrameworkCore;

namespace EMSmart.Seeder.Model;

public sealed class SeedValidationException(
    string step, string? entity, string? property, string message, string? hint = null,
    string code = "seed_validation") : Exception(message)
{
    public SeedError Error { get; } = new(code, step, entity, property, message, hint);
}

public sealed record SeedError(string Code, string Step, string? Entity, string? Property, string Message, string? Hint)
{
    internal static SeedError FromException(Exception exception, string step) => exception switch
    {
        SeedValidationException validation => validation.Error,
        DbUpdateException { InnerException: Npgsql.PostgresException postgres } update => new(
            postgres.SqlState, step, postgres.TableName ?? update.Entries.FirstOrDefault()?.Metadata.ClrType.Name,
            postgres.ColumnName, postgres.MessageText,
            postgres.ConstraintName is null ? null : $"Check database constraint '{postgres.ConstraintName}'."),
        Npgsql.PostgresException postgres => new(
            postgres.SqlState, step, postgres.TableName, postgres.ColumnName, postgres.MessageText, postgres.ConstraintName),
        OperationCanceledException => new("cancelled", step, null, null, "The seed operation was cancelled.", null),
        InvalidOperationException invalid when invalid.Message.Contains("Database guard rejected target database name", StringComparison.Ordinal) =>
            new("seed_failed", step, null, "db", invalid.Message,
                "Use a database name ending in -local, -dev, -test, or -tests (e.g. my-ticket-local)."),
        _ => new("seed_failed", step, null, null, exception.Message, null)
    };
}

using EMSmart.Seeder.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EMSmart.Seeder.Infrastructure;

internal static class SeedMigrations
{
    public static async Task EnsureAsync(DbContext db, CancellationToken ct, bool apply = true)
    {
        var hasMigrations = db.Database.GetMigrations().Any();
        if (hasMigrations && apply)
        {
            await db.Database.MigrateAsync(ct);
            return;
        }

        if (!await db.GetService<IHistoryRepository>().ExistsAsync(ct) ||
            (hasMigrations && (await db.Database.GetPendingMigrationsAsync(ct)).Any()))
        {
            throw MigrationRequired("The database schema needs migrations. Run development/e2 migrate before seeding.");
        }
    }

    public static SeedValidationException MigrationRequired(string message) =>
        new("migrate", null, null, message,
            "Run 'development/e2 db-init --db <name>' to create and migrate a local database, or 'development/e2 migrate --db <name>' for an existing one, then seed again.",
            "migrations_required");
}

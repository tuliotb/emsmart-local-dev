using System.Diagnostics;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

/// <summary>
/// Base class for seed data scenarios.
/// Provides consistent logging, timing, and helper methods.
/// </summary>
public abstract class ScenarioBase
{
    protected readonly BuilderContext _context;

    protected ScenarioBase(BuilderContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Override this to provide a friendly scenario name for console output
    /// </summary>
    protected abstract string ScenarioName { get; }

    /// <summary>
    /// Execute the scenario with automatic logging and timing
    /// </summary>
    internal async Task Execute()
    {
        _context.CancellationToken.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();
        Console.WriteLine($"🌱 Seeding {ScenarioName}...");

        try
        {
            await ExecuteCore();
            _context.CancellationToken.ThrowIfCancellationRequested();
            stopwatch.Stop();
            Console.WriteLine($"✅ {ScenarioName} seeded successfully ({stopwatch.ElapsedMilliseconds}ms)");
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            Console.WriteLine($"❌ {ScenarioName} failed: {ex.Message}");
            throw;
        }
    }

    /// <summary>
    /// Override this to implement the scenario logic
    /// </summary>
    protected abstract Task ExecuteCore();

    /// <summary>
    /// Helper to create multiple entities with default settings
    /// </summary>
    protected async Task<List<TEntity>> CreateMany<TEntity>(int count) where TEntity : class
    {
        return await _context.CreateMany<TEntity>(count);
    }

    /// <summary>
    /// Helper to create multiple entities with customization
    /// </summary>
    protected async Task<List<TEntity>> CreateMany<TEntity>(
        int count,
        Func<EntityBuilderBase<TEntity>, int, EntityBuilderBase<TEntity>> customization) where TEntity : class
    {
        return await _context.CreateMany<TEntity>(count, customization);
    }
}
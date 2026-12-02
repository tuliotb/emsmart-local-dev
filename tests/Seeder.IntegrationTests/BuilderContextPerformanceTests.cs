using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmart.Seeder.IntegrationTests;

public class BuilderContextPerformanceTests
{
    [Fact]
    public void Register_SameReferenceTwice_DoesNotInflateCountsOrNaturalKeys()
    {
        var context = CreateContext();
        var entity = new CacheEntity { Name = "unique" };

        context.Register(entity);
        context.Register(entity);

        Assert.Single(context.GetCreated<CacheEntity>());
        Assert.Equal(1, context.GetCreatedCounts()[nameof(CacheEntity)]);
        Assert.Equal(new[] { "CacheEntity.Name=unique" }, context.GetCreatedNaturalKeys());
    }

    [Fact]
    public void Register_DifferentReferences_KeepsEachEntity()
    {
        var context = CreateContext();
        var first = new CacheEntity { Name = "first" };
        var second = new CacheEntity { Name = "second" };

        context.Register(first);
        context.Register(second);

        Assert.Equal(new[] { first, second }, context.GetCreated<CacheEntity>());
        Assert.Equal(2, context.GetCreatedCounts()[nameof(CacheEntity)]);
    }

    [Fact]
    public void CachedLookups_UseRegisteredEntities()
    {
        var context = CreateContext();
        var active = new CacheEntity { Name = "active", IsActive = true };
        var inactive = new CacheEntity { Name = "inactive", IsActive = false };
        context.Register(active);
        context.Register(inactive);

        Assert.Contains(context.GetRandom<CacheEntity>(), new[] { active, inactive });
        Assert.Equal(new[] { active }, context.GetFiltered<CacheEntity>(entity => entity.IsActive));
        Assert.True(context.HasCreated<CacheEntity>());
        Assert.False(context.HasCreated<OtherCacheEntity>());
    }

    [Fact]
    public void ClearCache_ClearsEntitiesAndReferenceIndex()
    {
        var context = CreateContext();
        var entity = new CacheEntity { Name = "cleared" };
        context.Register(entity);

        context.ClearCache();
        Assert.Empty(context.GetCreated<CacheEntity>());
        Assert.Empty(context.GetCreatedNaturalKeys());

        context.Register(entity);

        Assert.Single(context.GetCreated<CacheEntity>());
        Assert.Equal(new[] { "CacheEntity.Name=cleared" }, context.GetCreatedNaturalKeys());
        Assert.True(context.HasCreated<CacheEntity>());
    }

    private static BuilderContext CreateContext() => new(null!);

    private sealed class CacheEntity
    {
        public string? Name { get; init; }
        public bool IsActive { get; init; }
    }

    private sealed class OtherCacheEntity;
}
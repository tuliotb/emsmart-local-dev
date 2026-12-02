using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class LevelOfServiceBuilder : EntityBuilderBase<LevelOfService>
{
    public LevelOfServiceBuilder(BuilderContext context) : base(context)
    {
    }

    public override LevelOfService BuildDefault()
    {
        // Generate unique level name by adding a random number
        var baseLevels = new[] { "BLS", "ALS1", "ALS2", "SCT", "PI", "EMT", "PARA", "CCT" };
        var uniqueName = _faker.PickRandom(baseLevels) + "-" + _faker.Random.Number(100, 999);

        return new LevelOfService
        {
            Name = uniqueName,
            IsEnabled = true,
            IsAppliedToAllProviders = true
        };
    }

    public LevelOfServiceBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    /// <summary>
    /// Enables this level of service.
    /// </summary>
    public LevelOfServiceBuilder Enable() =>
        SetFlag<LevelOfServiceBuilder>(e => e.IsEnabled = true);

    /// <summary>
    /// Disables this level of service.
    /// </summary>
    public LevelOfServiceBuilder Disable() =>
        SetFlag<LevelOfServiceBuilder>(e => e.IsEnabled = false);
}
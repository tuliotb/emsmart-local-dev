using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class ChargeTypeBuilder : EntityBuilderBase<ChargeType>
{
    public ChargeTypeBuilder(BuilderContext context) : base(context)
    {
    }

    public override ChargeType BuildDefault()
    {
        var types = new[] { "Base Rate", "Mileage", "Supplies", "Oxygen", "ALS", "BLS", "Waiting Time", "After Hours", "Equipment", "Medication" };

        // Generate unique charge type name by adding a random number
        var baseName = _faker.PickRandom(types);
        var uniqueName = baseName + " " + _faker.Random.Number(100, 999);

        return new ChargeType
        {
            Name = uniqueName,
            IsEnabled = true
        };
    }

    public ChargeTypeBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    /// <summary>
    /// Enables this charge type.
    /// </summary>
    public ChargeTypeBuilder Enable() =>
        SetFlag<ChargeTypeBuilder>(e => e.IsEnabled = true);

    /// <summary>
    /// Disables this charge type.
    /// </summary>
    public ChargeTypeBuilder Disable() =>
        SetFlag<ChargeTypeBuilder>(e => e.IsEnabled = false);
}
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class PatientGroupCategoryBuilder : EntityBuilderBase<PatientGroupCategory>
{
    public PatientGroupCategoryBuilder(BuilderContext context) : base(context)
    {
    }

    public override PatientGroupCategory BuildDefault()
    {
        var name = $"Category {_faker.Random.AlphaNumeric(6)}";

        return new PatientGroupCategory
        {
            Name = name,
            IsEnabled = true
        };
    }

    public PatientGroupCategoryBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    public PatientGroupCategoryBuilder Enable() =>
        SetFlag<PatientGroupCategoryBuilder>(e => e.IsEnabled = true);

    public PatientGroupCategoryBuilder Disable() =>
        SetFlag<PatientGroupCategoryBuilder>(e => e.IsEnabled = false);
}
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class PatientGroupBuilder : EntityBuilderBase<PatientGroup>
{
    public PatientGroupBuilder(BuilderContext context) : base(context)
    {
    }

    public override PatientGroup BuildDefault()
    {
        var name = $"Group {_faker.Random.AlphaNumeric(6)}";
        var category = _context.GetRandom<PatientGroupCategory>();

        return new PatientGroup
        {
            Name = name,
            PatientGroupCategory = category,
            PatientGroupCategoryId = category?.Id,
            IsEnabled = true,
            IntegrationId = _faker.Random.Number(1000, 999999)
        };
    }

    public PatientGroupBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    public PatientGroupBuilder WithCategory(PatientGroupCategory category)
    {
        LazyInit();
        _entity!.PatientGroupCategory = category;
        _entity!.PatientGroupCategoryId = category.Id;
        return this;
    }

    public PatientGroupBuilder Enable() =>
        SetFlag<PatientGroupBuilder>(e => e.IsEnabled = true);

    public PatientGroupBuilder Disable() =>
        SetFlag<PatientGroupBuilder>(e => e.IsEnabled = false);
}
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class ProcessingCenterBuilder : EntityBuilderBase<ProcessingCenter>
{
    public ProcessingCenterBuilder(BuilderContext context) : base(context)
    {
    }

    public override ProcessingCenter BuildDefault()
    {
        return new ProcessingCenter
        {
            Name = _faker.Company.CompanyName() + " Processing Center",
            IsEnabled = true
        };
    }

    public ProcessingCenterBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    /// <summary>
    /// Enables this processing center.
    /// </summary>
    public ProcessingCenterBuilder Enable() =>
        SetFlag<ProcessingCenterBuilder>(e => e.IsEnabled = true);

    /// <summary>
    /// Disables this processing center.
    /// </summary>
    public ProcessingCenterBuilder Disable() =>
        SetFlag<ProcessingCenterBuilder>(e => e.IsEnabled = false);
}
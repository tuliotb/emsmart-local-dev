using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class StepBuilder : EntityBuilderBase<Step>
{
    public StepBuilder(BuilderContext context) : base(context)
    {
    }

    public override Step BuildDefault()
    {
        // Step Name has max length of 32 in DB
        var stepName = "Step " + _faker.Random.Number(1, 999);
        return new Step
        {
            Name = stepName,
            IsEnabled = true
        };
    }

    public StepBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    /// <summary>
    /// Enables this step.
    /// </summary>
    public StepBuilder Enable() =>
        SetFlag<StepBuilder>(e => e.IsEnabled = true);

    /// <summary>
    /// Disables this step.
    /// </summary>
    public StepBuilder Disable() =>
        SetFlag<StepBuilder>(e => e.IsEnabled = false);
}
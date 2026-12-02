using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class EncounterNoteCategoryBuilder : EntityBuilderBase<EncounterNoteCategory>
{
    private static readonly string[] _categoryNames =
    {
        "Billing",
        "Clinical",
        "General",
        "Documentation",
        "Audit",
        "Payor Follow-Up",
        "Patient Contact",
        "Medical Necessity"
    };

    public EncounterNoteCategoryBuilder(BuilderContext context) : base(context)
    {
    }

    public override EncounterNoteCategory BuildDefault()
    {
        return new EncounterNoteCategory
        {
            Name = $"{_faker.PickRandom(_categoryNames)} {_faker.Random.Number(100, 999)}",
            Type = _faker.Random.Enum<EncounterNoteCategoryType>(),
            IsEnabled = true,
            IsAcceptingResponses = true
        };
    }

    public EncounterNoteCategoryBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    public EncounterNoteCategoryBuilder WithType(EncounterNoteCategoryType type)
    {
        LazyInit();
        _entity!.Type = type;
        return this;
    }

    /// <summary>
    /// Enables this encounter note category.
    /// </summary>
    public EncounterNoteCategoryBuilder Enable() =>
        SetFlag<EncounterNoteCategoryBuilder>(e => e.IsEnabled = true);

    /// <summary>
    /// Disables this encounter note category.
    /// </summary>
    public EncounterNoteCategoryBuilder Disable() =>
        SetFlag<EncounterNoteCategoryBuilder>(e => e.IsEnabled = false);

    /// <summary>
    /// Enables accepting responses for this category.
    /// </summary>
    public EncounterNoteCategoryBuilder EnableAcceptingResponses() =>
        SetFlag<EncounterNoteCategoryBuilder>(e => e.IsAcceptingResponses = true);

    /// <summary>
    /// Disables accepting responses for this category.
    /// </summary>
    public EncounterNoteCategoryBuilder DisableAcceptingResponses() =>
        SetFlag<EncounterNoteCategoryBuilder>(e => e.IsAcceptingResponses = false);
}
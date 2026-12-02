using System.Linq;
using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class EncounterNoteBuilder : EntityBuilderBase<EncounterNote>
{
    public EncounterNoteBuilder(BuilderContext context) : base(context)
    {
    }

    public override EncounterNote BuildDefault()
    {
        var category = _context.GetRandom<EncounterNoteCategory>();
        if (category == null)
        {
            category = new EncounterNoteCategoryBuilder(_context)
                .WithName("General")
                .WithType(EncounterNoteCategoryType.Encounter_Note)
                .Enable()
                .EnableAcceptingResponses()
                .BuildWithoutSave();

            _context.Register(category);
        }

        return new EncounterNote
        {
            EncounterNoteCategory = category,
            StandardNoteId = null,
            Note = _faker.Lorem.Paragraph(),
            CreatedByUserOrSource = _faker.Internet.UserName(),
            CreatedByUserId = null,
            CreatedAtTimestamp = _faker.Date.Recent(30).SetKindUnspecified(),
            UpdatedByUserOrSource = _faker.Internet.UserName(),
            UpdatedByUserId = null,
            UpdatedAtTimestamp = _faker.Date.Recent(30).SetKindUnspecified()
        };
    }

    public EncounterNoteBuilder WithNote(string note)
    {
        LazyInit();
        _entity!.Note = note;
        return this;
    }

    public EncounterNoteBuilder WithEncounter(Encounter encounter)
    {
        LazyInit();
        _entity!.Encounter = encounter;
        _entity!.EncounterId = encounter.Id;
        return this;
    }

    /// <summary>
    /// Sets the encounter by ID.
    /// </summary>
    public EncounterNoteBuilder WithEncounterId(int encounterId)
    {
        LazyInit();
        _entity!.EncounterId = encounterId;
        return this;
    }

    public EncounterNoteBuilder WithCategory(EncounterNoteCategory category)
    {
        LazyInit();
        _entity!.EncounterNoteCategory = category;
        return this;
    }

    public EncounterNoteBuilder WithCategory(int categoryId)
    {
        LazyInit();
        _entity!.EncounterNoteCategoryId = categoryId;
        return this;
    }

    public EncounterNoteBuilder WithCreatedBy(string username)
    {
        LazyInit();
        _entity!.CreatedByUserOrSource = username;
        return this;
    }

    public EncounterNoteBuilder WithCreatedByUser(int userId, string username)
    {
        LazyInit();
        _entity!.CreatedByUserId = userId;
        _entity!.CreatedByUserOrSource = username;
        _entity!.UpdatedByUserId = userId;
        _entity!.UpdatedByUserOrSource = username;
        return this;
    }

    public EncounterNoteBuilder WithStandardNote(StandardNote standardNote)
    {
        LazyInit();
        _entity!.StandardNote = standardNote;
        return this;
    }

    public EncounterNoteBuilder WithCreatedAt(DateTime timestamp)
    {
        LazyInit();
        _entity!.CreatedAtTimestamp = timestamp.SetKindUnspecified();
        return this;
    }

    /// <summary>
    /// Set category to "Eligibility Verification"
    /// Creates the category if it doesn't exist using the builder pattern
    /// EF Core will handle saving the category and setting the FK when the parent saves
    /// </summary>
    public EncounterNoteBuilder WithEligibilityVerificationCategory()
    {
        LazyInit();

        // Check if category already exists in the context
        var existingCategories = _context.GetCreated<EncounterNoteCategory>();
        var category = existingCategories.FirstOrDefault(c => c.Name == "Eligibility Verification");

        // Create using builder if it doesn't exist
        if (category == null)
        {
            category = new EncounterNoteCategoryBuilder(_context)
                .WithName("Eligibility Verification")
                .Enable()
                .WithType(EncounterNoteCategoryType.Encounter_Note)
                .EnableAcceptingResponses()
                .BuildWithoutSave();

            // Register in context for future lookups
            _context.Register(category);
        }

        // Set navigation property only - EF Core will handle the FK
        _entity!.EncounterNoteCategory = category;

        return this;
    }

    public override async Task<EncounterNote> Build()
    {
        LazyInit();

        // Validate required FK - EncounterId is required per EF config
        if (_entity!.Encounter == null && _entity.EncounterId == 0)
        {
            throw new InvalidOperationException(
                "Encounter must be set on EncounterNote. Use WithEncounter() or WithEncounterId().");
        }

        // Auto-select a category if not set
        if (_entity!.EncounterNoteCategoryId == 0 && _entity.EncounterNoteCategory == null)
        {
            var category = _context.GetRandom<EncounterNoteCategory>();
            if (category == null)
            {
                throw new InvalidOperationException(NoEntitiesFoundMessage<EncounterNoteCategory>());
            }

            _entity!.EncounterNoteCategory = category;
        }

        return await base.Build();
    }
}
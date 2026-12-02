using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class TrackStepConfigurationBuilder : EntityBuilderBase<TrackStepConfiguration>
{
    public TrackStepConfigurationBuilder(BuilderContext context) : base(context)
    {
    }

    public override TrackStepConfiguration BuildDefault()
    {
        var track = _context.GetRandom<Track>();
        var step = _context.GetRandom<Step>();

        return new TrackStepConfiguration
        {
            Track = track,
            TrackId = track?.Id ?? 0,
            Step = step,
            StepId = step?.Id ?? 0,
            Order = 1,
            AfterNumberOfDays = 0,
            IsAgingReset = false,
            IsSetInCollections = false,
            IsSetInWageGarnishment = false,
            IsSetInDebtSetOff = false,
            IsEncounterForSubmissionTypeQueued = false,
            IsInterestChargeAdded = false
        };
    }

    public TrackStepConfigurationBuilder WithTrack(Track track)
    {
        LazyInit();
        _entity!.Track = track;
        _entity!.TrackId = track.Id;
        return this;
    }

    public TrackStepConfigurationBuilder WithStep(Step step)
    {
        LazyInit();
        _entity!.Step = step;
        _entity!.StepId = step.Id;
        return this;
    }

    public TrackStepConfigurationBuilder WithOrder(short order)
    {
        LazyInit();
        _entity!.Order = order;
        return this;
    }

    public TrackStepConfigurationBuilder WithAfterNumberOfDays(short days)
    {
        LazyInit();
        _entity!.AfterNumberOfDays = days;
        return this;
    }

    public override async Task<TrackStepConfiguration> Build()
    {
        LazyInit();

        if (_entity!.Track == null && _entity.TrackId == 0)
        {
            var track = _context.GetRandom<Track>()
                ?? throw new InvalidOperationException(NoEntitiesFoundMessage<Track>());
            _entity.Track = track;
        }

        if (_entity!.Step == null && _entity.StepId == 0)
        {
            var step = _context.GetRandom<Step>()
                ?? throw new InvalidOperationException(NoEntitiesFoundMessage<Step>());
            _entity.Step = step;
        }

        return await base.Build();
    }
}
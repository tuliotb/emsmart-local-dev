using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class TrackBuilder : EntityBuilderBase<Track>
{
    public TrackBuilder(BuilderContext context) : base(context)
    {
    }

    public override Track BuildDefault()
    {
        // Track Name has max length of 32 in DB
        // Generate unique track name by adding a random number
        var department = _faker.Commerce.Department();
        var suffix = " " + _faker.Random.Number(100, 999);

        // Truncate department to fit within 32 chars (32 - suffix length = 28)
        var maxDeptLength = 32 - suffix.Length;
        if (department.Length > maxDeptLength)
        {
            department = department.Substring(0, maxDeptLength);
        }

        var uniqueName = department + suffix;

        return new Track
        {
            Name = uniqueName,
            Type = _faker.Random.Enum<TrackType>(),
            IsEnabled = true,
            IsTimePaymentTrack = false,
            IsStatementNeverSent = false,
            IsAppliedToAllProviders = true,
            IsEncounterMovedToNextTrack = false,
            IsInterestChargeAdded = false
        };
    }

    // Fluent customization methods
    public TrackBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    public TrackBuilder WithType(TrackType type)
    {
        LazyInit();
        _entity!.Type = type;
        return this;
    }

    /// <summary>
    /// Enables this track.
    /// </summary>
    public TrackBuilder Enable() =>
        SetFlag<TrackBuilder>(e => e.IsEnabled = true);

    /// <summary>
    /// Disables this track.
    /// </summary>
    public TrackBuilder Disable() =>
        SetFlag<TrackBuilder>(e => e.IsEnabled = false);

    /// <summary>
    /// Sets the interest charge to add when IsInterestChargeAdded is true.
    /// </summary>
    public TrackBuilder WithInterestCharge(Charge charge)
    {
        LazyInit();
        _entity!.Charge = charge;
        _entity!.InterestChargeId = charge.Id;
        return this;
    }

    /// <summary>
    /// Sets the next track to move encounters to when IsEncounterMovedToNextTrack is true.
    /// </summary>
    public TrackBuilder WithNextTrack(Track nextTrack)
    {
        LazyInit();
        _entity!.NextTrack = nextTrack;
        _entity!.NextTrackId = nextTrack.Id;
        return this;
    }

    /// <summary>
    /// Sets the number of days after which encounters are moved to the next track.
    /// Must be between 0 and 999 (enforced by DB check constraint).
    /// </summary>
    public TrackBuilder WithAfterNumberOfDays(short? days)
    {
        LazyInit();
        if (days.HasValue && (days.Value < 0 || days.Value > 999))
        {
            throw new ArgumentOutOfRangeException(nameof(days),
                "AfterNumberOfDays must be between 0 and 999 (DB check constraint: ck_track__after_number_of_days)");
        }
        _entity!.AfterNumberOfDays = days;
        return this;
    }

    /// <summary>
    /// Enables moving encounters to the next track after specified days.
    /// </summary>
    public TrackBuilder EnableMoveToNextTrack(Track nextTrack, short afterDays)
    {
        return this
            .WithNextTrack(nextTrack)
            .WithAfterNumberOfDays(afterDays)
            .SetFlag<TrackBuilder>(e => e.IsEncounterMovedToNextTrack = true);
    }

    /// <summary>
    /// Enables adding interest charges.
    /// </summary>
    public TrackBuilder EnableInterestCharges(Charge interestCharge)
    {
        return this
            .WithInterestCharge(interestCharge)
            .SetFlag<TrackBuilder>(e => e.IsInterestChargeAdded = true);
    }
}
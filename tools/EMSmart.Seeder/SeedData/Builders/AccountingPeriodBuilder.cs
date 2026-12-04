using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class AccountingPeriodBuilder : EntityBuilderBase<AccountingPeriod>
{
    public AccountingPeriodBuilder(BuilderContext context) : base(context)
    {
    }

    public override AccountingPeriod BuildDefault()
    {
        var startDate = _faker.Date.Past(2).SetKindUnspecified();
        var endDate = startDate.AddMonths(1);

        // Format: YYYYMM (6 chars, matches regex: ^[-]{0,1}[0-9]{4}[0-1]{1}[0-9]{1}$)
        var name = $"{startDate.Year:D4}{startDate.Month:D2}";

        return new AccountingPeriod
        {
            ProviderId = _context.GetRandom<Provider>()?.Id,
            Name = name,
            StartDate = startDate,
            EndDate = endDate,
            IsOpen = _faker.Random.Bool()
        };
    }

    public AccountingPeriodBuilder WithProvider(Provider provider)
    {
        LazyInit();
        _entity!.Provider = provider;
        _entity.ProviderId = provider.Id;
        return this;
    }

    public AccountingPeriodBuilder ForDate(DateTime date)
    {
        LazyInit();
        var start = new DateTime(date.Year, date.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var end = start.AddMonths(1).AddDays(-1);
        _entity!.Name = $"{start.Year:D4}{start.Month:D2}";
        _entity.StartDate = start;
        _entity.EndDate = end;
        return this;
    }

    public override async Task<AccountingPeriod> Build()
    {
        LazyInit();

        // Auto-select required lookup entity if not set
        if ((_entity!.ProviderId == null || _entity.ProviderId == 0) && _entity.Provider == null)
        {
            var provider = _context.GetRandom<Provider>();
            if (provider == null)
            {
                throw new InvalidOperationException(NoEntitiesFoundMessage<Provider>());
            }

            _entity.Provider = provider;
        }

        return await base.Build();
    }

    /// <summary>
    /// Opens this accounting period.
    /// </summary>
    public AccountingPeriodBuilder Open() =>
        SetFlag<AccountingPeriodBuilder>(e => e.IsOpen = true);

    /// <summary>
    /// Closes this accounting period.
    /// </summary>
    public AccountingPeriodBuilder Close() =>
        SetFlag<AccountingPeriodBuilder>(e => e.IsOpen = false);
}
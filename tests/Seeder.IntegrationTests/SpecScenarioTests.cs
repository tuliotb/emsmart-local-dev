using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Specs;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence;
using EMSmartApi.Infrastructure.Persistence.Interceptors;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class SpecScenarioTests
{
    [Fact]
    public async Task NamedPayorUsesCanonicalAliasTypeAndState()
    {
        await using var db = CreateContext();
        var scenario = await CreateScenarioAsync(db);
        var fixture = new PayorSpec("Example Plan", "selfpay", "fl");
        var payor = await scenario.EnsurePayorAsync(fixture, CancellationToken.None);
        var reused = await scenario.EnsurePayorAsync(fixture with { Name = "eXample PLAN" }, CancellationToken.None);

        Assert.Equal("Example Plan", payor.InternalName);
        Assert.Equal("Example Plan", payor.ExternalName);
        Assert.Equal(UsStateCode.FL, payor.PrimaryState);
        Assert.Equal("Self-Pay", (await db.PayorTypes.FindAsync(payor.PayorTypeId))?.Name);
        Assert.True(payor.IsSelfPay);
        Assert.Same(payor, reused);
    }

    [Fact]
    public async Task AliasCreatesAStateScopedPayorWithoutChangingTheReference()
    {
        await using var db = CreateContext();
        var scenario = await CreateScenarioAsync(db);
        var reference = await scenario.EnsurePayorAsync(new PayorSpec("NC Plan", "Commercial", "NC"), CancellationToken.None);
        var fixture = new PayorSpec(Alias: "Commercial", State: "FL");
        var payor = await scenario.EnsurePayorAsync(fixture, CancellationToken.None);

        Assert.Equal("FL COMMERCIAL", payor.InternalName);
        Assert.Equal(UsStateCode.FL, payor.PrimaryState);
        Assert.Equal(UsStateCode.NC, reference.PrimaryState);
        Assert.Equal(reference.PayorTypeId, payor.PayorTypeId);
        Assert.Same(payor, await scenario.EnsurePayorAsync(fixture, CancellationToken.None));
    }

    [Fact]
    public async Task DefaultSelfPayReusesExistingBillPatientEvenWhenPayorTypeDiffers()
    {
        await using var db = CreateContext();
        var scenario = await CreateScenarioAsync(db);
        var otherType = new PayorType { Name = "Commercial 123", PaymentSourceCode = "C1", IsEnabled = true };
        db.PayorTypes.Add(otherType);
        var existing = new Payor
        {
            InternalName = "BILL PATIENT",
            ExternalName = "BILL PATIENT",
            PayorType = otherType,
            PayorFinancialClassId = db.PayorFinancialClasses.First().Id,
            IsEnabled = true
        };
        db.Payors.Add(existing);
        await db.SaveChangesAsync();

        var resolved = await scenario.EnsurePayorAsync(new PayorSpec(), CancellationToken.None);

        Assert.Same(existing, resolved);
        Assert.Single(db.Payors, p => p.InternalName == "BILL PATIENT");
    }

    [Theory]
    [InlineData(null, 2.5, 2.5, 25000, 62500)]
    [InlineData(18.41, 2.5, 2.5, 1841, 4603)]
    [InlineData(null, 2.505, 2.51, 25000, 62750)]
    public async Task ChargeStoresUnitPriceQuantityAndRoundedBalance(double? price, double quantity, double storedQuantity,
        int cents, int balance)
    {
        await using var db = CreateContext();
        var scenario = await CreateScenarioAsync(db);
        var provider = new Provider();
        var encounter = new Encounter { Provider = provider, Status = EncounterStatus.Approved };
        var hcpcs = new HcpcsCode { Code = "A0428" };
        db.AddRange(encounter, new Charge { HcpcsCode = hcpcs }, new AccountingPeriod { Provider = provider, IsOpen = true });
        await db.SaveChangesAsync();

        await scenario.AddChargeAsync(encounter, provider, new ChargeSpec
        {
            Hcpcs = "a0428", Quantity = (decimal)quantity, UnitPrice = (decimal?)price
        }, 1, CancellationToken.None);

        var transaction = Assert.Single(db.EncounterTransactions);
        Assert.Equal(balance, transaction.BalanceAmount);
        Assert.Equal(EncounterTransactionType.Charge, transaction.Type);
        Assert.Equal(EncounterTransactionStatus.Posted, transaction.Status);
        var attribute = Assert.Single(db.GetDbSet<EncounterTransactionChargeAttribute>());
        Assert.Equal((decimal)storedQuantity, attribute.Quantity);
        Assert.Equal(cents, attribute.UnitPrice);
    }

    [Fact]
    public async Task ChargeRespectsPendingStatus()
    {
        await using var db = CreateContext();
        var scenario = await CreateScenarioAsync(db);
        var provider = new Provider();
        var encounter = new Encounter { Provider = provider, Status = EncounterStatus.New };
        var hcpcs = new HcpcsCode { Code = "A0427" };
        db.AddRange(encounter, new Charge { HcpcsCode = hcpcs }, new AccountingPeriod { Provider = provider, IsOpen = true });
        await db.SaveChangesAsync();

        await scenario.AddChargeAsync(encounter, provider, new ChargeSpec
        {
            Hcpcs = "A0427", Quantity = 1, UnitPrice = 100m, Status = "Pending"
        }, 1, CancellationToken.None);

        var transaction = Assert.Single(db.EncounterTransactions);
        Assert.Equal(EncounterTransactionStatus.Pending, transaction.Status);
        Assert.NotNull(transaction.PostedAtTimestamp);
        Assert.Equal(10000, transaction.BalanceAmount);
    }

    [Theory]
    [InlineData("A0425", ChargeSystemCode.Mileage, "Mileage")]
    [InlineData("A0427", ChargeSystemCode.Base_Rate, "Base Rate")]
    public async Task AddChargeInfersSystemCodeAndChargeTypeForStandardAmbulanceHcpcs(
        string hcpcsCode, ChargeSystemCode expectedSystemCode, string expectedChargeType)
    {
        await using var db = CreateContext();
        var context = new BuilderContext(db, seed: 12345);
        var financialClass = new PayorFinancialClass { Name = "Fixture" };
        var mileageType = new ChargeType { Name = "Mileage", IsEnabled = true };
        var baseRateType = new ChargeType { Name = "Base Rate", IsEnabled = true };
        var otherType = new ChargeType { Name = "Supplies", IsEnabled = true };
        db.AddRange(financialClass, mileageType, baseRateType, otherType);
        await db.SaveChangesAsync();
        context.Register(financialClass);
        context.Register(mileageType);
        context.Register(baseRateType);
        context.Register(otherType);

        var scenario = new SpecScenario(context, new SeedSpec { Key = "test" });
        var provider = new Provider();
        var encounter = new Encounter { Provider = provider, Status = EncounterStatus.New };
        db.AddRange(encounter, new AccountingPeriod { Provider = provider, IsOpen = true });
        await db.SaveChangesAsync();

        await scenario.AddChargeAsync(encounter, provider, new ChargeSpec
        {
            Hcpcs = hcpcsCode, Quantity = 1, UnitPrice = 25m
        }, 1, CancellationToken.None);

        var charge = Assert.Single(db.Charges);
        Assert.Equal(expectedSystemCode, charge.SystemCode);
        Assert.Equal(expectedChargeType, (await db.ChargeTypes.FindAsync(charge.ChargeTypeId))?.Name);
    }

    [Fact]
    public async Task AddCreditLinksChargeServiceLineAndDenialCodes()
    {
        await using var db = CreateContext();
        var scenario = await CreateScenarioAsync(db);
        var provider = new Provider();
        var payor = await scenario.EnsurePayorAsync(new PayorSpec("Test Payor", "Commercial"), CancellationToken.None);
        var encounter = new Encounter { Provider = provider, PrimaryPayor = payor, Status = EncounterStatus.Pending };
        var hcpcs = new HcpcsCode { Code = "A0425" };
        db.AddRange(encounter, new Charge { HcpcsCode = hcpcs }, new AccountingPeriod { Provider = provider, IsOpen = true });
        await db.SaveChangesAsync();

        var (chargeTx, chargeTotal) = await scenario.AddChargeAsync(encounter, provider, new ChargeSpec
        {
            Key = "miles", Hcpcs = "A0425", Quantity = 2.5m, UnitPrice = 10m
        }, 1, CancellationToken.None);

        var remaining = await scenario.AddCreditAsync(encounter, provider, payor, new CreditSpec
        {
            Amount = 10.00m,
            Type = "Manual_Contractual_Allowance",
            ChargeKey = "miles",
            DenialCodes = ["CO45", "co97"]
        }, chargeTx, chargeTotal, 2, CancellationToken.None);

        Assert.Equal(1500, remaining);
        var creditTx = Assert.Single(db.EncounterTransactions, tx => tx.Type == EncounterTransactionType.Credit);
        Assert.Equal(2, creditTx.Sequence);
        Assert.Equal(1500, creditTx.BalanceAmount);
        var attr = Assert.Single(db.GetDbSet<EncounterTransactionCreditAttribute>());
        Assert.Equal(1000, attr.Amount);
        Assert.Equal(chargeTx.Id, attr.ChargeEncounterTransactionId);
        Assert.Equal(payor.Id, attr.PayorId);
        var line = Assert.Single(db.GetDbSet<EncounterTransactionServiceLine>());
        Assert.Equal(line.Id, attr.EncounterTransactionServiceLineId);
        Assert.Equal(chargeTx.Id, line.EncounterChargeTransactionId);
        var codes = db.GetDbSet<DenialCode>().Select(d => d.Code).OrderBy(c => c).ToArray();
        Assert.Equal(["CO45", "CO97"], codes);
        Assert.Equal(2, db.GetDbSet<EncounterTransactionCreditAttributeDenialCode>().Count());
    }

    private static async Task<SpecScenario> CreateScenarioAsync(ApplicationDbContext db)
    {
        var context = new BuilderContext(db, seed: 12345);
        var financialClass = new PayorFinancialClass { Name = "Fixture" };
        db.PayorFinancialClasses.Add(financialClass);
        await db.SaveChangesAsync();
        context.Register(financialClass);
        return new SpecScenario(context, new SeedSpec { Key = "test" });
    }

    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), settings => settings.EnableNullChecks(false)).Options;
        return new FixtureContext(options, new AuditableEntitySaveChangesInterceptor(new SeederIdentityService(), new SeederDateTimeService()));
    }

    private sealed class FixtureContext(DbContextOptions<ApplicationDbContext> options, AuditableEntitySaveChangesInterceptor interceptor)
        : ApplicationDbContext(options, interceptor, new SeederDbConnectionProvider(""))
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<Patient>().Ignore(patient => patient.PossibleMatchPatientIds);
            foreach (var property in modelBuilder.Entity<Payor>().Metadata.GetProperties().Where(property => property.GetDefaultValueSql() is not null))
            {
                property.ValueGenerated = ValueGenerated.OnAdd;
            }
            var types = new HashSet<Type>
            {
                typeof(Payor), typeof(PayorType), typeof(PayorFinancialClass), typeof(Charge), typeof(ChargeType), typeof(HcpcsCode),
                typeof(AccountingPeriod), typeof(Provider), typeof(Encounter), typeof(EncounterTransaction),
                typeof(EncounterTransactionChargeAttribute), typeof(EncounterTransactionCreditGroup),
                typeof(EncounterTransactionCreditAttribute), typeof(EncounterTransactionServiceLine),
                typeof(EncounterTransactionCreditAttributeDenialCode), typeof(Credit), typeof(CreditType),
                typeof(DenialCode), typeof(DenialCategory), typeof(EncounterPayor),
                typeof(Patient), typeof(PatientLock), typeof(EncounterFile),
                typeof(EncounterTag), typeof(Location), typeof(LocationType), typeof(Track), typeof(Step), typeof(CancelEncounterReason)
            };
            foreach (var type in modelBuilder.Model.GetEntityTypes().Select(entity => entity.ClrType).ToArray())
            {
                if (!types.Contains(type))
                {
                    modelBuilder.Ignore(type);
                }
            }
        }
    }
}

using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Model;
using EMSmartApi.Domain.Entities;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class ModelAwareCleanupTests
{
    [Fact]
    public void DiscoversEncounterEntitiesAndOrdersTransitiveChildrenFirst()
    {
        var (provider, db) = DbContextFactory.Create("Host=localhost;Database=unused;Username=unused");
        using var services = provider;

        var order = ModelAwareCleanup.DiscoverDeleteOrder(db.Model, typeof(Encounter))
            .Select(entity => entity.ClrType).ToList();

        AssertBefore<EncounterTag, Encounter>(order);
        AssertBefore<EncounterLabel, Encounter>(order);
        AssertBefore<EncounterBatchItem, Encounter>(order);
        AssertBefore<ApprovalRuleFailure, ApprovalRuleCheck>(order);
        AssertBefore<ApprovalRuleCheck, Encounter>(order);
        AssertBefore<EncounterTransactionCreditAttributeDenialCode, EncounterTransactionCreditAttribute>(order);
        AssertBefore<EncounterTransactionCreditAttribute, EncounterTransaction>(order);
        Assert.DoesNotContain(typeof(Provider), order);
        Assert.DoesNotContain(typeof(Patient), order);
    }

    [Fact]
    public void DiscoversPatientOnlyAndEncounterDependents()
    {
        var (provider, db) = DbContextFactory.Create("Host=localhost;Database=unused;Username=unused");
        using var services = provider;

        var order = ModelAwareCleanup.DiscoverDeleteOrder(db.Model, typeof(Patient))
            .Select(entity => entity.ClrType).ToList();

        AssertBefore<PatientLock, Patient>(order);
        AssertBefore<PatientCoverage, Patient>(order);
        AssertBefore<Encounter, Patient>(order);
        AssertBefore<EncounterTag, Encounter>(order);
    }

    private static void AssertBefore<TChild, TParent>(List<Type> order)
    {
        var child = order.IndexOf(typeof(TChild));
        var parent = order.IndexOf(typeof(TParent));

        Assert.True(child >= 0 && parent > child, $"Expected {typeof(TChild).Name} before {typeof(TParent).Name}.");
    }
}

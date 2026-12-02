using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.ReferenceData;

internal sealed record FakeReferenceAddress(
    string Address1,
    string City,
    UsStateCode State,
    string ZipCode,
    string County,
    string Phone,
    string ContactName,
    string Email);

internal static class FakeReferenceAddressProvider
{
    private static readonly FakeReferenceAddress[] Profiles =
    {
        new("4100 Wake Forest Road", "Raleigh", UsStateCode.NC, "27609", "Wake", "(919) 555-0184", "Morgan Taylor", "payer.services@example.test"),
        new("1201 Main Street", "Columbia", UsStateCode.SC, "29201", "Richland", "(803) 555-0147", "Jordan Reed", "claims.sc@example.test"),
        new("301 Congress Avenue", "Austin", UsStateCode.TX, "78701", "Travis", "(512) 555-0162", "Casey Morgan", "claims.tx@example.test"),
        new("11 Beacon Street", "Boston", UsStateCode.MA, "02108", "Suffolk", "(617) 555-0198", "Avery Brooks", "payer.ops@example.test"),
        new("200 West Adams Street", "Chicago", UsStateCode.IL, "60606", "Cook", "(312) 555-0131", "Riley Chen", "provider.relations@example.test")
    };

    public static FakeReferenceAddress ForPayorName(string name)
    {
        var index = Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(name)) % Profiles.Length;
        return Profiles[index];
    }
}
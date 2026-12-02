using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

public static class EncounterNumberGenerator
{
    public const string SeedLegacySystem = "EMSmart.Seeder";

    public static string NormalizeSeedIdentity(string stableIdentity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stableIdentity);
        if (stableIdentity.Length <= 32)
        {
            return stableIdentity;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stableIdentity)));
        return $"{stableIdentity[..19]}-{hash[..12]}";
    }

    public static string Create(DateTime dateOfService, string stableIdentity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stableIdentity);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(stableIdentity));
        var sequence = BinaryPrimitives.ReadUInt32BigEndian(hash) % 1_000_000;
        return $"{dateOfService.Year % 100:00}-E{sequence:000000}";
    }

    public static bool IsValid(string encounterNumber)
    {
        return encounterNumber.Length == 10
            && char.IsDigit(encounterNumber[0])
            && char.IsDigit(encounterNumber[1])
            && encounterNumber[2] == '-'
            && encounterNumber[3] == 'E'
            && encounterNumber.AsSpan(4).IndexOfAnyExceptInRange('0', '9') == -1;
    }
}
using EMSmart.Seeder.Services;

namespace EMSmart.Seeder.IntegrationTests;

[Collection("Console global")]
public class DatabaseGuardResetConfirmationTests
{
    [Fact]
    public void ConfirmReset_ReturnsTrueWhenYesFlagIsSet()
    {
        var confirmed = DatabaseGuard.ConfirmReset("Host=localhost;Database=ems-dev", "credit-posting", yesFlag: true);

        Assert.True(confirmed);
    }

    [Theory]
    [InlineData("yes", true)]
    [InlineData("y", true)]
    [InlineData("no", false)]
    public void ConfirmReset_UsesConsoleInputWhenYesFlagIsNotSet(string input, bool expected)
    {
        var originalIn = Console.In;
        try
        {
            Console.SetIn(new StringReader(input));

            var confirmed = DatabaseGuard.ConfirmReset("Host=localhost;Database=ems-dev", "credit-posting", yesFlag: false);

            Assert.Equal(expected, confirmed);
        }
        finally
        {
            Console.SetIn(originalIn);
        }
    }
}
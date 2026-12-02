using System.Text.Json;
using EMSmart.Seeder.Recipes;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class RecipeJsonValidationTests
{
    [Fact]
    public void LoaderRejectsUnknownTopLevelKeys()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """{"name":"Test","description":"Fixture","scenario":"basic","paramters":{}}""");

            var error = Assert.Throws<JsonException>(() => RecipeLoader.Load(file));

            Assert.Equal("$.paramters", error.Path);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("{\"parameters\":{\"encounterCount\":1,\"encounterCount\":2}}")]
    [InlineData("{\"parameters\":{\"encounterCount\":1,\"ENCOUNTERCOUNT\":2}}")]
    public void RawJsonScanner_RejectsDuplicateParameterNames(string json)
    {
        Assert.False(JsonParameterDuplicateScanner.TryValidate(json, out var error));
        Assert.Contains("Duplicate parameter", error);
    }

    [Theory]
    [InlineData("parameters")]
    [InlineData("Parameters")]
    public void RawJsonScanner_RejectsRepeatedRootParametersProperty(string repeatedName)
    {
        var json = "{\"parameters\":{\"encounterCount\":1},\"" + repeatedName + "\":{\"encounterCount\":2}}";
        Assert.False(JsonParameterDuplicateScanner.TryValidate(json, out var error));
        Assert.Contains("Duplicate parameters property", error);
    }

    [Fact]
    public void RawJsonScanner_RejectsMalformedJsonWithoutExposingDetails()
    {
        Assert.False(JsonParameterDuplicateScanner.TryValidate("{", out var error));
        Assert.Equal("Invalid JSON.", error);
    }
}
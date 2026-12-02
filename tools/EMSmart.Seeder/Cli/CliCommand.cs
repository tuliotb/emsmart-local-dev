using EMSmart.Seeder.Models;

namespace EMSmart.Seeder.Cli;

/// <summary>
/// Strongly typed command produced by successful CLI parsing.
/// </summary>
internal sealed record CliCommand(
    string Verb,
    string? ScenarioName,
    string? RecipePath,
    SeedRunRequest? RunRequest,
    bool YesFlag,
    int? UiPort = null,
    string? ConnectionString = null,
    string? SpecJson = null,
    string? SpecPath = null,
    bool DryRun = false,
    bool Json = false,
    string? Entity = null);

internal enum CliParseOutcome
{
    Success,
    Help,
    Error
}

/// <summary>
/// Parse result that keeps process exit and console output at the application boundary.
/// </summary>
internal sealed record CliParseResult(CliParseOutcome Outcome, CliCommand? Command = null, string? ErrorMessage = null)
{
    public static CliParseResult Succeeded(CliCommand command) => new(CliParseOutcome.Success, command);
    public static CliParseResult HelpRequested() => new(CliParseOutcome.Help);
    public static CliParseResult Failed(string message) => new(CliParseOutcome.Error, ErrorMessage: message);
}

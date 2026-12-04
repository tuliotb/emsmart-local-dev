using System.ComponentModel;
using System.Diagnostics;

namespace EMSmart.LocalCli;

internal sealed record ProcessResult(int ExitCode, string Stdout, string Stderr)
{
    public bool Ok => ExitCode == 0;
    public string Output => Stdout + Stderr;
    public string ErrorOutput => Stderr.Length == 0 ? Stdout : Stderr;
}

internal sealed class ProcessRunner(CancellationToken cancellationToken)
{
    public async Task<ProcessResult> RunAsync(IReadOnlyList<string> command, string? cwd = null,
        Action<ProcessStartInfo>? configure = null, int? timeoutSeconds = 300, string? input = null, bool inherit = false)
    {
        var startInfo = new ProcessStartInfo(command[0])
        {
            WorkingDirectory = cwd ?? "",
            UseShellExecute = false,
            RedirectStandardOutput = !inherit,
            RedirectStandardError = !inherit,
            RedirectStandardInput = input is not null
        };
        foreach (var argument in command.Skip(1))
        {
            startInfo.ArgumentList.Add(argument);
        }
        configure?.Invoke(startInfo);

        cancellationToken.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new CliException($"Could not start {command[0]}: {ex.Message}");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeoutSeconds is int limit)
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(limit));
        }
        var stdout = inherit ? Task.FromResult("") : process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = inherit ? Task.FromResult("") : process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            if (input is not null)
            {
                await process.StandardInput.WriteLineAsync(input.AsMemory(), timeout.Token);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(timeout.Token);
            return new ProcessResult(process.ExitCode, await stdout, await stderr);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CliException($"Timed out after {timeoutSeconds}s running {string.Join(' ', command.Take(3))}.");
        }
        finally
        {
            if (inherit && cancellationToken.IsCancellationRequested && !process.HasExited)
            {
                // Console children also receive Ctrl+C and may need time to roll back or stop apps.
                using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    await process.WaitForExitAsync(shutdown.Token);
                }
                catch (OperationCanceledException)
                {
                    // Force-stop below if the child is still running.
                }
            }
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // The child exited before it could be stopped.
                }
            }
        }
    }
}

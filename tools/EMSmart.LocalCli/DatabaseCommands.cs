using System.Diagnostics;

namespace EMSmart.LocalCli;

internal sealed class DatabaseCommands(string backend, Postgres postgres, MigrationCache cache, Floci floci,
    ConsoleOutput output, CancellationToken cancellationToken)
{
    internal string Backend => backend;
    internal MigrationCache Cache => cache;
    internal Floci Floci => floci;

    public async Task<int> RunAsync(CliOptions options)
    {
        var db = options.Database;
        await postgres.RequireRunningAsync();
        var started = Stopwatch.StartNew();
        var timings = new Dictionary<string, double>();
        var skipBr = options.Has("--skip-br");
        var force = options.Has("--force-rebuild");
        var initialize = options.Command == "db-init";
        var kinds = skipBr ? new[] { "e2" } : ["e2", "br"];
        var hashes = MigrationCache.Hashes(backend);
        var template = MigrationCache.TemplateName(hashes, skipBr);
        var report = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["db"] = db,
            ["hashes"] = hashes
        };

        // Build any missing migration bundles outside the Postgres lock so other DB commands are not blocked.
        var prebuiltBundles = false;
        if (force || !initialize || !await postgres.ExistsAsync(template))
        {
            prebuiltBundles = await TimedAsync("bundles", () => PrepareBundlesAsync(force));
        }

        await using (await LockDatabaseCommandsAsync())
        {
            var exists = await postgres.ExistsAsync(db);
            var populated = exists && await postgres.HasTablesAsync(db);
            if (populated && Postgres.NeedsAdoption(db, await postgres.MarkerAsync(db), options.Has("--adopt")))
            {
                await postgres.MarkAsync(db);
            }

            string cacheHit;
            if (initialize && !populated)
            {
                cacheHit = "template";
                if (force || !await postgres.ExistsAsync(template))
                {
                    var rebuilt = await TimedAsync("template", BuildTemplateAsync);
                    cacheHit = (prebuiltBundles || rebuilt) ? "none" : "bundle";
                }
                await TimedAsync("clone", async () =>
                {
                    await postgres.CloneAsync(template, db, exists);
                    return true;
                });
            }
            else
            {
                if (!exists)
                {
                    await postgres.CreateAsync(db);
                }
                if (!populated)
                {
                    await postgres.MarkAsync(db);
                }
                var rebuilt = await PrepareBundlesAsync(forceRebuild: false);
                await ApplyBundlesAsync(db);
                cacheHit = (prebuiltBundles || rebuilt) ? "none" : "bundle";
            }

            report["cacheHit"] = cacheHit;
            var migrations = await postgres.MigrationCountsAsync(db);
            report["migrations"] = migrations;
            if (initialize)
            {
                report["template"] = template;
                report["skipBillingRules"] = skipBr;
                report["marker"] = await postgres.MarkerAsync(db);
                report["floci"] = await TimedAsync("floci", () => floci.ProvisionAsync(db, skipBr, cancellationToken));
            }
            timings["total"] = Program.Seconds(started);
            report["timings"] = timings;
            var status = initialize ? $"ready in {timings["total"]}s (cacheHit={cacheHit}, " : $"migrated in {timings["total"]}s (";
            output.Result(report, $"{db}: {status}e2={migrations["e2"]}, br={migrations["br"]})");
        }

        return 0;

        async Task<T> TimedAsync<T>(string step, Func<Task<T>> run)
        {
            var timer = Stopwatch.StartNew();
            try
            {
                return await run();
            }
            finally
            {
                timings[step] = Program.Seconds(timer);
            }
        }

        async Task<bool> PrepareBundlesAsync(bool forceRebuild)
        {
            var rebuilt = false;
            foreach (var kind in kinds)
            {
                rebuilt |= await cache.EnsureAsync(kind, hashes[kind], forceRebuild, cancellationToken);
            }
            return rebuilt;
        }

        async Task ApplyBundlesAsync(string target)
        {
            foreach (var kind in kinds)
            {
                await TimedAsync($"apply_{kind}", async () =>
                {
                    await cache.ApplyAsync(kind, hashes[kind], target);
                    return true;
                });
            }
        }

        async Task<bool> BuildTemplateAsync()
        {
            var rebuilt = await PrepareBundlesAsync(forceRebuild: false);
            // Publish the stable name only once the schema is complete.
            var staging = $"{template}_{Guid.NewGuid():N}"[..(template.Length + 9)];
            try
            {
                await postgres.CreateAsync(staging);
                await ApplyBundlesAsync(staging);
                await postgres.PublishTemplateAsync(staging, template);
                return rebuilt;
            }
            catch
            {
                await postgres.DropStagingAsync(staging);
                throw;
            }
        }
    }

    private async Task<FileStream> LockDatabaseCommandsAsync()
    {
        // db-init and migrate share the same Docker server even when their cache directories differ.
        var path = Path.Combine(Path.GetTempPath(), "emsmart-local-postgres-5433.lock");
        var timer = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (timer.Elapsed < TimeSpan.FromMinutes(3))
            {
                await Task.Delay(250, cancellationToken);
            }
            catch (IOException)
            {
                throw new CliException("Timed out waiting 3m for another db-init or migrate command to finish.");
            }
        }
    }
}

using EMSmartApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace EMSmart.Seeder.Model;

public sealed class ModelAwareCleanup(DbContext db)
{
    private const string Selection = "pg_temp.emsmart_seed_cleanup_rows";

    public static IReadOnlyList<IEntityType> DiscoverDeleteOrder(IModel model, Type root)
    {
        var entity = model.FindEntityType(root) ?? throw new ArgumentException($"Unmapped root '{root.Name}'.", nameof(root));
        var graph = Discover(entity.GetTableMappings().Single().Table, GetChildren(model));
        return DeleteGroups(graph)
            .SelectMany(group => group.SelectMany(table => table.EntityTypeMappings.Select(mapping => mapping.EntityType)))
            .Distinct()
            .ToArray();
    }

    public async Task CleanupAsync(int[] encounterIds, int[] candidatePatientIds, CancellationToken ct = default)
    {
        if (encounterIds.Length == 0)
        {
            return;
        }
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Model-aware cleanup requires a transaction.");
        }

        const string create = "CREATE TEMP TABLE IF NOT EXISTS emsmart_seed_cleanup_rows (" +
                              "table_id integer NOT NULL, row_id tid NOT NULL, PRIMARY KEY (table_id, row_id)) ON COMMIT DROP";
        await ExecuteAsync(create, ct);

        var encounter = Table<Encounter>();
        var patient = Table<Patient>();
        var children = GetChildren(db.Model);
        var encounterGraph = Discover(encounter, children).ToList();
        var creditGroup = Table<EncounterTransactionCreditGroup>();
        if (!encounterGraph.Contains(creditGroup))
        {
            encounterGraph.AddRange(Discover(creditGroup, children).Except(encounterGraph));
        }

        await SelectAndDeleteAsync(encounter, encounterGraph, encounterIds, ct, creditGroup: creditGroup);
        if (candidatePatientIds.Length > 0)
        {
            var encounterPatient = encounter.ForeignKeyConstraints.Single(fk => fk.PrincipalTable == patient);
            var orphanPredicate = $" AND NOT EXISTS (SELECT 1 FROM {Name(encounter)} e WHERE {Join(encounterPatient, "e", "root")})";
            await SelectAndDeleteAsync(patient, Discover(patient, children, excluded: encounter), candidatePatientIds, ct, orphanPredicate);
        }
        db.ChangeTracker.Clear();
    }

    private async Task SelectAndDeleteAsync(ITable root, IReadOnlyList<ITable> tables, int[] rootIds, CancellationToken ct,
        string rootPredicate = "", ITable? creditGroup = null)
    {
        var tableIds = tables.Select((table, index) => (table, index)).ToDictionary(x => x.table, x => x.index);
        var edges = tables.SelectMany(table => table.ForeignKeyConstraints)
            .Where(fk => fk.Table != root && tableIds.ContainsKey(fk.PrincipalTable))
            .OrderBy(fk => tableIds[fk.PrincipalTable])
            .ToArray();

        await ExecuteAsync($"TRUNCATE {Selection}", ct);
        var rootColumn = Quote(root.PrimaryKey!.Columns.Single().Name);
        var select = $"""
            INSERT INTO {Selection}
            SELECT {tableIds[root]}, root.ctid FROM {Name(root)} root
            WHERE root.{rootColumn} = ANY (@ids){rootPredicate} FOR UPDATE OF root
            """;
        await db.Database.ExecuteSqlRawAsync(select, new object[] { new NpgsqlParameter("ids", rootIds) }, ct);

        await ExpandSelectionAsync(edges, tableIds, ct);
        if (creditGroup is not null)
        {
            await SelectOwnedCreditGroupsAsync(creditGroup, tableIds, ct);
            await ExpandSelectionAsync(edges, tableIds, ct);
        }

        foreach (var group in DeleteGroups(tables))
        {
            var deletes = group.Select(table => $"""
                DELETE FROM {Name(table)} t USING {Selection} s
                WHERE s.table_id = {tableIds[table]} AND s.row_id = t.ctid
                """).ToArray();
            var sql = deletes.Length == 1
                ? deletes[0]
                : "WITH " + string.Join(", ", deletes.Select((delete, i) => $"d{i} AS ({delete})")) + " SELECT 1";
            await ExecuteAsync(sql, ct);
        }
    }

    private async Task ExpandSelectionAsync(IForeignKeyConstraint[] edges, Dictionary<ITable, int> tableIds, CancellationToken ct)
    {
        int added;
        do
        {
            added = 0;
            foreach (var fk in edges)
            {
                var child = fk.Table;
                var parent = fk.PrincipalTable;
                var sql = $"""
                    INSERT INTO {Selection}
                    SELECT {tableIds[child]}, c.ctid
                    FROM {Selection} s JOIN {Name(parent)} p ON s.row_id = p.ctid
                    JOIN {Name(child)} c ON {Join(fk, "c", "p")}
                    WHERE s.table_id = {tableIds[parent]}
                    ON CONFLICT DO NOTHING
                    """;
                added += await ExecuteAsync(sql, ct);
            }
        } while (added > 0);
    }

    private Task<int> SelectOwnedCreditGroupsAsync(ITable creditGroup, Dictionary<ITable, int> tableIds, CancellationToken ct)
    {
        // Credit groups are principals of credit attributes. A group belongs to the
        // fixture only when every attribute referencing it is in the deletion set.
        var attribute = Table<EncounterTransactionCreditAttribute>();
        var fk = attribute.ForeignKeyConstraints.Single(edge => edge.PrincipalTable == creditGroup);
        var sql = $"""
            INSERT INTO {Selection}
            SELECT {tableIds[creditGroup]}, g.ctid FROM {Name(creditGroup)} g
            WHERE EXISTS (
                SELECT 1 FROM {Name(attribute)} a JOIN {Selection} s
                    ON s.table_id = {tableIds[attribute]} AND s.row_id = a.ctid
                WHERE {Join(fk, "a", "g")}
            ) AND NOT EXISTS (
                SELECT 1 FROM {Name(attribute)} a LEFT JOIN {Selection} s
                    ON s.table_id = {tableIds[attribute]} AND s.row_id = a.ctid
                WHERE {Join(fk, "a", "g")} AND s.row_id IS NULL
            ) ON CONFLICT DO NOTHING
            """;
        return ExecuteAsync(sql, ct);
    }

    private Task<int> ExecuteAsync(string sql, CancellationToken ct) => db.Database.ExecuteSqlRawAsync(sql, ct);

    private ITable Table<TEntity>() => db.Model.FindEntityType(typeof(TEntity))!.GetTableMappings().Single().Table;

    private static ILookup<ITable, ITable> GetChildren(IModel model) => GetChildren(model.GetRelationalModel().Tables);

    private static ILookup<ITable, ITable> GetChildren(IEnumerable<ITable> tables) =>
        tables.SelectMany(table => table.ForeignKeyConstraints).ToLookup(fk => fk.PrincipalTable, fk => fk.Table);

    private static IReadOnlyList<ITable> Discover(ITable root, ILookup<ITable, ITable> children,
        ITable? excluded = null, HashSet<ITable>? included = null)
    {
        var visited = new HashSet<ITable> { root };
        var ordered = new List<ITable> { root };
        for (var i = 0; i < ordered.Count; i++)
        {
            foreach (var child in children[ordered[i]].OrderBy(table => table.Name, StringComparer.Ordinal))
            {
                if (child != excluded && (included is null || included.Contains(child)) && visited.Add(child))
                {
                    ordered.Add(child);
                }
            }
        }

        return ordered;
    }

    private static IEnumerable<ITable[]> DeleteGroups(IReadOnlyList<ITable> tables)
    {
        var remaining = tables.ToHashSet();
        var children = GetChildren(tables);
        while (remaining.Count > 0)
        {
            var leaf = tables.FirstOrDefault(table => remaining.Contains(table) &&
                children[table].All(child => child == table || !remaining.Contains(child)));

            // A self-reference is removed in the table's DELETE. For cycles
            // spanning multiple tables, one statement lets PostgreSQL check
            // NO ACTION constraints after all tables in the cycle are updated.
            var group = leaf is not null ? [leaf] : FindLeafCycle(tables, remaining, children);
            remaining.ExceptWith(group);
            yield return group;
        }
    }

    private static ITable[] FindLeafCycle(IReadOnlyList<ITable> tables, HashSet<ITable> remaining,
        ILookup<ITable, ITable> children)
    {
        var reachable = remaining.ToDictionary(table => table,
            table => Discover(table, children, included: remaining).ToHashSet());
        foreach (var table in tables.Where(remaining.Contains))
        {
            var group = reachable[table].Where(child => reachable[child].Contains(table)).ToArray();
            if (group.All(child => reachable[child].SetEquals(group)))
            {
                return group;
            }
        }

        throw new InvalidOperationException("Could not order the model's dependent tables for deletion.");
    }

    private static string Join(IForeignKeyConstraint fk, string child, string parent) =>
        string.Join(" AND ", fk.Columns.Zip(fk.PrincipalColumns,
            (column, principal) => $"{child}.{Quote(column.Name)} = {parent}.{Quote(principal.Name)}"));

    private static string Name(ITable table) => table.Schema is null
        ? Quote(table.Name) : $"{Quote(table.Schema)}.{Quote(table.Name)}";

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
}

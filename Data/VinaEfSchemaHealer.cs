// [Polytail-Compacted] Delegated to VinaCore.Core.Data.VinaCoreSchemaHealer
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using VinaCore.Core.Data;

namespace VinaCore.Data;

/// <summary>Thin EF Core metadata adapter delegating DDL healing to <see cref="VinaCoreSchemaHealer"/>.</summary>
public static class VinaEfSchemaHealer
{
    public static Task EnsureSchemaAsync(DbContext db, CancellationToken ct = default)
    {
        if (db is null) return Task.CompletedTask;
        var provider = db.Database.ProviderName ?? string.Empty;
        var isPostgres = provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
            || provider.Contains("Postgres", StringComparison.OrdinalIgnoreCase);
        var isSqlite = provider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase);
        if (!isPostgres && !isSqlite) return Task.CompletedTask;

        var specs = BuildTableSpecs(db.Model);
        return VinaCoreSchemaHealer.EnsureSchemaAsync(
            db.Database.GetDbConnection(),
            isPostgres,
            specs,
            () => db.Database.GetService<IRelationalDatabaseCreator>().GenerateCreateScript(),
            logger: null,
            ct: ct);
    }

    public static void EnsureSchema(DbContext db) => EnsureSchemaAsync(db).GetAwaiter().GetResult();

    private static List<VinaSchemaTableSpec> BuildTableSpecs(IModel model)
    {
        var tables = new List<VinaSchemaTableSpec>();
        foreach (var et in model.GetEntityTypes())
        {
            if (et.IsOwned()) continue;
            var tbl = et.GetTableName();
            if (string.IsNullOrWhiteSpace(tbl) || !VinaCoreSchemaHealer.IsSafeIdentifier(tbl)) continue;
            var schema = et.GetSchema();
            var storeObj = StoreObjectIdentifier.Table(tbl, schema);
            var cols = new List<VinaSchemaColumnSpec>();
            foreach (var prop in CollectProperties(et, storeObj))
            {
                var colName = prop.GetColumnName(storeObj);
                var colType = prop.GetColumnType(storeObj);
                if (string.IsNullOrWhiteSpace(colName) || string.IsNullOrWhiteSpace(colType)) continue;
                cols.Add(new VinaSchemaColumnSpec(colName, colType, prop.IsNullable, prop.ClrType));
            }
            tables.Add(new VinaSchemaTableSpec(tbl, schema, cols));
        }
        return tables;
    }

    private static IEnumerable<IProperty> CollectProperties(IEntityType owner, StoreObjectIdentifier storeObj)
    {
        foreach (var p in owner.GetProperties()) yield return p;
        foreach (var nav in owner.GetNavigations())
        {
            var target = nav.TargetEntityType;
            if (!target.IsOwned()) continue;
            if (!string.Equals(target.GetTableName(), storeObj.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(target.GetSchema() ?? "", storeObj.Schema ?? "", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var p in target.GetProperties()) yield return p;
        }
    }
}

namespace SqlExpert.Core.SqlEditor;

/// <summary>
/// Cross-database completion: databases of the server the editor can access, and their catalogs (loaded on demand
/// through three-part names on the current connection). The editor's own database is never handled here, so its
/// completion stays exactly as before.
/// </summary>
public sealed class CrossDatabaseScope
{
    private static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;
    private readonly HashSet<string> _databases;
    private readonly Dictionary<string, CompletionCatalog> _catalogs = new(Ci);

    public CrossDatabaseScope(string currentDatabase, IEnumerable<string> databases)
    {
        CurrentDatabase = currentDatabase;
        _databases = new HashSet<string>(databases, Ci);
    }

    /// <summary>Database of the editor's connection.</summary>
    public string CurrentDatabase { get; }

    /// <summary>Accessible databases of the server (ONLINE, HAS_DBACCESS = 1).</summary>
    public IReadOnlyCollection<string> Databases => _databases;

    /// <summary>
    /// Stores the catalog of another database. A catalog read from a different database is refused, so "db." can never
    /// list the schemas / objects of the editor's database (or of a third database).
    /// </summary>
    public void SetCatalog(string database, CompletionCatalog catalog)
    {
        if (!Ci.Equals(catalog.Database, database)) return;
        _catalogs[database] = catalog;
    }

    /// <summary>
    /// Catalog of another database, or null when it was not loaded. A catalog whose <see cref="CompletionCatalog.Database"/>
    /// is not <paramref name="database"/> is ignored.
    /// </summary>
    public CompletionCatalog? CatalogOf(string database) =>
        _catalogs.TryGetValue(database, out var c) && Ci.Equals(c.Database, database) ? c : null;

    /// <summary>The name as stored in <see cref="Databases"/> (server casing), or null when it is not an accessible other database.</summary>
    public string? OtherDatabase(string? name)
    {
        if (string.IsNullOrEmpty(name) || Ci.Equals(name, CurrentDatabase)) return null;
        foreach (var d in _databases)
            if (Ci.Equals(d, name)) return d;
        return null;
    }

    /// <summary>Other database named by the parts before the caret's dot ("db.", "db.schema.", "db.schema.table.", "db..").</summary>
    public string? QualifierDatabase(IReadOnlyList<string> qualifier) =>
        qualifier.Count is >= 1 and <= 3 ? OtherDatabase(qualifier[0]) : null;

    /// <summary>
    /// Other database of the table behind "alias." / "table." (one-part qualifier), from the statement's FROM / JOIN …
    /// references; null when it is not an alias / table of another database.
    /// </summary>
    public string? AliasDatabase(SqlCompletionContext ctx, IReadOnlyList<SqlTableRef> refs)
    {
        var q = ctx.Qualifier;
        if (q.Count != 1 || q[0].Length == 0) return null;
        var byAlias = refs.Where(r => r.Alias is not null && Ci.Equals(r.Alias, q[0]))
                          .OrderBy(r => r.Offset <= ctx.WordStart ? ctx.WordStart - r.Offset : int.MaxValue / 2 + r.Offset)
                          .FirstOrDefault();
        var tr = byAlias ?? refs.FirstOrDefault(r => r.Alias is null && Ci.Equals(r.Name, q[0]))
                           ?? refs.FirstOrDefault(r => Ci.Equals(r.Name, q[0]));
        if (tr is null) return null;
        // An alias that is also a database name: the alias of the statement wins.
        return OtherDatabase(tr.Database);
    }

    /// <summary>Other database whose catalog is needed at the caret (qualifier or alias), or null.</summary>
    public string? RequiredDatabase(SqlCompletionContext ctx, IReadOnlyList<SqlTableRef> refs) =>
        QualifierDatabase(ctx.Qualifier) ?? AliasDatabase(ctx, refs);
}
using Microsoft.Data.SqlClient;
using SqlExpert.Core.Services;
using SqlExpert.Core.SqlEditor;
using Xunit.Abstractions;

namespace SqlExpert.Tests;

/// <summary>Cross-database completion: "OtherDb.", "OtherDb.schema.", "OtherDb.schema.table.", "OtherDb..", aliases of three-part names.</summary>
public class CrossDatabaseCompletionTests
{
    private readonly ITestOutputHelper _out;
    private static readonly string? ConnStr = Environment.GetEnvironmentVariable("SQLEXPERT_IT_CONNSTR");

    public CrossDatabaseCompletionTests(ITestOutputHelper output) => _out = output;

    private static CompletionCatalog Other() => new("OtherDb",
        new[]
        {
            new CatalogObject("dbo", "Customers", CompletionKind.Table),
            new CatalogObject("dbo", "vwSales", CompletionKind.View),
            new CatalogObject("dbo", "uspCalc", CompletionKind.Procedure),
            new CatalogObject("sales", "Orders", CompletionKind.Table),
        },
        new[]
        {
            new CatalogColumn("dbo", "Customers", "CustomerId", "int", 1),
            new CatalogColumn("dbo", "Customers", "Name", "nvarchar(50)", 2),
        },
        new[] { "dbo", "sales", "empty_schema" });

    private static CompletionCatalog Current() => new("CurrentDb",
        new[] { new CatalogObject("dbo", "Local", CompletionKind.Table), new CatalogObject("OtherDb", "SchemaNamedLikeDb", CompletionKind.Table) },
        new[] { new CatalogColumn("dbo", "Local", "LocalId", "int", 1) },
        new[] { "dbo", "OtherDb" });

    private static CrossDatabaseScope Scope()
    {
        var s = new CrossDatabaseScope("CurrentDb", new[] { "CurrentDb", "OtherDb", "master" });
        s.SetCatalog("OtherDb", Other());
        return s;
    }

    private static (SqlCompletionContext? Ctx, List<SqlCompletionItem> Items) Run(string marked, CrossDatabaseScope? scope = null, CompletionCatalog? current = null)
    {
        var caret = marked.IndexOf('|');
        return SqlCompletion.Complete(marked.Remove(caret, 1), caret, current ?? Current(), crossDatabase: scope ?? Scope());
    }

    private static string Qualifier(string marked)
    {
        var caret = marked.IndexOf('|');
        var ctx = SqlCompletion.Analyze(marked.Remove(caret, 1), caret);
        return ctx is null ? "(null)" : string.Join("|", ctx.Qualifier.Select(q => q.Length == 0 ? "<empty>" : q));
    }

    // ===== Context parsing =====

    [Theory]
    [InlineData("SELECT * FROM OtherDb.|", "OtherDb")]
    [InlineData("SELECT * FROM OtherDb.dbo.|", "OtherDb|dbo")]
    [InlineData("SELECT * FROM OtherDb.dbo.Cus|", "OtherDb|dbo")]
    [InlineData("SELECT * FROM [OtherDb].[dbo].|", "OtherDb|dbo")]
    [InlineData("SELECT * FROM [OtherDb].|", "OtherDb")]
    [InlineData("SELECT * FROM OtherDb..|", "OtherDb|<empty>")]
    [InlineData("SELECT * FROM OtherDb..Cus|", "OtherDb|<empty>")]
    [InlineData("SELECT * FROM \"OtherDb\".dbo.|", "OtherDb|dbo")]
    [InlineData("SELECT * FROM OtherDb.dbo.Customers.|", "OtherDb|dbo|Customers")]
    public void Analyze_OneTwoThreePartAndDoubleDot(string marked, string qualifier)
        => Assert.Equal(qualifier, Qualifier(marked));

    // ===== Items =====

    [Fact]
    public void OtherDatabaseDot_ListsItsSchemas()
    {
        // Current() has a schema "OtherDb" with the table SchemaNamedLikeDb: merged after the schemas of OtherDb.
        var items = Run("SELECT * FROM OtherDb.|").Items;
        Assert.Equal(new[] { "dbo", "empty_schema", "sales", "SchemaNamedLikeDb" }, items.Select(i => i.DisplayName));
        Assert.Equal(new[] { CompletionKind.Schema, CompletionKind.Schema, CompletionKind.Schema, CompletionKind.Table }, items.Select(i => i.Kind));
        Assert.Equal("dbo", items[0].InsertText);
    }

    [Fact]
    public void OtherDatabaseDot_SchemaPrefixFilters()
    {
        var items = Run("SELECT * FROM OtherDb.sa|").Items;
        Assert.Equal("sales", Assert.Single(items).DisplayName);
    }

    [Fact]
    public void OtherDatabaseSchemaDot_ListsObjectsOfThatSchema()
    {
        var items = Run("SELECT * FROM OtherDb.dbo.|").Items;
        Assert.Equal(new[] { "Customers", "vwSales", "uspCalc" }, items.Select(i => i.DisplayName));
        Assert.Equal(new[] { CompletionKind.Table, CompletionKind.View, CompletionKind.Procedure }, items.Select(i => i.Kind));

        var sales = Run("SELECT * FROM [OtherDb].[sales].|").Items;
        Assert.Equal("Orders", Assert.Single(sales).DisplayName);
    }

    [Fact]
    public void OtherDatabaseDoubleDot_UsesDefaultSchema()
    {
        var items = Run("SELECT * FROM OtherDb..|").Items;
        Assert.Contains(items, i => i.DisplayName == "Customers");
        Assert.DoesNotContain(items, i => i.DisplayName == "Orders");
    }

    [Fact]
    public void OtherDatabaseSchemaTableDot_ListsColumns()
    {
        var items = Run("SELECT OtherDb.dbo.Customers.| FROM OtherDb.dbo.Customers").Items;
        Assert.Equal(new[] { "CustomerId", "Name" }, items.Select(i => i.DisplayName));
        Assert.All(items, i => Assert.Equal(CompletionKind.Field, i.Kind));
    }

    [Fact]
    public void AliasOfThreePartName_ListsColumnsOfOtherDatabase()
    {
        var items = Run("SELECT c.| FROM OtherDb.dbo.Customers c").Items;
        Assert.Equal(new[] { "CustomerId", "Name" }, items.Select(i => i.DisplayName));

        var noAlias = Run("SELECT Customers.| FROM [OtherDb].[dbo].[Customers]").Items;
        Assert.Equal(new[] { "CustomerId", "Name" }, noAlias.Select(i => i.DisplayName));
    }

    [Fact]
    public void BracketedWord_InsertsBrackets()
    {
        var items = Run("SELECT * FROM OtherDb.[sa|").Items;
        Assert.Equal("[sales]", Assert.Single(items).InsertText);
    }

    [Fact]
    public void CurrentDatabaseName_KeepsTodaysBehaviour()
    {
        // "CurrentDb." is treated as a schema of the current database (a schema called CurrentDb does not exist -> nothing / columns none).
        var withScope = Run("SELECT * FROM CurrentDb.|").Items;
        var without = Run("SELECT * FROM CurrentDb.|", new CrossDatabaseScope("CurrentDb", Array.Empty<string>())).Items;
        Assert.Equal(without.Select(i => i.DisplayName), withScope.Select(i => i.DisplayName));

        var plain = Run("SELECT * FROM |").Items;
        var plainOld = SqlCompletion.Complete("SELECT * FROM ", 14, Current()).Items;
        Assert.Equal(plainOld.Select(i => i.DisplayName), plain.Select(i => i.DisplayName));
        Assert.DoesNotContain(plain, i => i.DisplayName == "master"); // database names are not offered at the top level
    }

    [Fact]
    public void DatabaseNameThatIsAlsoASchema_MergedSchemasOfOtherDatabaseFirstThenObjectsOfCurrentSchema()
    {
        // Current database has a schema "OtherDb": "OtherDb." lists the schemas of the database OtherDb, then the objects
        // of the current schema OtherDb.
        var items = Run("SELECT * FROM OtherDb.|").Items;
        Assert.Equal(new[] { "dbo", "empty_schema", "sales", "SchemaNamedLikeDb" }, items.Select(i => i.DisplayName));
        Assert.Equal(CompletionKind.Table, items[^1].Kind);
    }

    [Fact]
    public void UnknownDatabase_OrCatalogNotLoaded_ShowsNothingNew()
    {
        var scope = new CrossDatabaseScope("CurrentDb", new[] { "OtherDb" }); // catalog not loaded
        // Only the objects of the current schema "OtherDb" (no schema items of the other database).
        var items = Run("SELECT * FROM OtherDb.|", scope).Items;
        Assert.Equal("SchemaNamedLikeDb", Assert.Single(items).DisplayName);
        Assert.Equal(CompletionKind.Table, items[0].Kind);
        Assert.Empty(Run("SELECT * FROM Nowhere.|").Items);
    }

    // ===== "db." lists only the schemas of db =====

    [Fact]
    public void OtherDatabaseDot_CatalogOfAnotherDatabase_IsNeverUsed()
    {
        // Editor on CurrentDb, which has a schema "OtherDb"; the catalog stored under "OtherDb" is the CurrentDb catalog.
        var scope = new CrossDatabaseScope("CurrentDb", new[] { "CurrentDb", "OtherDb" });
        scope.SetCatalog("OtherDb", Current());
        Assert.Null(scope.CatalogOf("OtherDb"));
        var items = Run("SELECT * FROM OtherDb.|", scope).Items;
        // The refused catalog's schema list (CurrentDb's schemas) is not shown; only the objects of the current schema "OtherDb".
        Assert.Equal("SchemaNamedLikeDb", Assert.Single(items).DisplayName);
        Assert.Equal(CompletionKind.Table, items[0].Kind);
    }

    [Fact]
    public void OtherDatabaseDot_CurrentDatabaseHasSchemaNamedLikeOtherDatabase_Merged()
    {
        // Current() has schemas dbo and OtherDb (object SchemaNamedLikeDb). Other() has dbo, sales, empty_schema.
        var items = Run("SELECT * FROM OtherDb.|").Items;
        Assert.Equal(new[] { "dbo", "empty_schema", "sales", "SchemaNamedLikeDb" }, items.Select(i => i.DisplayName));
        Assert.DoesNotContain(items, i => i.Kind == CompletionKind.Schema && i.DisplayName == "OtherDb"); // schema list is OtherDb's
    }

    [Fact]
    public void OtherDatabaseDot_SchemaNamedLikeTheDatabase_IsKeptWhenItExistsThere()
    {
        var other = new CompletionCatalog("OtherDb",
            new[] { new CatalogObject("dbo", "Customers", CompletionKind.Table) },
            null,
            new[] { "dbo", "OtherDb" });
        var scope = new CrossDatabaseScope("CurrentDb", new[] { "CurrentDb", "OtherDb" });
        scope.SetCatalog("OtherDb", other);
        var items = Run("SELECT * FROM OtherDb.|", scope).Items;
        // "OtherDb" is a real schema of the database OtherDb (kept), then the object of the current schema "OtherDb".
        Assert.Equal(new[] { "dbo", "OtherDb", "SchemaNamedLikeDb" }, items.Select(i => i.DisplayName));
        Assert.Equal(new[] { CompletionKind.Schema, CompletionKind.Schema, CompletionKind.Table }, items.Select(i => i.Kind));
    }
    // ===== "CurrentDb." uses the editor's own database =====

    private static CompletionCatalog CurrentWithSameNameSchema() => new("CurrentDb",
        new[]
        {
            new CatalogObject("dbo", "Local", CompletionKind.Table),
            new CatalogObject("CurrentDb", "SameNameObj", CompletionKind.Table),
            new CatalogObject("OtherDb", "SchemaNamedLikeDb", CompletionKind.Table),
        },
        new[] { new CatalogColumn("dbo", "Local", "LocalId", "int", 1), new CatalogColumn("CurrentDb", "SameNameObj", "S1", "int", 1) },
        new[] { "dbo", "CurrentDb", "OtherDb" });

    [Fact]
    public void CurrentDatabaseDot_ListsSchemasOfCurrentDatabase()
    {
        var items = Run("SELECT * FROM CurrentDb.|", current: CurrentWithSameNameSchema()).Items;
        Assert.Equal(new[] { "CurrentDb", "dbo", "OtherDb", "SameNameObj" }, items.Select(i => i.DisplayName));
        Assert.Equal(new[] { CompletionKind.Schema, CompletionKind.Schema, CompletionKind.Schema, CompletionKind.Table }, items.Select(i => i.Kind));

        // No schema named like the database: schemas only.
        var plain = Run("SELECT * FROM CurrentDb.|").Items;
        Assert.Equal(new[] { "dbo", "OtherDb" }, plain.Select(i => i.DisplayName));
        Assert.All(plain, i => Assert.Equal(CompletionKind.Schema, i.Kind));
    }

    [Theory]
    [InlineData("SELECT * FROM [CurrentDb].|")]
    [InlineData("SELECT * FROM \"CurrentDb\".|")]
    [InlineData("SELECT * FROM currentdb.|")]
    public void CurrentDatabaseDot_BracketsQuotesAndCase(string marked)
    {
        var items = Run(marked).Items;
        Assert.Equal(new[] { "dbo", "OtherDb" }, items.Select(i => i.DisplayName));
        Assert.All(items, i => Assert.Equal(CompletionKind.Schema, i.Kind));
    }

    [Fact]
    public void CurrentDatabaseDot_WorksWithoutCrossDatabaseScope()
    {
        var caret = "SELECT * FROM CurrentDb.|".IndexOf('|');
        var items = SqlCompletion.Complete("SELECT * FROM CurrentDb.", caret, Current()).Items;
        Assert.Equal(new[] { "dbo", "OtherDb" }, items.Select(i => i.DisplayName));
        Assert.All(items, i => Assert.Equal(CompletionKind.Schema, i.Kind));
    }

    [Fact]
    public void CurrentDatabaseSchemaDot_AndDoubleDot_ListObjects()
    {
        Assert.Equal("Local", Assert.Single(Run("SELECT * FROM CurrentDb.dbo.|").Items).DisplayName);
        Assert.Equal("Local", Assert.Single(Run("SELECT * FROM CurrentDb..|").Items).DisplayName);
        Assert.Equal("SchemaNamedLikeDb", Assert.Single(Run("SELECT * FROM [CurrentDb].[OtherDb].|").Items).DisplayName);
    }

    [Fact]
    public void CurrentDatabaseSchemaTableDot_AndAlias_ListColumns()
    {
        Assert.Equal("LocalId", Assert.Single(Run("SELECT * FROM CurrentDb.dbo.Local.|").Items).DisplayName);
        Assert.Equal("LocalId", Assert.Single(Run("SELECT l.| FROM CurrentDb.dbo.Local l").Items).DisplayName);
        Assert.Equal("LocalId", Assert.Single(Run("SELECT Local.| FROM CurrentDb..Local").Items).DisplayName);
    }

    [Fact]
    public void AliasNamedLikeCurrentDatabase_KeepsAliasColumns()
    {
        var items = Run("SELECT CurrentDb.| FROM dbo.Local CurrentDb", current: CurrentWithSameNameSchema()).Items;
        Assert.Equal("LocalId", items[0].DisplayName);
        Assert.Equal(CompletionKind.Field, items[0].Kind);
        Assert.DoesNotContain(items, i => i.Kind == CompletionKind.Schema);
    }
    // ===== Loader SQL =====

    [Fact]
    public void QualifyCatalogViews_PrefixesCatalogViewsWithBracketedDatabase()
    {
        var sql = CompletionCatalogLoader.QualifyCatalogViews(CompletionCatalogLoader.ObjectsSql, CompletionCatalogLoader.BracketName("My]Db"));
        Assert.Contains("[My]]Db].sys.objects", sql);
        Assert.Contains("[My]]Db].sys.schemas", sql);
        Assert.Contains("[My]]Db].sys.types", sql);
        Assert.DoesNotContain(" FROM sys.", sql);
        var cols = CompletionCatalogLoader.QualifyCatalogViews(CompletionCatalogLoader.ColumnsSql, "[x]");
        Assert.Contains("[x].sys.columns", cols);
    }

    private static async Task Exec(SqlConnection conn, string sql)
    {
        await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 60 };
        await cmd.ExecuteNonQueryAsync();
    }

    // ===== Live =====

    [Fact]
    public async Task Live_OtherDatabaseCatalog_LoadedWithThreePartNames()
    {
        if (string.IsNullOrWhiteSpace(ConnStr))
        {
            _out.WriteLine("SQLEXPERT_IT_CONNSTR não definido: teste de integração ignorado.");
            return;
        }
        await using var conn = new SqlConnection(ConnStr);
        await conn.OpenAsync();
        var current = conn.Database;
        var databases = await CompletionCatalogLoader.LoadDatabasesAsync(conn);
        Assert.Contains(databases, d => d.Equals("master", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(databases, d => d.Equals(current, StringComparison.OrdinalIgnoreCase));

        // Temporary second database with a schema, a table and a view.
        var other = "SqlExpertItCross_" + Guid.NewGuid().ToString("N")[..8];
        await Exec(conn, $"CREATE DATABASE [{other}];");
        try
        {
            await Exec(conn, $"USE [{other}];");
            await Exec(conn, "CREATE SCHEMA sales;");
            await Exec(conn, "CREATE TABLE sales.Orders (OrderId int NOT NULL, Total decimal(10,2) NULL);");
            await Exec(conn, "CREATE TABLE dbo.Customers (CustomerId int NOT NULL, Name nvarchar(50) NULL);");
            await Exec(conn, "EXEC(N'CREATE VIEW dbo.vwCustomers AS SELECT CustomerId, Name FROM dbo.Customers');");
            await Exec(conn, $"USE [{current.Replace("]", "]]")}];");            databases = await CompletionCatalogLoader.LoadDatabasesAsync(conn);
            Assert.Contains(databases, d => d.Equals(other, StringComparison.OrdinalIgnoreCase));

            var catalog = await CompletionCatalogLoader.LoadOtherDatabaseAsync(conn, other);
            Assert.NotNull(catalog);
            Assert.Equal(current, conn.Database); // the connection's database was not changed
            Assert.Contains(catalog!.Objects, o => o.Schema == "sales" && o.Name == "Orders" && o.Kind == CompletionKind.Table);
            Assert.Contains(catalog.Objects, o => o.Name == "vwCustomers" && o.Kind == CompletionKind.View);
            Assert.Contains(catalog.Schemas, s => s == "sales");

            var scope = new CrossDatabaseScope(current, databases);
            scope.SetCatalog(other, catalog);
            List<SqlCompletionItem> Items(string marked) { var at = marked.IndexOf('|', StringComparison.Ordinal); return SqlCompletion.Complete(marked.Remove(at, 1), at, CompletionCatalog.Empty(current), crossDatabase: scope).Items; }

            var schemas = Items($"SELECT * FROM {other}.|");
            Assert.Contains(schemas, i => i.Kind == CompletionKind.Schema && i.DisplayName == "sales");
            Assert.Contains(schemas, i => i.Kind == CompletionKind.Schema && i.DisplayName == "dbo");

            var sales = Items($"SELECT * FROM [{other}].[sales].|");
            Assert.Equal("Orders", Assert.Single(sales).DisplayName);

            var dbo = Items($"SELECT * FROM {other}..|");
            Assert.Contains(dbo, i => i.DisplayName == "Customers");
            Assert.Contains(dbo, i => i.DisplayName == "vwCustomers");

            var cols = Items($"SELECT {other}.dbo.Customers.| FROM {other}.dbo.Customers");
            Assert.Equal(new[] { "CustomerId", "Name" }, cols.Select(i => i.DisplayName));

            var alias = Items($"SELECT c.| FROM {other}.dbo.Customers c");
            Assert.Equal(new[] { "CustomerId", "Name" }, alias.Select(i => i.DisplayName));
        }
        finally
        {
            await Exec(conn, $"USE [{current.Replace("]", "]]")}];");
            await Exec(conn, $"ALTER DATABASE [{other}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{other}];");
        }
        Assert.Null(await CompletionCatalogLoader.LoadOtherDatabaseAsync(conn, "sqlexpert_it_missing_" + Guid.NewGuid().ToString("N")[..8]));
    }
    /// <summary>
    /// Editor database A has a schema named like database B; B has only dbo, or also a schema named B.
    /// "B." must list the schemas of B only.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Live_OtherDatabaseDot_ListsOnlySchemasOfThatDatabase(bool otherHasSchemaNamedLikeItself)
    {
        if (string.IsNullOrWhiteSpace(ConnStr))
        {
            _out.WriteLine("SQLEXPERT_IT_CONNSTR não definido: teste de integração ignorado.");
            return;
        }
        await using var conn = new SqlConnection(ConnStr);
        await conn.OpenAsync();
        var original = conn.Database;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var editorDb = "SqlExpertItEd_" + suffix;
        var otherDb = "SqlExpertItOt_" + suffix;
        await Exec(conn, $"CREATE DATABASE [{editorDb}];");
        try
        {
            await Exec(conn, $"CREATE DATABASE [{otherDb}];");
            await Exec(conn, $"USE [{editorDb}];");
            await Exec(conn, $"CREATE SCHEMA [{otherDb}];");
            await Exec(conn, $"CREATE TABLE [{otherDb}].T1 (Id int NOT NULL);");
            await Exec(conn, "CREATE SCHEMA Extra;");
            if (otherHasSchemaNamedLikeItself)
            {
                await Exec(conn, $"USE [{otherDb}];");
                await Exec(conn, $"CREATE SCHEMA [{otherDb}];");
            }
            await Exec(conn, $"USE [{editorDb}];");

            var current = await CompletionCatalogLoader.LoadAsync(conn);
            Assert.Contains(current.Schemas, s => s.Equals(otherDb, StringComparison.OrdinalIgnoreCase));
            var databases = await CompletionCatalogLoader.LoadDatabasesAsync(conn);
            var other = await CompletionCatalogLoader.LoadOtherDatabaseAsync(conn, otherDb);
            Assert.NotNull(other);
            Assert.Equal(otherDb, other!.Database);

            var scope = new CrossDatabaseScope(editorDb, databases);
            scope.SetCatalog(otherDb, other);
            var text = $"SELECT * FROM {otherDb}.";
            var items = SqlCompletion.Complete(text, text.Length, current, crossDatabase: scope).Items;
            _out.WriteLine($"{text}| => " + string.Join(", ", items.Select(i => i.TypeText + " " + i.DisplayName)));

            // Schemas of B first, then T1 of the editor database's schema named B.
            var expectedSchemas = (otherHasSchemaNamedLikeItself ? new[] { "dbo", otherDb } : new[] { "dbo" }).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            Assert.Equal(expectedSchemas.Concat(new[] { "T1" }), items.Select(i => i.DisplayName));
            Assert.All(items.Take(expectedSchemas.Count), i => Assert.Equal(CompletionKind.Schema, i.Kind));
            Assert.Equal(CompletionKind.Table, items[^1].Kind);
            Assert.DoesNotContain(items, i => i.DisplayName == "Extra");
        }
        finally
        {
            await Exec(conn, $"USE [{original.Replace("]", "]]")}];");
            foreach (var db in new[] { editorDb, otherDb })
                await Exec(conn, $"IF DB_ID(N'{db}') IS NOT NULL BEGIN ALTER DATABASE [{db}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{db}]; END");
        }
    }
    /// <summary>
    /// Editor database A: "A." lists the schemas of A; when A also has a schema named A, that schema's objects follow
    /// the schemas. "A.dbo." / "A.." list dbo objects, "A.dbo.t." and aliases of A.dbo.t list columns.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Live_CurrentDatabaseDot_ListsSchemasOfCurrentDatabase(bool currentHasSchemaNamedLikeItself)
    {
        if (string.IsNullOrWhiteSpace(ConnStr))
        {
            _out.WriteLine("SQLEXPERT_IT_CONNSTR não definido: teste de integração ignorado.");
            return;
        }
        await using var conn = new SqlConnection(ConnStr);
        await conn.OpenAsync();
        var original = conn.Database;
        var db = "SqlExpertItCur_" + Guid.NewGuid().ToString("N")[..8];
        await Exec(conn, $"CREATE DATABASE [{db}];");
        try
        {
            await Exec(conn, $"USE [{db}];");
            await Exec(conn, "CREATE SCHEMA sales;");
            await Exec(conn, "CREATE TABLE dbo.Customers (CustomerId int NOT NULL, Name nvarchar(50) NULL);");
            await Exec(conn, "CREATE TABLE sales.Orders (OrderId int NOT NULL);");
            if (currentHasSchemaNamedLikeItself)
            {
                await Exec(conn, $"CREATE SCHEMA [{db}];");
                await Exec(conn, $"CREATE TABLE [{db}].SameName (Id int NOT NULL);");
            }
            var current = await CompletionCatalogLoader.LoadAsync(conn);
            var databases = await CompletionCatalogLoader.LoadDatabasesAsync(conn);
            var scope = new CrossDatabaseScope(db, databases);
            List<SqlCompletionItem> Items(string marked) { var at = marked.IndexOf('|', StringComparison.Ordinal); return SqlCompletion.Complete(marked.Remove(at, 1), at, current, crossDatabase: scope).Items; }
            string Show(string marked) => $"{marked} => " + string.Join(", ", Items(marked).Select(i => i.TypeText + " " + i.DisplayName));

            foreach (var m in new[] { $"SELECT * FROM {db}.|", $"SELECT * FROM {db}.dbo.|", $"SELECT * FROM {db}..|", $"SELECT * FROM {db}.dbo.Customers.|", $"SELECT c.| FROM {db}.dbo.Customers c" })
                _out.WriteLine(Show(m));

            var dot = Items($"SELECT * FROM {db}.|");
            var schemaNames = new List<string> { "dbo", "sales" };
            if (currentHasSchemaNamedLikeItself) schemaNames.Add(db);
            schemaNames.Sort(StringComparer.OrdinalIgnoreCase);
            var expected = currentHasSchemaNamedLikeItself ? schemaNames.Concat(new[] { "SameName" }) : schemaNames;
            Assert.Equal(expected, dot.Select(i => i.DisplayName));
            Assert.All(dot.Take(schemaNames.Count), i => Assert.Equal(CompletionKind.Schema, i.Kind));
            if (currentHasSchemaNamedLikeItself) Assert.Equal(CompletionKind.Table, dot[^1].Kind);

            Assert.Equal("Customers", Assert.Single(Items($"SELECT * FROM {db}.dbo.|")).DisplayName);
            Assert.Equal("Customers", Assert.Single(Items($"SELECT * FROM {db}..|")).DisplayName);
            Assert.Equal("Orders", Assert.Single(Items($"SELECT * FROM [{db}].[sales].|")).DisplayName);
            Assert.Equal(new[] { "CustomerId", "Name" }, Items($"SELECT * FROM {db}.dbo.Customers.|").Select(i => i.DisplayName));
            Assert.Equal(new[] { "CustomerId", "Name" }, Items($"SELECT c.| FROM {db}.dbo.Customers c").Select(i => i.DisplayName));
        }
        finally
        {
            await Exec(conn, $"USE [{original.Replace("]", "]]")}];");
            await Exec(conn, $"IF DB_ID(N'{db}') IS NOT NULL BEGIN ALTER DATABASE [{db}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{db}]; END");
        }
    }
}

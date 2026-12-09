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
        var items = Run("SELECT * FROM OtherDb.|").Items;
        Assert.Equal(new[] { "dbo", "empty_schema", "sales" }, items.Select(i => i.DisplayName));
        Assert.All(items, i => Assert.Equal(CompletionKind.Schema, i.Kind));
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
    public void DatabaseNameThatIsAlsoASchema_OtherDatabaseWins_OnlyWhenNotCurrent()
    {
        // Current database has a schema "OtherDb": typing "OtherDb." lists the schemas of the database OtherDb.
        var items = Run("SELECT * FROM OtherDb.|").Items;
        Assert.DoesNotContain(items, i => i.DisplayName == "SchemaNamedLikeDb");
    }

    [Fact]
    public void UnknownDatabase_OrCatalogNotLoaded_ShowsNothingNew()
    {
        var scope = new CrossDatabaseScope("CurrentDb", new[] { "OtherDb" }); // catalog not loaded
        Assert.Empty(Run("SELECT * FROM OtherDb.|", scope).Items);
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
        Assert.Empty(items);
    }

    [Fact]
    public void OtherDatabaseDot_CurrentDatabaseHasSchemaNamedLikeOtherDatabase_OnlyOtherDatabaseSchemas()
    {
        // Current() has schemas dbo and OtherDb. Other() has dbo, sales, empty_schema.
        var items = Run("SELECT * FROM OtherDb.|").Items;
        Assert.Equal(new[] { "dbo", "empty_schema", "sales" }, items.Select(i => i.DisplayName));
        Assert.All(items, i => Assert.Equal(CompletionKind.Schema, i.Kind));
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
        Assert.Equal(new[] { "dbo", "OtherDb" }, items.Select(i => i.DisplayName));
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

            var expected = otherHasSchemaNamedLikeItself ? new[] { "dbo", otherDb } : new[] { "dbo" };
            Assert.Equal(expected.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), items.Select(i => i.DisplayName).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            Assert.All(items, i => Assert.Equal(CompletionKind.Schema, i.Kind));
            Assert.DoesNotContain(items, i => i.DisplayName == "Extra");
            Assert.DoesNotContain(items, i => i.DisplayName == "T1");
        }
        finally
        {
            await Exec(conn, $"USE [{original.Replace("]", "]]")}];");
            foreach (var db in new[] { editorDb, otherDb })
                await Exec(conn, $"IF DB_ID(N'{db}') IS NOT NULL BEGIN ALTER DATABASE [{db}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{db}]; END");
        }
    }
}

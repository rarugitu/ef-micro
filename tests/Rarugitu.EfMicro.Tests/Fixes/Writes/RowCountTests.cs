namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

/// <summary>W-3: the affected-row count of a write by key comes from the statement, and a negative count is an error.</summary>
public sealed class RowCountTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A driver that reports -1 rows for everything, as SqlClient does under SET NOCOUNT ON.</summary>
    private static WritesFakeConnection NoCount() => new() { NonQuery = _ => -1, Scalar = _ => -1 };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Update_fails_when_the_driver_reports_a_negative_row_count(bool sqlServer)
    {
        var connection = NoCount();
        await using var db = WritesUnitContext.Create(connection, sqlServer);
        var entity = new WritesUnitVersioned { Id = 1, Name = "a", Version = 3 };

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.Versioned.UpdateAsync(entity, Ct));

        Assert.Contains("did not report", error.Message, StringComparison.Ordinal);
        Assert.Equal(3, entity.Version);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delete_fails_when_the_driver_reports_a_negative_row_count(bool sqlServer)
    {
        var connection = NoCount();
        await using var db = WritesUnitContext.Create(connection, sqlServer);

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.Plain.DeleteAsync(new WritesUnitPlain { Id = 1 }, Ct));

        Assert.Contains("did not report", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SqlServer_update_reads_the_count_selected_by_the_statement_not_the_driver_count()
    {
        // The driver adds rows changed by triggers to its count (here 1), the statement's own @@ROWCOUNT is 0.
        var connection = new WritesFakeConnection { NonQuery = _ => 1, Scalar = _ => 0 };
        await using var db = WritesUnitContext.Create(connection, sqlServer: true);
        var entity = new WritesUnitVersioned { Id = 1, Name = "a", Version = 3 };

        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.Versioned.UpdateAsync(entity, Ct));

        Assert.Equal(3, entity.Version);
        var (method, text) = Assert.Single(connection.Executed);
        Assert.Equal("Scalar", method);
        Assert.EndsWith("SELECT @@ROWCOUNT;", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SqlServer_delete_reads_the_count_selected_by_the_statement_not_the_driver_count()
    {
        var connection = new WritesFakeConnection { NonQuery = _ => 1, Scalar = _ => 0 };
        await using var db = WritesUnitContext.Create(connection, sqlServer: true);

        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.Plain.DeleteAsync(new WritesUnitPlain { Id = 1 }, Ct));

        Assert.Equal("Scalar", Assert.Single(connection.Executed).Method);
    }

    [Fact]
    public async Task SqlServer_update_succeeds_on_one_selected_row()
    {
        var connection = new WritesFakeConnection { NonQuery = _ => -1, Scalar = _ => 1 };
        await using var db = WritesUnitContext.Create(connection, sqlServer: true);
        var entity = new WritesUnitVersioned { Id = 1, Name = "a", Version = 3 };

        await db.Versioned.UpdateAsync(entity, Ct);

        Assert.Equal(4, entity.Version);
    }

    [Fact]
    public void SqlServer_update_and_delete_without_read_back_select_their_row_count()
    {
        using var db = WritesUnitContext.Create(new WritesFakeConnection(), sqlServer: true);

        Assert.Equal(
            """
            UPDATE [Versioned] SET [Name] = @p0, [Version] = @p1 + 1
            WHERE [Id] = @p2 AND [Version] = @p1;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Update<WritesUnitVersioned>(db));
        Assert.Equal(
            """
            DELETE FROM [Plain]
            WHERE [Id] = @p0;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Delete<WritesUnitPlain>(db));
    }
}

/// <summary>W-3: set-based writes on SQL Server return the statement's own row count, also under SET NOCOUNT ON.</summary>
public sealed class SetBasedRowCountTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SqlServer_ExecuteDelete_and_ExecuteUpdate_return_the_selected_row_count()
    {
        var connection = new WritesFakeConnection { NonQuery = _ => -1, Scalar = _ => 7 };
        await using var db = WritesUnitContext.Create(connection, sqlServer: true);

        Assert.Equal(7, await db.Plain.Where(p => p.Id > 1).ExecuteDeleteAsync(Ct));
        Assert.Equal(7, await db.Plain.Where(p => p.Id > 1).ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, "x"), Ct));

        Assert.All(connection.Executed, e =>
        {
            Assert.Equal("Scalar", e.Method);
            Assert.EndsWith(";\nSELECT @@ROWCOUNT;", e.CommandText, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task PostgreSql_ExecuteDelete_returns_the_driver_row_count()
    {
        var connection = new WritesFakeConnection { NonQuery = _ => 3, Scalar = _ => throw new InvalidOperationException("not used") };
        await using var db = WritesUnitContext.Create(connection, sqlServer: false);

        Assert.Equal(3, await db.Plain.Where(p => p.Id > 1).ExecuteDeleteAsync(Ct));
        Assert.Equal("NonQuery", Assert.Single(connection.Executed).Method);
    }
}

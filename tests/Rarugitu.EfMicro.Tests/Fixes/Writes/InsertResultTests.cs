using System.Data;
using System.Data.Common;
using Npgsql;

namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

/// <summary>A reader whose <c>NextResult</c> into result set <c>failAt</c> throws, like a provider reporting that statement's error.</summary>
internal sealed class WritesFailingReader(DbDataReader inner, int failAt, Exception error) : DbDataReader
{
    private int _resultSet;

    public override bool NextResult()
    {
        if (++_resultSet == failAt)
        {
            throw error;
        }

        return inner.NextResult();
    }

    public override bool Read() => inner.Read();

    public override object GetValue(int ordinal) => inner.GetValue(ordinal);

    public override int FieldCount => inner.FieldCount;

    public override object this[int ordinal] => inner[ordinal];

    public override object this[string name] => inner[name];

    public override int RecordsAffected => -1;

    public override bool HasRows => inner.HasRows;

    public override bool IsClosed => inner.IsClosed;

    public override int Depth => 0;

    public override bool GetBoolean(int ordinal) => inner.GetBoolean(ordinal);

    public override byte GetByte(int ordinal) => inner.GetByte(ordinal);

    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);

    public override char GetChar(int ordinal) => inner.GetChar(ordinal);

    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);

    public override string GetDataTypeName(int ordinal) => inner.GetDataTypeName(ordinal);

    public override DateTime GetDateTime(int ordinal) => inner.GetDateTime(ordinal);

    public override decimal GetDecimal(int ordinal) => inner.GetDecimal(ordinal);

    public override double GetDouble(int ordinal) => inner.GetDouble(ordinal);

    public override Type GetFieldType(int ordinal) => inner.GetFieldType(ordinal);

    public override float GetFloat(int ordinal) => inner.GetFloat(ordinal);

    public override Guid GetGuid(int ordinal) => inner.GetGuid(ordinal);

    public override short GetInt16(int ordinal) => inner.GetInt16(ordinal);

    public override int GetInt32(int ordinal) => inner.GetInt32(ordinal);

    public override long GetInt64(int ordinal) => inner.GetInt64(ordinal);

    public override string GetName(int ordinal) => inner.GetName(ordinal);

    public override int GetOrdinal(string name) => inner.GetOrdinal(name);

    public override string GetString(int ordinal) => inner.GetString(ordinal);

    public override int GetValues(object[] values) => inner.GetValues(values);

    public override bool IsDBNull(int ordinal) => inner.IsDBNull(ordinal);

    public override System.Collections.IEnumerator GetEnumerator() => ((System.Collections.IEnumerable)inner).GetEnumerator();
}

/// <summary>
/// W-13: inserts check the number of inserted rows when nothing is read back, and a failed range names the failing
/// entity's index and key values when the provider reports which statement failed.
/// </summary>
public sealed class InsertResultTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WritesUnitPerson[] People(int count) => [.. Enumerable.Range(0, count).Select(i => new WritesUnitPerson { Email = $"p{i}@example.com", Name = "n" })];

    [Fact]
    public async Task PostgreSql_InsertAsync_that_inserts_no_row_throws()
    {
        var connection = new WritesFakeConnection { NonQuery = _ => 0 };
        await using var db = WritesUnitPersonContext.Create(connection, sqlServer: false, sensitive: false);

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.People.InsertAsync(People(1)[0], Ct));

        Assert.StartsWith("EF Micro: inserting a 'WritesUnitPerson' into 'People' failed: the database inserted 0 rows instead of 1.", error.Message, StringComparison.Ordinal);
        Assert.Equal(["p0@example.com"], error.KeyValues);
        Assert.Null(error.EntityIndex);
        Assert.DoesNotContain("p0@example.com", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostgreSql_InsertRangeAsync_that_inserts_fewer_rows_throws_and_rolls_back()
    {
        var connection = new WritesFakeConnection { NonQuery = _ => 2 };
        await using var db = WritesUnitPersonContext.Create(connection, sqlServer: false, sensitive: false);

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.People.InsertRangeAsync(People(3), Ct));

        Assert.Contains("inserting 3 'WritesUnitPerson' entities (indexes 0 to 2 of the range) into 'People' failed: the database inserted 2 rows instead of 3.", error.Message, StringComparison.Ordinal);
        Assert.Empty(error.KeyValues);
        Assert.Null(error.EntityIndex);
    }

    [Fact]
    public async Task SqlServer_inserts_without_read_back_select_their_row_count()
    {
        var connection = new WritesFakeConnection { Reader = _ => WritesFakeConnection.Rows([1], [0], [1]) };
        await using var db = WritesUnitPersonContext.Create(connection, sqlServer: true, sensitive: false);

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.People.InsertRangeAsync(People(3), Ct));

        Assert.Contains("inserting the 'WritesUnitPerson' at index 1 of the range into 'People' failed: the database inserted 0 rows instead of 1.", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, error.EntityIndex);
        Assert.Equal(["p1@example.com"], error.KeyValues);
        var (method, sql) = Assert.Single(connection.Executed);
        Assert.Equal("Reader", method);
        Assert.Equal(3, sql.Split("SELECT @@ROWCOUNT;").Length - 1);
    }

    [Fact]
    public async Task SqlServer_InsertAsync_reads_its_row_count()
    {
        var connection = new WritesFakeConnection { Reader = _ => WritesFakeConnection.Rows([0]) };
        await using var db = WritesUnitPersonContext.Create(connection, sqlServer: true, sensitive: false);

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.People.InsertAsync(People(1)[0], Ct));

        Assert.Contains("inserting a 'WritesUnitPerson' into 'People' failed: the database inserted 0 rows instead of 1.", error.Message, StringComparison.Ordinal);

        connection.Reader = _ => WritesFakeConnection.Rows([1]);
        await db.People.InsertAsync(People(1)[0], Ct);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_provider_error_on_a_later_statement_names_that_entity(bool sqlServer)
    {
        var failure = new PostgresException("check violation", "ERROR", "ERROR", PostgresErrorCodes.CheckViolation);
        var connection = new WritesFakeConnection { Reader = _ => new WritesFailingReader(WritesFakeConnection.Rows([1], [2], [3], [4]), failAt: 2, failure) };
        await using var db = WritesUnitContext.Create(connection, sqlServer);
        var rows = Enumerable.Range(0, 4).Select(i => new WritesUnitPlain { Name = "r" + i }).ToArray();

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.Plain.InsertRangeAsync(rows, Ct));

        Assert.Same(failure, error.InnerException);
        Assert.Equal(2, error.EntityIndex);
        Assert.Equal([0], error.KeyValues); // the store-generated key was never read back
        Assert.StartsWith("EF Micro: inserting the 'WritesUnitPlain' at index 2 of the range in 'Plain' failed (", error.Message, StringComparison.Ordinal);
        Assert.All(rows, r => Assert.Equal(0, r.Id)); // generated values are written back only after the commit
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_provider_error_when_executing_the_batch_names_the_first_entity(bool sqlServer)
    {
        var failure = new PostgresException("check violation", "ERROR", "ERROR", PostgresErrorCodes.CheckViolation);
        var connection = new WritesFakeConnection { Reader = _ => throw failure };
        await using var db = WritesUnitContext.Create(connection, sqlServer);

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.Plain.InsertRangeAsync([new WritesUnitPlain { Name = "a" }, new WritesUnitPlain { Name = "b" }], Ct));

        Assert.Equal(0, error.EntityIndex);
    }
}

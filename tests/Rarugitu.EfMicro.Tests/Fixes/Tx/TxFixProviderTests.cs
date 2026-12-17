#pragma warning disable EFMICRO001 // The provider SPI is experimental.
using Microsoft.Data.SqlClient;
using Npgsql;
using Rarugitu.EfMicro.PostgreSql;
using Rarugitu.EfMicro.SqlServer;

namespace Rarugitu.EfMicro.Tests.Fixes.Tx;

/// <summary>Provider hooks of the transaction fixes (W-1, W-2).</summary>
public class TxFixProviderTests
{
    [Theory]
    [InlineData("Host=h;Database=d", true)]
    [InlineData("Host=h;Database=d;Enlist=true", true)]
    [InlineData("Host=h;Database=d;Enlist=false", false)]
    public void PostgreSQL_reads_Enlist_from_the_connection_string(string connectionString, bool expected)
    {
        using var connection = new NpgsqlConnection(connectionString);

        Assert.Equal(expected, new NpgsqlDatabaseProvider().EnlistsInAmbientTransaction(connection));
    }

    [Theory]
    [InlineData("Server=s;Database=d", true)]
    [InlineData("Server=s;Database=d;Enlist=yes", true)]
    [InlineData("Server=s;Database=d;Enlist=false", false)]
    [InlineData("Server=s;Database=d;Enlist=no", false)]
    public void SQL_Server_reads_Enlist_from_the_connection_string(string connectionString, bool expected)
    {
        using var connection = new SqlConnection(connectionString);

        Assert.Equal(expected, new SqlServerDatabaseProvider().EnlistsInAmbientTransaction(connection));
    }

    [Fact]
    public void Only_SqlClient_requires_the_transaction_on_every_command()
    {
        Assert.True(new SqlServerDatabaseProvider().RequiresTransactionOnCommands);
        Assert.False(new NpgsqlDatabaseProvider().RequiresTransactionOnCommands);
    }

    [Fact]
    public void Savepoint_statements_are_sent_with_the_write_only_on_PostgreSQL()
    {
        var postgres = new NpgsqlDatabaseProvider();
        var sqlServer = new SqlServerDatabaseProvider();

        Assert.True(postgres.SupportsSavepointStatements);
        Assert.False(sqlServer.SupportsSavepointStatements);
        Assert.Equal("SAVEPOINT \"__EFMicroSavepoint\";", postgres.CreateSavepointSql("__EFMicroSavepoint"));
        Assert.Equal("RELEASE SAVEPOINT \"__EFMicroSavepoint\";", postgres.ReleaseSavepointSql("__EFMicroSavepoint"));
        Assert.Equal("ROLLBACK TO SAVEPOINT \"__EFMicroSavepoint\";", postgres.RollbackToSavepointSql("__EFMicroSavepoint"));
    }

    [Fact]
    public void Ranges_in_a_scope_get_savepoint_statements_on_both_providers()
    {
        var postgres = new NpgsqlDatabaseProvider();
        var sqlServer = new SqlServerDatabaseProvider();

        Assert.True(postgres.SupportsSavepointsInAmbientTransaction);
        Assert.True(sqlServer.SupportsSavepointsInAmbientTransaction);
        Assert.Equal("SAVE TRANSACTION [__EFMicroSavepoint];", sqlServer.CreateSavepointSql("__EFMicroSavepoint"));
        Assert.Equal("ROLLBACK TRANSACTION [__EFMicroSavepoint];", sqlServer.RollbackToSavepointSql("__EFMicroSavepoint"));
        Assert.Equal(string.Empty, sqlServer.ReleaseSavepointSql("__EFMicroSavepoint"));
    }
}

using System.Data.Common;
using System.Transactions;
using Rarugitu.EfMicro.Diagnostics;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>
/// TX-1: a write in a transaction or scope whose token is cancelled when its rows are already written either succeeds or
/// throws and leaves none of them. The hook cancels at the last moment, before the savepoint is released.
/// </summary>
public abstract class TxFixCancelledWriteTests(TxFixFixture fixture) : TxFixTestBase(fixture)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InsertRangeAsync_cancelled_after_its_last_command_leaves_no_rows_when_it_throws(bool inScope, bool severalCommands)
    {
        var p = Unique("cancel-range");
        using var cancellation = new CancellationTokenSource();
        var hook = new CancelOnExecuted(cancellation, commands: severalCommands ? 2 : 1);
        await using var db = Fixture.Db(o => o.AddInterceptors(hook));

        // More than one command: the default batch size is 42 rows.
        var items = Enumerable.Range(0, severalCommands ? 60 : 2).Select(i => Item(p + i)).ToList();
        var thrown = false;
        async Task InsertAsync()
        {
            try
            {
                await db.TxFixItems.InsertRangeAsync(items, cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                thrown = true;
            }
        }

        if (inScope)
        {
            using var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
            await InsertAsync();
            scope.Complete();
        }
        else
        {
            await using var tx = await db.BeginTransactionAsync(Ct);
            await InsertAsync();
            await tx.CommitAsync(Ct);
        }

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(thrown ? 0 : items.Count, await Fixture.CountItemsAsync(p));
    }

    private sealed class CancelOnExecuted(CancellationTokenSource source, int commands) : IMicroCommandInterceptor
    {
        private int _remaining = commands;

        public ValueTask CommandExecutedAsync(DbCommand command, MicroCommandEventData eventData, CancellationToken cancellationToken)
        {
            if (--_remaining == 0)
            {
                source.Cancel();
            }

            return default;
        }
    }
}

[Collection(PostgreSqlTxFixCollection.Name)]
public sealed class PostgreSqlTxFixCancelledWriteTests(PostgreSqlTxFixFixture fixture) : TxFixCancelledWriteTests(fixture);

[Collection(SqlServerTxFixCollection.Name)]
public sealed class SqlServerTxFixCancelledWriteTests(SqlServerTxFixFixture fixture) : TxFixCancelledWriteTests(fixture);

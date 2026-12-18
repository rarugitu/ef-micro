// Ported from dotnet/efcore 8fc973b29e5f test/EFCore.Specification.Tests/TestUtilities/BulkUpdatesAsserter.cs by import.py. Do not edit.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable disable
using Rarugitu.EfMicro.NorthwindTests.BulkUpdates;

namespace Rarugitu.EfMicro.NorthwindTests.TestUtilities;

public class BulkUpdatesAsserter(IBulkUpdatesFixtureBase queryFixture, Func<Expression, Expression> rewriteServerQueryExpression)
{
    private readonly Func<MicroContext> _contextCreator = queryFixture.GetContextCreator();
    private readonly Action<DatabaseFacade, IDbContextTransaction> _useTransaction = queryFixture.GetUseTransaction();
    private readonly Func<MicroContext, ISetSource> _setSourceCreator = queryFixture.GetSetSourceCreator();
    private readonly Func<Expression, Expression> _rewriteServerQueryExpression = rewriteServerQueryExpression;
    private readonly IReadOnlyDictionary<Type, object> _entitySorters = queryFixture.EntitySorters ?? new Dictionary<Type, object>();

    public Task AssertDelete<TResult>(
        bool async,
        Func<ISetSource, IQueryable<TResult>> query,
        int rowsAffectedCount)
        => TestHelpers.ExecuteWithStrategyInTransactionAsync(
            _contextCreator, _useTransaction,
            async context =>
            {
                var processedQuery = RewriteServerQuery(query(_setSourceCreator(context)));

                var result = await processedQuery.ExecuteDeleteAsync();

                Assert.Equal(rowsAffectedCount, result);
            });

    public Task AssertUpdate<TResult, TEntity>(
        bool async,
        Func<ISetSource, IQueryable<TResult>> query,
        Expression<Func<TResult, TEntity>> entitySelector,
        Action<UpdateSettersBuilder<TResult>> setPropertyCalls,
        int rowsAffectedCount,
        Action<IReadOnlyList<TEntity>, IReadOnlyList<TEntity>> asserter)
        where TResult : class
        => TestHelpers.ExecuteWithStrategyInTransactionAsync(
            _contextCreator, _useTransaction,
            async context =>
            {
                var elementSorter = (Func<TEntity, object>)_entitySorters[typeof(TEntity)];

                var processedQuery = RewriteServerQuery(query(_setSourceCreator(context)));

                var before = processedQuery.AsNoTracking().Select(entitySelector).OrderBy(elementSorter).ToList();

                var result = await processedQuery.ExecuteUpdateAsync(setPropertyCalls);

                Assert.Equal(rowsAffectedCount, result);

                var after = processedQuery.AsNoTracking().Select(entitySelector).OrderBy(elementSorter).ToList();

                asserter?.Invoke(before, after);
            });

    private IQueryable<T> RewriteServerQuery<T>(IQueryable<T> query)
        => query.Provider.CreateQuery<T>(_rewriteServerQueryExpression(query.Expression));
}

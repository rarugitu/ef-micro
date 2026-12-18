// Ported from dotnet/efcore 8fc973b29e5f test/EFCore.Specification.Tests/Query/IQueryFixtureBase.cs by import.py. Do not edit.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Rarugitu.EfMicro.NorthwindTests.Query;

public interface IQueryFixtureBase
{
    Func<MicroContext> GetContextCreator();

    Func<MicroContext, ISetSource> GetSetSourceCreator()
        => context => new DefaultSetSource(context);

    ISetSource GetExpectedData();

    IReadOnlyDictionary<Type, object> EntitySorters { get; }

    IReadOnlyDictionary<Type, object> EntityAsserters { get; }

    ListLoggerFactory ListLoggerFactory { get; }

    private class DefaultSetSource(MicroContext context) : ISetSource
    {
        private readonly MicroContext _context = context;

        public IQueryable<TEntity> Set<TEntity>()
            where TEntity : class
            => _context.Set<TEntity>();
    }
}

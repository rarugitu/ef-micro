// Ported from dotnet/efcore 8fc973b29e5f test/EFCore.Specification.Tests/BulkUpdates/IBulkUpdatesFixtureBase.cs by import.py. Do not edit.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Rarugitu.EfMicro.NorthwindTests.BulkUpdates;

#nullable disable

public interface IBulkUpdatesFixtureBase : IQueryFixtureBase
{
    Action<DatabaseFacade, IDbContextTransaction> GetUseTransaction()
        => UseTransaction;

    void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction);
}

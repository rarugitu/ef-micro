// Ported from dotnet/efcore 8fc973b29e5f test/EFCore.Specification.Tests/TestUtilities/ISetSource.cs by import.py. Do not edit.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Rarugitu.EfMicro.NorthwindTests.TestUtilities;

public interface ISetSource
{
    IQueryable<TEntity> Set<TEntity>()
        where TEntity : class;
}

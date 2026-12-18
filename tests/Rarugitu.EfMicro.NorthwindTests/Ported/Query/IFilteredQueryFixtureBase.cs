// Ported from dotnet/efcore 8fc973b29e5f test/EFCore.Specification.Tests/Query/IFilteredQueryFixtureBase.cs by import.py. Do not edit.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Rarugitu.EfMicro.NorthwindTests.Query;

public interface IFilteredQueryFixtureBase : IQueryFixtureBase
{
    ISetSource GetFilteredExpectedData(MicroContext context);
}

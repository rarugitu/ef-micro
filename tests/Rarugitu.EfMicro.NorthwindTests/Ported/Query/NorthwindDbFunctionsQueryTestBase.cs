// Ported from dotnet/efcore 8fc973b29e5f test/EFCore.Specification.Tests/Query/NorthwindDbFunctionsQueryTestBase.cs by import.py. Do not edit.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Rarugitu.EfMicro.NorthwindTests.Model;

// ReSharper disable InconsistentNaming
namespace Rarugitu.EfMicro.NorthwindTests.Query;

public abstract class NorthwindDbFunctionsQueryTestBase<TFixture>(TFixture fixture) : QueryTestBase<TFixture>(fixture)
    where TFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>, new()
{
    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Like_literal(bool async)
        => AssertCount(
            async,
            ss => ss.Set<Customer>(),
            ss => ss.Set<Customer>(),
            c => MicroFunctions.Like(c.ContactName, "%M%"),
            c => c.ContactName.Contains("M") || c.ContactName.Contains("m"));

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Like_identity(bool async)
        => AssertCount(
            async,
            ss => ss.Set<Customer>(),
            ss => ss.Set<Customer>(),
            c => MicroFunctions.Like(c.ContactName, c.ContactName),
            c => true);

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Like_literal_with_escape(bool async)
        => AssertCount(
            async,
            ss => ss.Set<Customer>(),
            ss => ss.Set<Customer>(),
            c => MicroFunctions.Like(c.ContactName, "!%", "!"),
            c => c.ContactName.Contains("%"));

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Like_all_literals(bool async)
        => AssertCount(
            async,
            ss => ss.Set<Customer>(),
            ss => ss.Set<Customer>(),
            c => MicroFunctions.Like("FOO", "%O%"),
            c => "FOO".Contains("O") || "FOO".Contains("m"));

    [Theory, MemberData(nameof(IsAsyncData))]
    public virtual Task Like_all_literals_with_escape(bool async)
        => AssertCount(
            async,
            ss => ss.Set<Customer>(),
            ss => ss.Set<Customer>(),
            c => MicroFunctions.Like("%", "!%", "!"),
            c => "%".Contains("%"));

    protected NorthwindContext CreateContext()
        => Fixture.CreateContext();
}

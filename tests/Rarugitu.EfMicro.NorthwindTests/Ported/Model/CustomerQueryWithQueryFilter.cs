// Ported from dotnet/efcore 8fc973b29e5f test/EFCore.Specification.Tests/TestModels/Northwind/CustomerQueryWithQueryFilter.cs by import.py. Do not edit.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Rarugitu.EfMicro.NorthwindTests.Model;

#nullable disable

public class CustomerQueryWithQueryFilter
{
    public string CompanyName { get; set; }
    public int OrderCount { get; set; }
    public string SearchTerm { get; set; }
}

// Ported from dotnet/efcore 8fc973b29e5f test/EFCore.Specification.Tests/Query/NorthwindQueryFiltersCustomizer.cs by import.py. Do not edit.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Rarugitu.EfMicro.NorthwindTests.Model;

namespace Rarugitu.EfMicro.NorthwindTests.Query;

public class NorthwindQueryFiltersCustomizer : NoopModelCustomizer
{
    public override void Customize(ModelBuilder modelBuilder, MicroContext context)
        => ((NorthwindContext)context).ConfigureFilters(modelBuilder);
}

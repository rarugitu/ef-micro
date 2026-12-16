namespace Rarugitu.EfMicro.IntegrationTests.Infrastructure;

/// <summary>Seed data inserted by the schema scripts. Tests that write use unique values so they don't interfere.</summary>
public static class TestData
{
    public static readonly Guid DefaultTenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public static readonly Guid OtherTenant = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>Seeded products (Id 1..5): ten-unit price steps, product 5 inactive, product 4 without category.</summary>
    public const int SeededProductCount = 5;

    public static string Unique(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..12];
}

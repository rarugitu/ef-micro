using Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary>SQL Server cuts <c>nvarchar(n) + nvarchar(m)</c> at 4,000 characters, <c>varchar</c> at 8,000, without an error.</summary>
[Collection(TypesSqlServerCollection.Name)]
public sealed class LongTextTests(TypesSqlServerFixture fixture) : ProviderTestBase(fixture)
{
    [Fact]
    public async Task Joined_text_is_not_cut()
    {
        var (longText, end) = (new string('z', 3990), "end");

        await SameSqlRowAsync(r => r.Big + "x");
        await SameSqlRowAsync(r => (r.Big + "x").Length);
        await SameSqlRowAsync(r => r.Big + r.Big + "." + r.Big);
        await SameSqlRowAsync(r => "a" + r.Pad + r.Big);
        await SameSqlRowAsync(r => r.Pad + longText + end);
        await SameSqlRowAsync(r => r.AnsiBig + end);
        await SameSqlRowAsync(r => r.AnsiBig + r.Big);
        await SameSqlRowAsync(r => (r.Id == 1 ? r.Big : "b") + end);
        await SameSqlRowAsync(r => (r.Big + "x").Replace("x", "yy") + r.Pad.ToUpper());
    }

    [Fact]
    public async Task Substring_keeps_trailing_blanks()
    {
        await SameSqlRowAsync(r => new { A = r.Pad.Substring(1), B = r.Big.Substring(1), C = r.Pad.Substring(r.Id) });
    }
}

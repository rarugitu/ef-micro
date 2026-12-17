namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// Q-10: a filtered Include (or a collection projection) whose predicate uses a reference navigation.
public abstract partial class QshapeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q10_Filtered_Include_with_a_navigation_in_the_predicate(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsCustomers.Include(c => c.Orders.Where(o => o.Shipper!.Name == "DHL")), split).ToListAsync(Ct);

        var expected = Customers.Select(c => new { c.Id, Orders = c.Orders.Where(o => o.Shipper != null && o.Shipper.Name == "DHL").Select(o => o.Id).ToList() });
        AssertSameRows(expected, actual.Select(c => new { c.Id, Orders = c.Orders.Select(o => o.Id).ToList() }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q10_Filtered_Include_with_a_navigation_then_including_it(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(
            db.QsCustomers.Include(c => c.Orders.Where(o => o.Shipper!.Name != "UPS").OrderBy(o => o.Shipper!.Name)).ThenInclude(o => o.Shipper),
            split).ToListAsync(Ct);

        var expected = Customers.Select(c => new
        {
            c.Id,
            Orders = c.Orders.Where(o => o.Shipper == null || o.Shipper.Name != "UPS").Select(o => o.Id + ":" + (o.Shipper == null ? "-" : o.Shipper.Name)).ToList(),
        });
        AssertSameRows(expected, actual.Select(c => new { c.Id, Orders = c.Orders.Select(o => o.Id + ":" + (o.Shipper?.Name ?? "-")).ToList() }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q10_Collection_projection_with_a_navigation_in_the_predicate(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsCustomers.Select(c => new
        {
            c.Id,
            Ids = c.Orders.Where(o => o.Shipper!.Name == "DHL" || o.Shipper!.Name == "UPS").Select(o => new { o.Id, o.Shipper!.Name }).ToList(),
        }), split).ToListAsync(Ct);

        var expected = Customers.Select(c => new
        {
            c.Id,
            Ids = c.Orders.Where(o => o.Shipper != null && (o.Shipper.Name == "DHL" || o.Shipper.Name == "UPS")).Select(o => new { o.Id, o.Shipper!.Name }).ToList(),
        });
        AssertSameRows(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q10_Collection_projection_with_a_navigation_only_in_the_selector(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsCustomers.Select(c => new { c.Id, Names = c.Orders.Select(o => (string?)o.Shipper!.Name).ToList() }), split).ToListAsync(Ct);

        var expected = Customers.Select(c => new { c.Id, Names = c.Orders.Select(o => o.Shipper == null ? null : o.Shipper.Name).ToList() });
        AssertSameRows(expected, actual);
    }
}

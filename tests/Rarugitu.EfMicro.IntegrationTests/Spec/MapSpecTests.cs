using Rarugitu.EfMicro.IntegrationTests.Spec.Domain;
using Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.IntegrationTests.Spec;

/// <summary>MAP: model and mapping (conventions, attributes, Fluent API, shapes, keys, keyless types, types, validation).</summary>
public abstract class MapSpecTests(SpecFixture fixture) : SpecTestBase(fixture)
{
    // ------------------------------------------------------------------ MAP-1

    [Fact]
    [Trait("Requirement", "MAP-1")]
    public async Task Table_names_come_from_the_set_property_or_the_type_name()
    {
        await using var db = Fixture.Shop();

        Assert.Equal("Carriers", db.Model.GetEntityType(typeof(Shipper)).TableName);
        Assert.Equal("Category", db.Model.GetEntityType(typeof(Category)).TableName);
        Assert.Equal(3, await db.Carriers.CountAsync(Ct));
        Assert.Equal(3, await db.Set<Category>().CountAsync(Ct));
        Assert.Equal("Home", (await db.Set<Category>().SingleAsync(c => c.Id == 2, Ct)).Name);
    }

    [Fact]
    [Trait("Requirement", "MAP-1")]
    public async Task Keys_and_foreign_keys_by_convention()
    {
        await using var db = Fixture.Shop();
        var tag = db.Model.GetEntityType(typeof(Tag));
        var order = db.Model.GetEntityType(typeof(Order));

        Assert.Equal([nameof(Tag.TagId)], tag.PrimaryKey!.Properties.Select(p => p.Name));
        Assert.Equal([nameof(Order.Id)], order.PrimaryKey!.Properties.Select(p => p.Name));
        Assert.Equal(nameof(Order.CustomerId), Assert.Single(order.FindNavigation(nameof(Order.Customer))!.ForeignKey.Properties).Name);
        Assert.Equal(nameof(Order.ShipperId), Assert.Single(order.FindNavigation(nameof(Order.Shipper))!.ForeignKey.Properties).Name);
        Assert.Equal("light", (await db.Tags.FindAsync([3], Ct))?.Name);
    }

    [Fact]
    [Trait("Requirement", "MAP-1")]
    public async Task Column_names_equal_property_names_and_complex_columns_use_the_path()
    {
        await using var db = Fixture.Shop();
        var customer = db.Model.GetEntityType(typeof(Customer));

        Assert.Equal("Email", customer.FindProperty(nameof(Customer.Email))!.ColumnName);
        var city = customer.FindComplexProperty(nameof(Customer.Address))!.ComplexType.FindProperty(nameof(Address.City))!;
        Assert.Equal("Address_City", city.ColumnName);
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------ MAP-2

    [Fact]
    [Trait("Requirement", "MAP-2")]
    public async Task Table_Key_Column_NotMapped_and_DatabaseGenerated_attributes()
    {
        await using var db = Fixture.Mapping();
        var number = Random.Shared.Next(1_000, 1_000_000_000);

        var sprocket = await db.Widgets.SingleAsync(w => w.Number == 100, Ct);
        await db.Widgets.InsertAsync(new LegacyWidget { Number = number, Label = "Gear", Code = "GR", Scratch = "not stored" }, Ct);
        var gear = await db.Widgets.SingleAsync(w => w.Number == number, Ct);
        var type = db.Model.GetEntityType(typeof(LegacyWidget));

        Assert.Equal(("Sprocket", "SPR", "100:Sprocket"), (sprocket.Label, sprocket.Code, sprocket.Display));
        Assert.Equal(("Gear", (string?)null), (gear.Label, gear.Scratch));
        Assert.Equal("legacy_widgets", type.TableName);
        Assert.Equal("widget_no", type.FindProperty(nameof(LegacyWidget.Number))!.ColumnName);
        Assert.Null(type.FindProperty(nameof(LegacyWidget.Scratch)));
        Assert.Null(type.FindProperty(nameof(LegacyWidget.Display)));
        Assert.Equal(20, type.FindProperty(nameof(LegacyWidget.Code))!.MaxLength);
        Assert.False(type.FindProperty(nameof(LegacyWidget.Label))!.IsNullable);
    }

    [Fact]
    [Trait("Requirement", "MAP-2")]
    public async Task Precision_and_MaxLength_attributes_reach_the_model()
    {
        await using var db = Fixture.Shop();
        var typeRow = db.Model.GetEntityType(typeof(TypeRow));
        var customer = db.Model.GetEntityType(typeof(Customer));

        Assert.Equal((18, 4), (typeRow.FindProperty(nameof(TypeRow.Dec))!.Precision, typeRow.FindProperty(nameof(TypeRow.Dec))!.Scale));
        Assert.Equal(100, customer.FindProperty(nameof(Customer.Name))!.MaxLength);
        await Task.CompletedTask;
    }

    [Fact]
    [Trait("Requirement", "MAP-2")]
    [Trait("Requirement", "CON-1")]
    public async Task Timestamp_attribute_configures_the_row_version()
    {
        if (Fixture.IsSqlServer)
        {
            await using var first = new SqlStampDb(Fixture.Options<SqlStampDb>());
            await using var second = new SqlStampDb(Fixture.Options<SqlStampDb>());
            var note = new StampedNote { Text = Unique("stamp") };
            await first.Notes.InsertAsync(note, Ct);
            var copy = await second.Notes.SingleAsync(n => n.Id == note.Id, Ct);

            Assert.Equal(8, note.RowVersion?.Length);
            note.Text = "first";
            await first.Notes.UpdateAsync(note, Ct);
            copy.Text = "second";
            await Assert.ThrowsAsync<MicroConcurrencyException>(() => second.Notes.UpdateAsync(copy, Ct));
        }
        else
        {
            await using var first = new PgStampDb(Fixture.Options<PgStampDb>());
            await using var second = new PgStampDb(Fixture.Options<PgStampDb>());
            var note = new XminNote { Text = Unique("stamp") };
            await first.Notes.InsertAsync(note, Ct);
            var copy = await second.Notes.SingleAsync(n => n.Id == note.Id, Ct);

            Assert.NotEqual(0u, note.Version);
            Assert.True(first.Model.GetEntityType(typeof(XminNote)).FindProperty(nameof(XminNote.Version))!.IsRowVersion);
            note.Text = "first";
            await first.Notes.UpdateAsync(note, Ct);
            copy.Text = "second";
            await Assert.ThrowsAsync<MicroConcurrencyException>(() => second.Notes.UpdateAsync(copy, Ct));
        }
    }

    // ------------------------------------------------------------------ MAP-3

    [Fact]
    [Trait("Requirement", "MAP-3")]
    public async Task Configuration_classes_are_discovered_without_being_applied_by_hand()
    {
        await using var db = Fixture.Mapping();

        var planets = await db.Planets.OrderBy(p => p.Id).ToListAsync(Ct);

        Assert.Equal("celestial_bodies", db.Model.GetEntityType(typeof(Planet)).TableName);
        AssertSeq(["Mercury", "Venus"], planets.Select(p => p.Name));
    }

    [Fact]
    [Trait("Requirement", "MAP-3")]
    public async Task ApplyConfiguration_with_ToTable_HasKey_and_HasColumnName()
    {
        await using var db = Fixture.Mapping();

        var invoice = await db.Invoices.FindAsync(["INV-1"], Ct);

        Assert.NotNull(invoice);
        Assert.Equal((1999L, new DateOnly(2026, 1, 1)), (invoice.AmountCents, invoice.IssuedOn));
        Assert.Equal("amount_cents", db.Model.GetEntityType(typeof(Invoice)).FindProperty(nameof(Invoice.AmountCents))!.ColumnName);
    }

    [Fact]
    [Trait("Requirement", "MAP-3")]
    public async Task Fluent_Ignore_HasConversion_IsRowVersion_and_HasTrigger_reach_the_model()
    {
        await using var db = Fixture.Write();
        var gadget = db.Model.GetEntityType(typeof(Gadget));
        var ignored = db.IsSqlServer ? nameof(Gadget.Xmin) : nameof(Gadget.RowVersion);
        var token = db.IsSqlServer ? nameof(Gadget.RowVersion) : nameof(Gadget.Xmin);

        Assert.Null(gadget.FindProperty(ignored));
        Assert.True(gadget.FindProperty(token)!.IsRowVersion);
        Assert.Equal(ValueGenerated.OnAdd, gadget.FindProperty(nameof(Gadget.Status))!.ValueGenerated);
        Assert.Contains("TR_TriggeredRows_Audit", db.Model.GetEntityType(typeof(TriggeredRow)).Triggers);
        await using var shop = Fixture.Shop();
        Assert.NotNull(shop.Model.GetEntityType(typeof(Order)).FindProperty(nameof(Order.Status))!.ValueConverter);
    }

    // ------------------------------------------------------------------ MAP-4

    [Fact]
    [Trait("Requirement", "MAP-4")]
    public async Task Snake_case_naming_end_to_end()
    {
        await using var db = Fixture.Snake();

        var hello = await db.BlogPosts.Include(p => p.Comments).SingleAsync(p => p.BlogTitle == "Hello World", Ct);
        var bensComments = await db.BlogComments.Where(c => c.BlogPost!.AuthorName == "ben").ToListAsync(Ct);
        var post = new BlogPost { BlogTitle = Unique("snake"), AuthorName = "cid", ViewCount = 1, Meta = new PostMeta("new-post", 42), PublishedOn = new DateTime(2026, 3, 3, 0, 0, 0, DateTimeKind.Utc) };
        await db.BlogPosts.InsertAsync(post, Ct);
        var type = db.Model.GetEntityType(typeof(BlogPost));

        Assert.Equal(new PostMeta("hello-world", 120), hello.Meta);
        Assert.Null(hello.PublishedOn);
        AssertSeq(["First!", "Nice"], hello.Comments.Select(c => c.CommentText).Order(StringComparer.Ordinal));
        Assert.Equal("Meh", Assert.Single(bensComments).CommentText);
        Assert.True(post.Id > 2);
        Assert.Equal(42, (await db.BlogPosts.SingleAsync(p => p.Id == post.Id, Ct)).Meta.WordCount);
        Assert.Equal("blog_posts", type.TableName);
        Assert.Equal("blog_title", type.FindProperty(nameof(BlogPost.BlogTitle))!.ColumnName);
        Assert.Equal("meta_word_count", type.FindComplexProperty(nameof(BlogPost.Meta))!.ComplexType.FindProperty(nameof(PostMeta.WordCount))!.ColumnName);
    }

    [Fact]
    [Trait("Requirement", "MAP-4")]
    public async Task Lower_case_naming_end_to_end()
    {
        await using var db = Fixture.Lower();

        var things = await db.LowerThings.OrderBy(t => t.SortOrder).ToListAsync(Ct);
        var inserted = new LowerThing { DisplayName = Unique("lower"), SortOrder = 99 };
        await db.LowerThings.InsertAsync(inserted, Ct);

        AssertSeq(["Beta", "Alpha"], things.Take(2).Select(t => t.DisplayName));
        Assert.True(inserted.Id > 2);
        Assert.Equal("lowerthings", db.Model.GetEntityType(typeof(LowerThing)).TableName);
        Assert.Equal("displayname", db.Model.GetEntityType(typeof(LowerThing)).FindProperty(nameof(LowerThing.DisplayName))!.ColumnName);
    }

    [Fact]
    [Trait("Requirement", "MAP-4")]
    public async Task Naming_convention_is_per_context()
    {
        await using var snake = Fixture.Snake();
        await using var shop = Fixture.Shop();

        Assert.Equal(NamingConvention.SnakeCase, snake.Model.NamingConvention);
        Assert.Equal(NamingConvention.AsIs, shop.Model.NamingConvention);
        Assert.Equal("Customers", shop.Model.GetEntityType(typeof(Customer)).TableName);
        Assert.Equal(2, await snake.BlogPosts.CountAsync(p => p.Id <= 2, Ct));
    }

    // ------------------------------------------------------------------ MAP-5 / MAP-6

    [Fact]
    [Trait("Requirement", "MAP-5")]
    public async Task Positional_records_bind_through_their_constructor()
    {
        await using var db = Fixture.Mapping();

        var oslo = await db.Cities.SingleAsync(c => c.Name == "Oslo", Ct);

        Assert.Equal(new City(oslo.Id, "Oslo", 700000), oslo);
        Assert.True(oslo.Id > 0);
    }

    [Fact]
    [Trait("Requirement", "MAP-5")]
    [Trait("Requirement", "MAP-6")]
    public async Task Init_only_key_of_a_record_is_set_after_insert()
    {
        await using var db = Fixture.Mapping();
        var city = new City(0, Unique("city"), 1234);

        await db.Cities.InsertAsync(city, Ct);

        Assert.True(city.Id > 2);
        Assert.Equal(city, await db.Cities.SingleAsync(c => c.Id == city.Id, Ct));
    }

    [Fact]
    [Trait("Requirement", "MAP-5")]
    [Trait("Requirement", "MAP-6")]
    public async Task Parameterized_constructor_private_setters_init_and_required_members()
    {
        await using var db = Fixture.Mapping();
        var account = new Account("Ola", 10.00m) { Iban = "NO93" + Random.Shared.Next(), Nickname = null };

        await db.Accounts.InsertAsync(account, Ct);
        account.Deposit(5.25m);
        await db.Accounts.UpdateAsync(account, Ct);
        var loaded = await db.Accounts.SingleAsync(a => a.Id == account.Id, Ct);

        Assert.True(account.Id > 0);
        Assert.Equal(("Ola", 15.25m, account.Iban, (string?)null), (loaded.Owner, loaded.Balance, loaded.Iban, loaded.Nickname));
        Assert.Single(await db.Accounts.Where(a => a.Balance == 15.25m && a.Id == account.Id).ToListAsync(Ct));
    }

    // ------------------------------------------------------------------ MAP-7

    [Fact]
    [Trait("Requirement", "MAP-7")]
    public async Task Composite_primary_keys_from_the_PrimaryKey_attribute()
    {
        await using var db = Fixture.Shop();
        var key = db.Model.GetEntityType(typeof(ProductTag)).PrimaryKey!;

        var tag = await db.ProductTags.FindAsync([2, 2], Ct);
        var reversed = await db.ProductTags.FindAsync([1, 2], Ct);

        AssertSeq([nameof(ProductTag.ProductId), nameof(ProductTag.TagId)], key.Properties.Select(p => p.Name));
        Assert.Equal((2, 2), (tag?.ProductId, tag?.TagId));
        Assert.Null(reversed);
    }

    // ------------------------------------------------------------------ MAP-8

    [Fact]
    [Trait("Requirement", "MAP-8")]
    public async Task Keyless_types_on_views_and_tables_are_queryable()
    {
        await using var db = Fixture.Mapping();

        var sales = await db.ProductSales.ToDictionaryAsync(s => s.ProductName, s => s.UnitsSold, Ct);
        var audits = await db.TriggerAudits.Where(a => a.Action == "I" || a.Action == "U").CountAsync(Ct);

        Assert.Equal(new Dictionary<string, int> { ["Pen"] = 3, ["Notebook"] = 3, ["Lamp"] = 5, ["Mug"] = 2, ["Chair"] = 3 }, sales);
        Assert.True(audits >= 0);
        Assert.True(db.Model.GetEntityType(typeof(ProductSale)).IsKeyless);
        Assert.True(db.Model.GetEntityType(typeof(ProductSale)).IsView);
        Assert.True(db.Model.GetEntityType(typeof(TriggerAudit)).IsKeyless);
    }

    [Fact]
    [Trait("Requirement", "MAP-8")]
    public async Task Keyless_types_are_read_only()
    {
        await using var db = Fixture.Mapping();
        var row = new TriggerAudit { RowId = -42, Action = "X" };

        var insert = await ThrowsSpecAsync(() => db.TriggerAudits.InsertAsync(row, Ct));
        var update = await ThrowsSpecAsync(() => db.TriggerAudits.UpdateAsync(row, Ct));
        var delete = await ThrowsSpecAsync(() => db.TriggerAudits.DeleteAsync(row, Ct));
        await ThrowsSpecAsync(() => db.ProductSales.InsertRangeAsync([new ProductSale { ProductId = -1, ProductName = "x" }], Ct));
        await ThrowsSpecAsync(async () => await db.ProductSales.FindAsync([1], Ct));

        Assert.All([insert, update, delete], e => Assert.Contains("keyless", e.Message, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0L, await Fixture.CountAsync($"SELECT COUNT(*) FROM {Fixture.Q("TriggerAudits")} WHERE {Fixture.Q("RowId")} = -42", Ct));
    }

    // ------------------------------------------------------------------ MAP-9

    [Fact]
    [Trait("Requirement", "MAP-9")]
    public async Task Seeded_values_of_every_supported_type_are_read()
    {
        await using var db = Fixture.Shop();

        var rows = await db.TypeRows.Where(t => t.Id <= 3).OrderBy(t => t.Id).ToListAsync(Ct);

        var one = rows[0];
        Assert.Equal((1, 9_000_000_000L, (short)7, (byte)200, 1.5, 2.25f, 1234.5678m, true, 'A'), (one.Int, one.Long, one.Short, one.Byte, one.Double, one.Float, one.Dec, one.Bool, one.Char));
        Assert.Equal(Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), one.Guid);
        Assert.Equal(new byte[] { 1, 2, 3 }, one.Bytes);
        Assert.Equal(new DateTime(2026, 1, 15, 8, 30, 0), one.DateTime);
        Assert.Equal(new DateTimeOffset(2026, 1, 15, 8, 30, 0, TimeSpan.FromHours(2)), one.Dto);
        Assert.Equal((new DateOnly(2026, 1, 15), new TimeOnly(8, 30), TimeSpan.FromMinutes(90), Priority.Normal), (one.Date, one.Time, one.Span, one.Priority));
        Assert.Equal(((int?)10, (decimal?)0.5m, (DateOnly?)new DateOnly(2026, 12, 24), (bool?)false, (Priority?)Priority.High), (one.NInt, one.NDec, one.NDate, one.NBool, one.NPriority));
        Assert.Equal(one.Guid, one.NGuid);

        var two = rows[1];
        Assert.Equal((-5, -1L, (short)-7, (byte)0, -0.125, 'z', -0.0001m, false), (two.Int, two.Long, two.Short, two.Byte, two.Double, two.Char, two.Dec, two.Bool));
        Assert.Empty(two.Bytes);
        Assert.Equal((TimeSpan.Zero, Priority.Low), (two.Span, two.Priority));
        Assert.True(two.NInt is null && two.NDec is null && two.NDate is null && two.NGuid is null && two.NBool is null && two.NPriority is null);

        var three = rows[2];
        Assert.Equal((int.MaxValue, (byte)255, 99999999999999.9999m, '7', 1e10), (three.Int, three.Byte, three.Dec, three.Char, three.Double));
        Assert.Equal(new TimeSpan(3, 4, 5), three.Span);
        Assert.Equal(((int?)0, (decimal?)null, (Guid?)null, (bool?)true), (three.NInt, three.NDec, three.NGuid, three.NBool));
    }

    [Fact]
    [Trait("Requirement", "MAP-9")]
    public async Task Every_supported_type_round_trips_through_insert()
    {
        await using var db = Fixture.Write();
        var row = new TypeRow
        {
            Tag = Unique("types"),
            Int = int.MinValue,
            Long = long.MaxValue,
            Short = short.MinValue,
            Byte = byte.MaxValue,
            Double = Math.PI,
            Float = 1.25f,
            Dec = -12345678901234.5678m,
            Bool = true,
            Char = 'ż',
            Guid = Guid.NewGuid(),
            Bytes = [0, 255, 7, 0],
            DateTime = new DateTime(2026, 12, 16, 23, 59, 58, 123, DateTimeKind.Utc),
            // PostgreSQL timestamptz stores the instant only; a non-zero offset is exercised on SQL Server (datetimeoffset).
            Dto = new DateTimeOffset(2026, 12, 16, 10, 0, 0, Fixture.IsSqlServer ? TimeSpan.FromHours(-3) : TimeSpan.Zero),
            Date = DateOnly.MinValue.AddYears(1999),
            Time = new TimeOnly(23, 59, 59, 999),
            Span = new TimeSpan(0, 12, 34, 56, 789),
            Priority = Priority.High,
            NInt = null,
            NDec = 0.0001m,
            NDate = null,
            NGuid = Guid.Empty,
            NBool = null,
            NPriority = Priority.Low,
        };

        await db.TypeRows.InsertAsync(row, Ct);
        var loaded = await db.TypeRows.SingleAsync(t => t.Id == row.Id, Ct);

        Assert.Equal((row.Tag, row.Int, row.Long, row.Short, row.Byte, row.Double, row.Float, row.Dec, row.Bool, row.Char), (loaded.Tag, loaded.Int, loaded.Long, loaded.Short, loaded.Byte, loaded.Double, loaded.Float, loaded.Dec, loaded.Bool, loaded.Char));
        Assert.Equal((row.Guid, row.DateTime, row.Dto, row.Date, row.Time, row.Span, row.Priority), (loaded.Guid, loaded.DateTime, loaded.Dto, loaded.Date, loaded.Time, loaded.Span, loaded.Priority));
        Assert.Equal(row.Bytes, loaded.Bytes);
        Assert.Equal((row.NInt, row.NDec, row.NDate, row.NGuid, row.NBool, row.NPriority), (loaded.NInt, loaded.NDec, loaded.NDate, loaded.NGuid, loaded.NBool, loaded.NPriority));
    }

    [Fact]
    [Trait("Requirement", "MAP-9")]
    public async Task Decimal_precision_and_scale_are_preserved_exactly()
    {
        await using var db = Fixture.Write();
        decimal[] values = [0.0001m, 1234.5678m, -99999999999999.9999m, 0.1m + 0.2m];
        var rows = values.Select(v => new TypeRow { Tag = Unique("dec"), Dec = v, Bytes = [], DateTime = DateTime.UtcNow.Date, Dto = DateTimeOffset.UnixEpoch, Char = 'd' }).ToList();

        await db.TypeRows.InsertRangeAsync(rows, Ct);
        var tags = rows.Select(r => r.Tag).ToList();
        var loaded = await db.TypeRows.Where(t => tags.Contains(t.Tag)).ToListAsync(Ct);

        AssertSeq(values.Order().ToArray(), loaded.Select(l => l.Dec).Order());
        Assert.Equal(0.3m, loaded.Single(l => l.Dec == 0.3m).Dec);
    }

    // ------------------------------------------------------------------ MAP-11

    [Fact]
    [Trait("Requirement", "MAP-11")]
    [Trait("Requirement", "CTX-3")]
    public async Task Missing_key_is_reported_on_first_use_not_on_construction()
    {
        var db = new MissingKeyDb(Fixture.Options<MissingKeyDb>());
        await using var _ = db;

        var error = Assert.ThrowsAny<Exception>(() => db.Model);
        var again = await Assert.ThrowsAnyAsync<Exception>(() => db.Orphans.ToListAsync(Ct));

        Assert.IsNotType<NotImplementedException>(error);
        Assert.Contains(nameof(KeylessOrphan), error.Message);
        Assert.Contains("key", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(nameof(KeylessOrphan), again.Message);
    }

    [Fact]
    [Trait("Requirement", "MAP-11")]
    [Trait("Requirement", "REL-1")]
    public async Task Missing_foreign_key_property_is_reported()
    {
        await using var db = new MissingFkDb(Fixture.Options<MissingFkDb>());

        var error = Assert.ThrowsAny<Exception>(() => db.Model);

        Assert.IsNotType<NotImplementedException>(error);
        Assert.Contains(nameof(Hand), error.Message);
        Assert.Contains(nameof(Hand.Body), error.Message);
        Assert.Contains("foreign key", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Requirement", "MAP-11")]
    public async Task Unmapped_property_type_is_reported()
    {
        await using var db = new UnmappedTypeDb(Fixture.Options<UnmappedTypeDb>());

        var error = Assert.ThrowsAny<Exception>(() => db.Model);

        Assert.IsNotType<NotImplementedException>(error);
        Assert.Contains(nameof(UnmappableEntity), error.Message);
        Assert.Contains(nameof(UnmappableEntity.Payload), error.Message);
    }

    [Fact]
    [Trait("Requirement", "MAP-11")]
    public async Task All_model_errors_are_listed_together()
    {
        await using var db = new MultiErrorDb(Fixture.Options<MultiErrorDb>());

        var error = Assert.ThrowsAny<Exception>(() => db.Model);

        Assert.Contains(nameof(KeylessOrphan), error.Message);
        Assert.Contains(nameof(BusinessTokenEntity), error.Message);
    }
}

[Collection(PostgreSqlSpecCollection.Name)]
public sealed class PostgreSqlMapSpecTests(PostgreSqlSpecFixture fixture) : MapSpecTests(fixture);

[Collection(SqlServerSpecCollection.Name)]
public sealed class SqlServerMapSpecTests(SqlServerSpecFixture fixture) : MapSpecTests(fixture);

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Model;

/// <summary>Keys with a value converter: foreign keys store what the principal key stores, and Guid keys are generated.</summary>
public abstract class ConvertedKeyRoundTripTests(ModelFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_foreign_key_uses_the_conversion_of_its_principal_key()
    {
        await using var db = new MfConvertedKeyDb(fixture.Options<MfConvertedKeyDb>());
        await db.Kinds.InsertRangeAsync([new MfKind { Id = MfKindId.Red, Name = "red" }, new MfKind { Id = MfKindId.Blue, Name = "blue" }], Ct);
        var part = new MfKindPart { KindId = MfKindId.Blue };
        await db.Parts.InsertAsync(part, Ct);
        await db.Parts.InsertAsync(new MfKindPart(), Ct);

        Assert.Equal("Blue", await fixture.ScalarAsync($"SELECT {fixture.Q("KindId")} FROM {fixture.Q("mf_kind_parts")} WHERE {fixture.Q("Id")} = {part.Id}", Ct));

        var blue = MfKindId.Blue;
        var read = await db.Parts.Include(p => p.Kind).SingleAsync(p => p.KindId == blue, Ct);
        Assert.Equal((MfKindId.Blue, "blue"), (read.KindId, read.Kind!.Name));
        Assert.Equal(part.Id, Assert.Single((await db.Kinds.Include(k => k.Parts).SingleAsync(k => k.Id == MfKindId.Blue, Ct)).Parts).Id);
        Assert.Single(await db.Parts.Where(p => p.KindId == null).ToListAsync(Ct));
    }

    [Fact]
    public async Task A_converted_Guid_key_is_generated()
    {
        await using var db = new MfConvertedKeyDb(fixture.Options<MfConvertedKeyDb>());

        MfTextGuid[] texts = [new() { Name = "a" }, new() { Name = "b" }];
        MfByteGuid[] bytes = [new() { Name = "a" }, new() { Name = "b" }];
        for (var i = 0; i < 2; i++)
        {
            await db.TextGuids.InsertAsync(texts[i], Ct);
            await db.ByteGuids.InsertAsync(bytes[i], Ct);
        }

        Assert.Equal("b", (await db.TextGuids.SingleAsync(g => g.Id == texts[1].Id, Ct)).Name);
        Assert.Equal("b", (await db.ByteGuids.SingleAsync(g => g.Id == bytes[1].Id, Ct)).Name);
        Assert.DoesNotContain(Guid.Empty, texts.Select(t => t.Id).Concat(bytes.Select(b => b.Id)));
    }
}

[Collection(PostgreSqlModelCollection.Name)]
public sealed class PostgreSqlConvertedKeyRoundTripTests(PostgreSqlModelFixture fixture) : ConvertedKeyRoundTripTests(fixture);

[Collection(SqlServerModelCollection.Name)]
public sealed class SqlServerConvertedKeyRoundTripTests(SqlServerModelFixture fixture) : ConvertedKeyRoundTripTests(fixture);

public enum MfKindId
{
    Red,
    Blue,
}

public class MfKind
{
    public MfKindId Id { get; set; }

    public string Name { get; set; } = "";

    public List<MfKindPart> Parts { get; set; } = [];
}

public class MfKindPart
{
    public int Id { get; set; }

    public MfKindId? KindId { get; set; }

    public MfKind? Kind { get; set; }
}

public class MfTextGuid
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";
}

public class MfByteGuid
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";
}

public sealed class MfConvertedKeyDb(MicroContextOptions<MfConvertedKeyDb> options) : MicroContext(options)
{
    public MicroSet<MfKind> Kinds { get; set; } = null!;

    public MicroSet<MfKindPart> Parts { get; set; } = null!;

    public MicroSet<MfTextGuid> TextGuids { get; set; } = null!;

    public MicroSet<MfByteGuid> ByteGuids { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MfKind>().ToTable("mf_kinds").Property(k => k.Id).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        modelBuilder.Entity<MfKindPart>().ToTable("mf_kind_parts");
        modelBuilder.Entity<MfTextGuid>().ToTable("mf_text_guids").Property(g => g.Id).HasConversion<string>();
        modelBuilder.Entity<MfByteGuid>().ToTable("mf_byte_guids").Property(g => g.Id).HasConversion<byte[]>();
    }
}

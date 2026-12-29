namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

// Enums of several underlying types and stores, the numbers they are cast from and to, and nullable operands.

public enum QxState
{
    New = 0,
    Paid = 1,
    Shipped = 5,
}

public enum QxLevel : byte
{
    Low = 1,
    Mid = 2,
    High = 200,
}

public enum QxShift : short
{
    Down = -5,
    None = 0,
    Up = 300,
}

public enum QxBig : long
{
    One = 1,
    Huge = 4294967297,
}

[Flags]
public enum QxMarks : byte
{
    None = 0,
    A = 1,
    B = 2,
    C = 128,
}

public class QxCast
{
    public int Id { get; set; }

    public QxState State { get; set; }

    public QxState? OptState { get; set; }

    /// <summary>Stored as text (HasConversion&lt;string&gt;).</summary>
    public QxState TextState { get; set; }

    /// <summary>Stored as text (HasConversion&lt;string&gt;).</summary>
    public QxState? OptTextState { get; set; }

    /// <summary>Stored as a bigint (HasConversion&lt;long&gt;).</summary>
    public QxState LongState { get; set; }

    /// <summary>Stored through a converter written as a pair of casts.</summary>
    public QxState CastState { get; set; }

    public QxLevel Level { get; set; }

    public QxLevel? OptLevel { get; set; }

    public QxShift Shift { get; set; }

    public QxBig Big { get; set; }

    public QxMarks Marks { get; set; }

    /// <summary>The number of a <see cref="QxState"/>.</summary>
    public int Rank { get; set; }

    public int? OptRank { get; set; }

    /// <summary>The number of a <see cref="QxLevel"/>.</summary>
    public byte SmallRank { get; set; }

    /// <summary>Named like a member of <see cref="QxState"/>: an enum name in the SQL would be read as this column.</summary>
    public int Paid { get; set; }

    public int? M { get; set; }

    public bool? Flag { get; set; }

    /// <summary>Stored as 0/1 (HasConversion&lt;int&gt;).</summary>
    public bool? NumFlag { get; set; }

    public decimal? OptDec { get; set; }

    public Guid? OptGuid { get; set; }

    public string? Note { get; set; }

    public List<QxCastItem> Items { get; set; } = [];
}

public class QxCastItem
{
    public int Id { get; set; }

    public int CastId { get; set; }

    public QxLevel Level { get; set; }
}

public static class CastSeed
{
    public static readonly QxCast[] Rows =
    [
        new()
        {
            Id = 1, State = QxState.New, OptState = null, TextState = QxState.New, OptTextState = null, LongState = QxState.Shipped, CastState = QxState.New,
            Level = QxLevel.Low, OptLevel = QxLevel.High, Shift = QxShift.Down, Big = QxBig.One, Marks = QxMarks.A | QxMarks.C, Rank = 1, OptRank = null, SmallRank = 2, Paid = 7,
            M = null, Flag = null, NumFlag = true, OptDec = null, OptGuid = null, Note = "a",
        },
        new()
        {
            Id = 2, State = QxState.Paid, OptState = QxState.Paid, TextState = QxState.Paid, OptTextState = QxState.New, LongState = QxState.Paid, CastState = QxState.Paid,
            Level = QxLevel.Mid, OptLevel = null, Shift = QxShift.None, Big = QxBig.Huge, Marks = QxMarks.B, Rank = 5, OptRank = 1, SmallRank = 200, Paid = 5,
            M = 5, Flag = null, NumFlag = null, OptDec = 1.5m, OptGuid = QexprSeed.G1, Note = null,
        },
        new()
        {
            Id = 3, State = QxState.Shipped, OptState = QxState.New, TextState = QxState.Shipped, OptTextState = QxState.Shipped, LongState = QxState.New, CastState = QxState.Shipped,
            Level = QxLevel.High, OptLevel = QxLevel.Low, Shift = QxShift.Up, Big = QxBig.One, Marks = QxMarks.None, Rank = 3, OptRank = 5, SmallRank = 1, Paid = 0,
            M = 0, Flag = null, NumFlag = false, OptDec = null, OptGuid = QexprSeed.G2, Note = "",
        },
        new()
        {
            Id = 4, State = QxState.Paid, OptState = null, TextState = QxState.New, OptTextState = QxState.Paid, LongState = QxState.Paid, CastState = QxState.New,
            Level = QxLevel.Low, OptLevel = null, Shift = QxShift.Down, Big = QxBig.Huge, Marks = QxMarks.A | QxMarks.B, Rank = 0, OptRank = 0, SmallRank = 3, Paid = 1,
            M = null, Flag = true, NumFlag = null, OptDec = -2m, OptGuid = null, Note = "d1",
        },
        new()
        {
            // 3 has no name in QxState.
            Id = 5, State = (QxState)3, OptState = QxState.Shipped, TextState = QxState.Paid, OptTextState = null, LongState = (QxState)3, CastState = QxState.Paid,
            Level = QxLevel.Mid, OptLevel = QxLevel.Mid, Shift = QxShift.Up, Big = QxBig.One, Marks = QxMarks.C, Rank = 1, OptRank = null, SmallRank = 2, Paid = 1,
            M = null, Flag = false, NumFlag = true, OptDec = 0m, OptGuid = null, Note = "3",
        },
    ];

    public static readonly QxCastItem[] Items =
    [
        new() { Id = 1, CastId = 1, Level = QxLevel.High },
        new() { Id = 2, CastId = 1, Level = QxLevel.High },
        new() { Id = 3, CastId = 2, Level = QxLevel.Mid },
    ];

    static CastSeed()
    {
        foreach (var row in Rows)
        {
            row.Items = Items.Where(i => i.CastId == row.Id).ToList();
        }
    }
}

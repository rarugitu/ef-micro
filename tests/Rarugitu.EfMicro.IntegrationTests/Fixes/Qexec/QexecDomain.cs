using System.Collections.ObjectModel;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexec;

// Domain of the qexec fixes (Q-2, G-5, M-2, G-2): customers, orders and lines for client projections and value-type
// collections, and one parent/kid pair per collection navigation shape for Include fix-up.

public enum QxStatus
{
    New,
    Paid,
    Shipped,
}

public sealed class QxCustomer
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public int Tier { get; set; }

    public List<QxOrder> Orders { get; set; } = [];

    public List<QxNote> Notes { get; set; } = [];
}

public sealed class QxOrder
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public QxCustomer? Customer { get; set; }

    public int Qty { get; set; }

    public QxStatus Status { get; set; }

    public short Small { get; set; }

    public long? Big { get; set; }

    public DateOnly Day { get; set; }

    public List<QxLine> Lines { get; set; } = [];
}

public sealed class QxLine
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public QxOrder? Order { get; set; }

    public string Sku { get; set; } = "";

    public int Qty { get; set; }
}

public sealed class QxNote
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public QxCustomer? Customer { get; set; }

    public string Text { get; set; } = "";
}

/// <summary>A DTO whose constructor reads the list it is given (Q-2).</summary>
public sealed class QxCountingDto
{
    public QxCountingDto(int id, List<int> quantities)
    {
        Id = id;
        Count = quantities.Count;
        Total = quantities.Sum();
    }

    public int Id { get; }

    public int Count { get; }

    public int Total { get; }

    public override bool Equals(object? obj) => obj is QxCountingDto other && (other.Id, other.Count, other.Total) == (Id, Count, Total);

    public override int GetHashCode() => HashCode.Combine(Id, Count, Total);

    public override string ToString() => $"{Id}:{Count}:{Total}";
}

public sealed class QxShopDb(MicroContextOptions<QxShopDb> options) : MicroContext(options)
{
    public MicroSet<QxCustomer> QxCustomers { get; set; } = null!;

    public MicroSet<QxOrder> QxOrders { get; set; } = null!;

    public MicroSet<QxLine> QxLines { get; set; } = null!;

    public MicroSet<QxNote> QxNotes { get; set; } = null!;
}

// ------------------------------------------------------------------ M-2: one parent/kid pair per collection shape

/// <summary><c>IEnumerable&lt;T&gt;</c> initialised with <c>[]</c> (an empty array).</summary>
public sealed class QxEnumParent
{
    public int Id { get; set; }

    public IEnumerable<QxEnumKid> Kids { get; set; } = [];
}

public sealed class QxEnumKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxEnumParent? Parent { get; set; }
}

/// <summary><c>IReadOnlyList&lt;T&gt;</c> initialised with <c>[]</c>.</summary>
public sealed class QxRoListParent
{
    public int Id { get; set; }

    public IReadOnlyList<QxRoListKid> Kids { get; set; } = [];
}

public sealed class QxRoListKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxRoListParent? Parent { get; set; }
}

/// <summary><c>Collection&lt;T&gt;?</c> left null.</summary>
public sealed class QxCollParent
{
    public int Id { get; set; }

    public Collection<QxCollKid>? Kids { get; set; }
}

public sealed class QxCollKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxCollParent? Parent { get; set; }
}

/// <summary><c>ObservableCollection&lt;T&gt;?</c> left null.</summary>
public sealed class QxObsParent
{
    public int Id { get; set; }

    public ObservableCollection<QxObsKid>? Kids { get; set; }
}

public sealed class QxObsKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxObsParent? Parent { get; set; }
}

/// <summary>A read-only wrapper over a backing field (<c>_kids</c>), no setter.</summary>
public sealed class QxWrapParent
{
    private readonly List<QxWrapKid> _kids = [];

    public int Id { get; set; }

    public IReadOnlyCollection<QxWrapKid> Kids => _kids.AsReadOnly();
}

public sealed class QxWrapKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxWrapParent? Parent { get; set; }
}

/// <summary>An array initialised with <c>[]</c>.</summary>
public sealed class QxArrParent
{
    public int Id { get; set; }

    public QxArrKid[] Kids { get; set; } = [];
}

public sealed class QxArrKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxArrParent? Parent { get; set; }
}

/// <summary>A get-only auto-property (set through its compiler backing field) initialised with <c>[]</c>.</summary>
public sealed class QxGetOnlyParent
{
    public int Id { get; set; }

    public IEnumerable<QxGetOnlyKid> Kids { get; } = [];
}

public sealed class QxGetOnlyKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxGetOnlyParent? Parent { get; set; }
}

public sealed class QxShapesDb(MicroContextOptions<QxShapesDb> options) : MicroContext(options)
{
    public MicroSet<QxEnumParent> QxEnumParents { get; set; } = null!;

    public MicroSet<QxEnumKid> QxEnumKids { get; set; } = null!;

    public MicroSet<QxRoListParent> QxRoListParents { get; set; } = null!;

    public MicroSet<QxRoListKid> QxRoListKids { get; set; } = null!;

    public MicroSet<QxCollParent> QxCollParents { get; set; } = null!;

    public MicroSet<QxCollKid> QxCollKids { get; set; } = null!;

    public MicroSet<QxObsParent> QxObsParents { get; set; } = null!;

    public MicroSet<QxObsKid> QxObsKids { get; set; } = null!;

    public MicroSet<QxWrapParent> QxWrapParents { get; set; } = null!;

    public MicroSet<QxWrapKid> QxWrapKids { get; set; } = null!;

    public MicroSet<QxArrParent> QxArrParents { get; set; } = null!;

    public MicroSet<QxArrKid> QxArrKids { get; set; } = null!;

    public MicroSet<QxGetOnlyParent> QxGetOnlyParents { get; set; } = null!;

    public MicroSet<QxGetOnlyKid> QxGetOnlyKids { get; set; } = null!;
}

/// <summary>The seed rows, also used in memory for the LINQ to Objects expectations.</summary>
public static class QxSeed
{
    public static readonly QxCustomer[] Customers = Build();

    /// <summary>Parent ids and their kid ids for every M-2 shape (parent 3 has no kids).</summary>
    public static readonly (int Parent, int[] Kids)[] Shapes = [(1, [10, 11]), (2, [20]), (3, [])];

    public static readonly string[] ShapeNames = ["Enum", "RoList", "Coll", "Obs", "Wrap", "Arr", "GetOnly"];

    public static IEnumerable<QxOrder> Orders => Customers.SelectMany(c => c.Orders);

    public static IEnumerable<QxLine> Lines => Orders.SelectMany(o => o.Lines);

    public static IEnumerable<QxNote> Notes => Customers.SelectMany(c => c.Notes);

    private static QxCustomer[] Build()
    {
        var day = new DateOnly(2024, 1, 1);
        QxCustomer[] customers =
        [
            new() { Id = 1, Name = "Ada", Tier = 1 },
            new() { Id = 2, Name = "Bob", Tier = 2 },
            new() { Id = 3, Name = "Cy", Tier = 1 },
            new() { Id = 4, Name = "Dee", Tier = 3 },
        ];
        (int Id, int Customer, int Qty, QxStatus Status, short Small, long? Big, int Days)[] orders =
        [
            (100, 1, 3, QxStatus.Paid, 7, 70_000_000_000, 0),
            (101, 1, 5, QxStatus.New, -2, null, 3),
            (200, 2, 1, QxStatus.Shipped, 4, 5, 10),
            (300, 3, 2, QxStatus.New, 1, null, 1),
            (301, 3, 8, QxStatus.Paid, 9, 9, 2),
            (302, 3, 4, QxStatus.Shipped, 3, -1, 5),
        ];
        foreach (var o in orders)
        {
            var customer = customers.Single(c => c.Id == o.Customer);
            customer.Orders.Add(new QxOrder
            {
                Id = o.Id, CustomerId = o.Customer, Customer = customer, Qty = o.Qty, Status = o.Status, Small = o.Small, Big = o.Big, Day = day.AddDays(o.Days),
            });
        }

        (int Id, int Order, string Sku, int Qty)[] lines =
        [
            (1000, 100, "a", 1), (1001, 100, "b", 2), (1002, 101, "c", 3), (2000, 200, "d", 4), (3000, 301, "e", 5), (3001, 301, "f", 6), (3002, 302, "g", 7),
        ];
        foreach (var l in lines)
        {
            var order = customers.SelectMany(c => c.Orders).Single(o => o.Id == l.Order);
            order.Lines.Add(new QxLine { Id = l.Id, OrderId = l.Order, Order = order, Sku = l.Sku, Qty = l.Qty });
        }

        (int Id, int Customer, string Text)[] notes = [(1, 1, "n1"), (2, 1, "n2"), (3, 3, "n3")];
        foreach (var n in notes)
        {
            var customer = customers.Single(c => c.Id == n.Customer);
            customer.Notes.Add(new QxNote { Id = n.Id, CustomerId = n.Customer, Customer = customer, Text = n.Text });
        }

        return customers;
    }
}

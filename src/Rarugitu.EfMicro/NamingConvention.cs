namespace Rarugitu.EfMicro;

/// <summary>How table and column names are derived from CLR names when they are not configured explicitly (MAP-4).</summary>
public enum NamingConvention
{
    /// <summary>Names are used as they are (the default).</summary>
    AsIs,

    /// <summary><c>OrderLine.UnitPrice</c> becomes <c>order_line.unit_price</c>.</summary>
    SnakeCase,

    /// <summary><c>OrderLine.UnitPrice</c> becomes <c>orderline.unitprice</c>.</summary>
    LowerCase,
}

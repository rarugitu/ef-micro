namespace Rarugitu.EfMicro;

/// <summary>Functions for query filters (<c>HasQueryFilter</c>).</summary>
public static class MicroFilter
{
    /// <summary>
    /// Allows a query filter to use a value that it does not read through the context. The model, with its filters, is built
    /// once, by the first context instance: every later instance uses what that one captured. So only a value that really is
    /// the same for every context may be shared, such as a setting or a singleton service; never the current tenant or user
    /// (FLT-3). Building the model logs a warning that names the value.
    /// </summary>
    /// <example><code>builder.HasQueryFilter(o => o.Region == MicroFilter.Shared(settings.Region));</code></example>
    /// <param name="value">The value, read each time a query runs from the object that the first context captured.</param>
    public static T Shared<T>(T value) => value;
}

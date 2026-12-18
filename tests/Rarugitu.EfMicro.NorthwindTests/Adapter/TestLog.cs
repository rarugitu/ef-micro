using Microsoft.Extensions.Logging;

namespace Rarugitu.EfMicro.NorthwindTests;

/// <summary>Writes the executed SQL to the test's output, which xunit shows for failed tests.</summary>
internal sealed class TestLog : ILoggerFactory, ILogger
{
    private static readonly TestLog Instance = new();

    public static MicroContextOptions Options<TContext>(MicroContextOptionsBuilder<TContext> builder)
        where TContext : MicroContext
        => builder.UseLoggerFactory(Instance).EnableSensitiveDataLogging().Options;

    public ILogger CreateLogger(string categoryName) => this;

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
        => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        try
        {
            TestContext.Current.TestOutputHelper?.WriteLine(formatter(state, exception));
        }
        catch (InvalidOperationException)
        {
            // The test has ended.
        }
    }
}

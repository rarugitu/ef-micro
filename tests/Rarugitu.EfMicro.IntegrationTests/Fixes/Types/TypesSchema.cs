namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

/// <summary>The tables of the "types" fixes; batches are separated by <c>GO</c> lines.</summary>
public static class TypesSchema
{
    public const string PostgreSql = """
        CREATE TABLE "TypesJobs" (
            "Id" integer PRIMARY KEY,
            "Name" text NOT NULL,
            "Timeout" interval NOT NULL
        );
        INSERT INTO "TypesJobs" VALUES
            (1, 'thirty hours', INTERVAL '1 day 06:00:00'),
            (2, 'minus one hour', INTERVAL '-01:02:03'),
            (3, 'minus thirty hours', INTERVAL '-1 days -06:00:00'),
            (4, 'fraction', INTERVAL '00:00:01.5'),
            (5, 'ten days', INTERVAL '10 days 00:00:00.000001');
        """;

    public const string SqlServer = """
        CREATE TABLE [TypesJobs] (
            [Id] int PRIMARY KEY,
            [Name] nvarchar(max) NOT NULL,
            [Timeout] time NOT NULL
        );
        GO
        INSERT INTO [TypesJobs] VALUES
            (1, N'six hours', '06:00:00'),
            (4, N'fraction', '00:00:01.5'),
            (6, N'almost a day', '23:59:59.9999999');
        """;
}

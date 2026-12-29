namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary>The tables of the provider fixes; batches are separated by <c>GO</c> lines. Tests that change rows roll back.</summary>
public static class ProviderSchema
{
    public const string PostgreSql = """
        CREATE TABLE "PvRows" (
            "Id" integer PRIMARY KEY, "A" boolean NOT NULL, "B" boolean NOT NULL, "C" boolean NULL, "U" numeric(20,0) NOT NULL,
            "OptU" numeric(20,0) NULL, "N" integer NULL, "F" real NOT NULL, "OptF" real NULL, "Sh" smallint NOT NULL, "Sb" smallint NOT NULL,
            "L" bigint NOT NULL, "Dbl" double precision NOT NULL, "D4" numeric(18,4) NOT NULL, "D5" numeric(5,2) NOT NULL,
            "Num" text NOT NULL, "Code" character varying(5) NOT NULL, "Note" text NULL, "At" timestamp with time zone NOT NULL, "Day" date NOT NULL
        );
        INSERT INTO "PvRows" VALUES
            (1, true, false, NULL, 7, 7, NULL, 0.1, 0.1, -3, -5, 0, 7.5, 1.2345, 999.99, '1.2345', 'abcde', 'hello', '2024-03-10T06:30:00Z', '2024-03-10'),
            (2, false, false, true, 18446744073709551615, NULL, 2, 3.4e10, NULL, 300, 7, 5, -2.25, 99999.9999, 1.27, '99.123456', 'k3', NULL, '2024-11-03T23:59:59Z', '2024-11-03'),
            (3, true, true, false, 8, 1, 3, 1e-30, -2.5, 0, 0, -1, 0, 0, -999.99, '-0.0001', 'xy', 'll', '2024-01-31T00:00:00Z', '2024-01-31');
        CREATE TABLE "PvPgTimes" (
            "Id" integer PRIMARY KEY, "Ts" timestamp NOT NULL, "Day" date NOT NULL, "Day2" date NOT NULL, "Tz" timestamptz NOT NULL,
            "Tz2" timestamptz NOT NULL, "Off" timestamptz NOT NULL, "Span" interval NOT NULL
        );
        INSERT INTO "PvPgTimes" VALUES
            (1, '2024-01-31 23:30:00', '2024-03-05', '2024-03-01', '2023-03-01T02:00:00Z', '2023-01-15T00:00:00Z', '2023-03-01T02:00:00Z', '1 day 02:00:00'),
            (2, '2024-03-10 02:30:00', '2024-03-31', '2024-03-30', '2024-03-10T04:30:00Z', '2024-03-31T00:30:00Z', '2024-03-31T00:30:00Z', '3 days'),
            (3, '2024-10-27 00:15:00', '2024-10-27', '2024-11-04', '2024-11-03T04:30:00Z', '2024-10-26T23:30:00Z', '2024-11-03T04:30:00Z', '-1 days -01:00:00'),
            (4, '2024-02-29 12:00:00', '2024-02-29', '2024-02-29', '2024-02-29T00:00:00Z', '2024-02-29T23:59:59Z', '2024-02-29T00:00:00Z', '00:00:01.5');
        """;

    public const string SqlServer = """
        CREATE TABLE [PvRows] (
            [Id] int PRIMARY KEY, [A] bit NOT NULL, [B] bit NOT NULL, [C] bit NULL, [U] decimal(20,0) NOT NULL,
            [OptU] decimal(20,0) NULL, [N] int NULL, [F] real NOT NULL, [OptF] real NULL, [Sh] smallint NOT NULL, [Sb] smallint NOT NULL,
            [L] bigint NOT NULL, [Dbl] float NOT NULL, [D4] decimal(18,4) NOT NULL, [D5] decimal(5,2) NOT NULL,
            [Num] nvarchar(max) NOT NULL, [Code] nvarchar(5) NOT NULL, [Note] nvarchar(max) NULL, [At] datetime2 NOT NULL, [Day] date NOT NULL
        );
        GO
        INSERT INTO [PvRows] VALUES
            (1, 1, 0, NULL, 7, 7, NULL, 0.1, 0.1, -3, -5, 0, 7.5, 1.2345, 999.99, N'1.2345', N'abcde', N'hello', '2024-03-10T06:30:00', '2024-03-10'),
            (2, 0, 0, 1, 18446744073709551615, NULL, 2, 3.4e10, NULL, 300, 7, 5, -2.25, 99999.9999, 1.27, N'99.123456', N'k3', NULL, '2024-11-03T23:59:59', '2024-11-03'),
            (3, 1, 1, 0, 8, 1, 3, 1e-30, -2.5, 0, 0, -1, 0, 0, -999.99, N'-0.0001', N'xy', N'll', '2024-01-31T00:00:00', '2024-01-31');
        GO
        CREATE TABLE [PvSqlRows] (
            [Id] int PRIMARY KEY, [Ch] char(6) NOT NULL, [NCh] nchar(6) NOT NULL, [Big] nvarchar(4000) NOT NULL, [AnsiBig] varchar(8000) NOT NULL,
            [Pad] nvarchar(20) NOT NULL, [Small] smalldatetime NOT NULL, [Legacy] datetime NOT NULL, [Whole] datetime2(0) NOT NULL, [Off] datetimeoffset NOT NULL
        );
        GO
        INSERT INTO [PvSqlRows] VALUES
            (1, 'abc', N'abc', REPLICATE(CAST(N'x' AS nvarchar(max)), 4000), REPLICATE(CAST('y' AS varchar(max)), 8000), N' x  ', '2024-03-10T23:30:00', '2024-03-10T23:59:59.127', '2024-03-10T23:59:59', '2024-03-10T23:30:00+02:00'),
            (2, 'abcdef', N'abcdef', N'b', 'c', N'yz', '2024-12-31T00:00:00', '2024-12-31T00:00:00', '2024-12-31T00:00:00', '2024-12-31T01:00:00+00:00');
        """;
}

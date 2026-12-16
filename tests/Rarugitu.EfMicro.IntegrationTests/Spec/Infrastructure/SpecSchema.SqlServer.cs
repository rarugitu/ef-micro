namespace Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;

/// <summary>
/// The spec-suite schema and seed data for SQL Server (T-SQL), equivalent to <see cref="PostgreSql"/>. Batches are
/// separated by lines containing only <c>GO</c>. The database is created by the fixture.
/// </summary>
internal static partial class SpecSchema
{
    public const string SqlServer = """
-- ============================================================ shop (ShopDb, read-only seeded data)
CREATE TABLE [Customers] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Name] nvarchar(100) NOT NULL,
    [Email] nvarchar(max) NULL,
    [Rating] int NULL,
    [Tier] int NOT NULL,
    [Perks] int NOT NULL,
    [Address_Street] nvarchar(max) NOT NULL,
    [Address_City] nvarchar(max) NOT NULL,
    [Address_Country] nvarchar(max) NOT NULL,
    [SignedUpAt] datetimeoffset NOT NULL
);

CREATE TABLE [Carriers] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Name] nvarchar(max) NOT NULL
);

CREATE TABLE [Orders] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [CustomerId] int NOT NULL REFERENCES [Customers] ([Id]),
    [Status] nvarchar(20) NOT NULL,
    [Total] decimal(18,2) NOT NULL,
    [PlacedOn] date NOT NULL,
    [Note] nvarchar(max) NULL,
    [ShipperId] int NULL REFERENCES [Carriers] ([Id])
);

CREATE TABLE [Category] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Name] nvarchar(max) NOT NULL
);

CREATE TABLE [Products] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Sku] nvarchar(20) NOT NULL,
    [Name] nvarchar(max) NOT NULL,
    [Price] decimal(18,2) NOT NULL,
    [CategoryId] int NULL REFERENCES [Category] ([Id])
);

CREATE TABLE [OrderLines] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [OrderId] int NOT NULL REFERENCES [Orders] ([Id]),
    [ProductId] int NOT NULL REFERENCES [Products] ([Id]),
    [Quantity] int NOT NULL,
    [UnitPrice] decimal(18,2) NOT NULL
);

CREATE TABLE [Tags] (
    [TagId] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Name] nvarchar(max) NOT NULL
);

CREATE TABLE [ProductTags] (
    [ProductId] int NOT NULL REFERENCES [Products] ([Id]),
    [TagId] int NOT NULL REFERENCES [Tags] ([TagId]),
    PRIMARY KEY ([ProductId], [TagId])
);

CREATE TABLE [CustomerProfiles] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [CustomerId] int NOT NULL UNIQUE REFERENCES [Customers] ([Id]),
    [Bio] nvarchar(max) NOT NULL
);

CREATE TABLE [NullPairs] (
    [Id] int NOT NULL PRIMARY KEY,
    [A] int NULL,
    [B] int NULL,
    [S] nvarchar(max) NULL,
    [T] nvarchar(max) NULL,
    [F] bit NULL
);

CREATE TABLE [TextRows] (
    [Id] int NOT NULL PRIMARY KEY,
    [Value] nvarchar(200) COLLATE Latin1_General_100_CS_AS NULL
);

CREATE TABLE [TypeRows] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Tag] nvarchar(max) NOT NULL,
    [Int] int NOT NULL,
    [Long] bigint NOT NULL,
    [Short] smallint NOT NULL,
    [Byte] tinyint NOT NULL,
    [Double] float NOT NULL,
    [Float] real NOT NULL,
    [Dec] decimal(18,4) NOT NULL,
    [Bool] bit NOT NULL,
    [Char] nchar(1) NOT NULL,
    [Guid] uniqueidentifier NOT NULL,
    [Bytes] varbinary(max) NOT NULL,
    [DateTime] datetime2 NOT NULL,
    [Dto] datetimeoffset NOT NULL,
    [Date] date NOT NULL,
    [Time] time NOT NULL,
    [Span] time NOT NULL,
    [Priority] int NOT NULL,
    [NInt] int NULL,
    [NDec] decimal(18,4) NULL,
    [NDate] date NULL,
    [NGuid] uniqueidentifier NULL,
    [NBool] bit NULL,
    [NPriority] int NULL
);

CREATE TABLE [Employees] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Name] nvarchar(max) NOT NULL,
    [ManagerId] int NULL REFERENCES [Employees] ([Id])
);

CREATE TABLE [Airports] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Code] nvarchar(3) NOT NULL
);

CREATE TABLE [Flights] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Number] nvarchar(max) NOT NULL,
    [OriginId] int NOT NULL REFERENCES [Airports] ([Id]),
    [DestinationId] int NOT NULL REFERENCES [Airports] ([Id])
);
GO
CREATE VIEW [ProductSales] AS
SELECT p.[Id] AS [ProductId], p.[Name] AS [ProductName], CAST(COALESCE(SUM(l.[Quantity]), 0) AS int) AS [UnitsSold]
FROM [Products] AS p
LEFT JOIN [OrderLines] AS l ON l.[ProductId] = p.[Id]
GROUP BY p.[Id], p.[Name];
GO
INSERT INTO [Customers] ([Name], [Email], [Rating], [Tier], [Perks], [Address_Street], [Address_City], [Address_Country], [SignedUpAt]) VALUES
    (N'Alice', N'alice@example.com', 5, 2, 3, N'1 Main St', N'Oslo', N'NO', '2025-01-01T10:00:00+00:00'),
    (N'Bob', NULL, NULL, 1, 0, N'2 High St', N'Bergen', N'NO', '2025-06-15T12:30:00+02:00'),
    (N'Carol', N'carol@example.com', 3, 2, 5, N'3 Rynek', N'Kraków', N'PL', '2026-02-01T08:00:00+01:00'),
    (N'Dave', NULL, 3, 0, 2, N'4 Long Rd', N'Gdańsk', N'PL', '2026-03-01T00:00:00+00:00'),
    (N'Eve', N'eve@example.com', NULL, 0, 0, N'5 Elm St', N'Oslo', N'NO', '2026-07-04T18:45:00-04:00');

INSERT INTO [Carriers] ([Name]) VALUES (N'FastShip'), (N'SlowBoat'), (N'Unused');

INSERT INTO [Orders] ([CustomerId], [Status], [Total], [PlacedOn], [Note], [ShipperId]) VALUES
    (1, N'Paid', 30.00, '2026-01-10', N'gift', 1),
    (1, N'Shipped', 120.00, '2026-02-11', NULL, 2),
    (1, N'Pending', 15.50, '2026-03-12', NULL, NULL),
    (2, N'Paid', 200.00, '2026-03-15', N'rush', 1),
    (3, N'Cancelled', 99.99, '2026-04-01', NULL, NULL),
    (3, N'Paid', 250.00, '2026-05-20', N'fragile', 2),
    (5, N'Pending', 45.25, '2026-06-30', NULL, NULL);

INSERT INTO [Category] ([Name]) VALUES (N'Office'), (N'Home'), (N'Empty');

INSERT INTO [Products] ([Sku], [Name], [Price], [CategoryId]) VALUES
    (N'SKU-1', N'Pen', 1.50, 1),
    (N'SKU-2', N'Notebook', 4.00, 1),
    (N'SKU-3', N'Lamp', 35.00, 2),
    (N'SKU-4', N'Mug', 7.25, NULL),
    (N'SKU-5', N'Chair', 120.00, 2);

INSERT INTO [OrderLines] ([OrderId], [ProductId], [Quantity], [UnitPrice]) VALUES
    (1, 1, 2, 1.50),
    (1, 2, 3, 4.00),
    (2, 5, 1, 120.00),
    (4, 3, 4, 35.00),
    (4, 4, 2, 7.25),
    (5, 1, 1, 1.50),
    (6, 5, 2, 120.00),
    (6, 3, 1, 10.00);

INSERT INTO [Tags] ([Name]) VALUES (N'writing'), (N'paper'), (N'light'), (N'unused');
INSERT INTO [ProductTags] ([ProductId], [TagId]) VALUES (1, 1), (2, 1), (2, 2), (3, 3);

INSERT INTO [CustomerProfiles] ([CustomerId], [Bio]) VALUES (1, N'Loves pens'), (3, N'Lamp collector');

INSERT INTO [NullPairs] ([Id], [A], [B], [S], [T], [F]) VALUES
    (1, 1, 1, N'x', N'x', 1),
    (2, 1, 2, N'x', N'y', 0),
    (3, 1, NULL, N'x', NULL, NULL),
    (4, NULL, 1, NULL, N'x', 1),
    (5, NULL, NULL, NULL, NULL, NULL);

INSERT INTO [TextRows] ([Id], [Value]) VALUES
    (1, N'abc'), (2, N'ABC'), (3, N'a%c'), (4, N'a_c'), (5, N'a[c]'), (6, N'O''Brien'), (7, N'zażółć gęślą jaźń'),
    (8, N''), (9, NULL), (10, N'  padded  '), (11, N'abcabc'), (12, N'日本語'), (13, N'   ');

INSERT INTO [TypeRows] ([Tag], [Int], [Long], [Short], [Byte], [Double], [Float], [Dec], [Bool], [Char], [Guid], [Bytes], [DateTime], [Dto], [Date], [Time], [Span], [Priority], [NInt], [NDec], [NDate], [NGuid], [NBool], [NPriority]) VALUES
    (N'seed-1', 1, 9000000000, 7, 200, 1.5, 2.25, 1234.5678, 1, N'A', '0f8fad5b-d9cb-469f-a165-70867728950e', 0x010203, '2026-01-15T08:30:00', '2026-01-15T08:30:00+02:00', '2026-01-15', '08:30:00', '01:30:00', 1, 10, 0.5, '2026-12-24', '0f8fad5b-d9cb-469f-a165-70867728950e', 0, 2),
    (N'seed-2', -5, -1, -7, 0, -0.125, 0, -0.0001, 0, N'z', '7c9e6679-7425-40de-944b-e07fc1f90ae7', 0x, '2025-12-31T23:59:59', '2025-12-31T23:59:59-05:00', '2025-12-31', '23:59:59', '00:00:00', 0, NULL, NULL, NULL, NULL, NULL, NULL),
    (N'seed-3', 2147483647, 0, 0, 255, 10000000000, -1.5, 99999999999999.9999, 1, N'7', 'ffffffff-ffff-ffff-ffff-ffffffffffff', 0xFF, '2026-06-30T12:00:00', '2026-06-30T12:00:00+00:00', '2026-06-30', '12:00:00', '03:04:05', 2, 0, NULL, '2026-01-01', NULL, 1, NULL);

INSERT INTO [Employees] ([Name], [ManagerId]) VALUES (N'Boss', NULL);
INSERT INTO [Employees] ([Name], [ManagerId]) VALUES (N'Mid', 1);
INSERT INTO [Employees] ([Name], [ManagerId]) VALUES (N'Low1', 2), (N'Low2', 2), (N'Solo', NULL);

INSERT INTO [Airports] ([Code]) VALUES (N'WAW'), (N'OSL'), (N'KRK');
INSERT INTO [Flights] ([Number], [OriginId], [DestinationId]) VALUES (N'LO481', 1, 2), (N'LO482', 2, 1), (N'LO3901', 1, 3);
GO
-- ============================================================ writes (WriteDb)
CREATE TABLE [Gadgets] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Name] nvarchar(max) NOT NULL,
    [Batch] nvarchar(64) NOT NULL,
    [Price] decimal(18,2) NOT NULL,
    [Quantity] int NOT NULL,
    [Status] nvarchar(20) NOT NULL CONSTRAINT [DF_Gadgets_Status] DEFAULT N'new',
    [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_Gadgets_CreatedAt] DEFAULT SYSUTCDATETIME(),
    [TotalValue] AS (CAST([Price] * [Quantity] AS decimal(18,2))) PERSISTED,
    [Notes] nvarchar(max) NULL,
    [RowVersion] rowversion NOT NULL
);

CREATE TABLE [GuidThings] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [Name] nvarchar(max) NOT NULL
);

CREATE TABLE [VersionedDocs] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Title] nvarchar(max) NOT NULL,
    [Version] int NOT NULL CONSTRAINT [DF_VersionedDocs_Version] DEFAULT 0
);

CREATE TABLE [BulkRows] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Batch] nvarchar(64) NOT NULL,
    [Seq] int NOT NULL,
    [Payload] nvarchar(max) NULL,
    CONSTRAINT [UQ_BulkRows_Batch_Seq] UNIQUE ([Batch], [Seq])
);

CREATE TABLE [PlainRows] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Name] nvarchar(max) NOT NULL,
    [Notes] nvarchar(max) NULL,
    [Counter] int NOT NULL
);

CREATE TABLE [Parents] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Name] nvarchar(max) NOT NULL
);

CREATE TABLE [Children] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [ParentId] int NOT NULL REFERENCES [Parents] ([Id]) ON DELETE CASCADE,
    [Name] nvarchar(max) NOT NULL
);

CREATE TABLE [Enrollments] (
    [StudentId] int NOT NULL,
    [CourseId] nvarchar(20) NOT NULL,
    [Grade] int NOT NULL,
    PRIMARY KEY ([StudentId], [CourseId])
);

CREATE TABLE [TriggeredRows] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Name] nvarchar(max) NOT NULL,
    [Score] int NOT NULL
);

CREATE TABLE [TriggerAudits] (
    [RowId] int NOT NULL,
    [Action] nvarchar(1) NOT NULL
);
GO
CREATE TRIGGER [TR_TriggeredRows_Audit] ON [TriggeredRows] AFTER INSERT, UPDATE AS
BEGIN
    SET NOCOUNT ON;
    INSERT INTO [TriggerAudits] ([RowId], [Action])
    SELECT i.[Id], CASE WHEN EXISTS (SELECT 1 FROM deleted) THEN N'U' ELSE N'I' END
    FROM inserted AS i;
END;
GO
-- ============================================================ filters (FilterDb)
CREATE TABLE [Folders] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Name] nvarchar(max) NOT NULL
);

CREATE TABLE [Docs] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [FolderId] int NOT NULL REFERENCES [Folders] ([Id]),
    [Title] nvarchar(max) NOT NULL,
    [IsDeleted] bit NOT NULL,
    [TenantId] uniqueidentifier NOT NULL
);

CREATE TABLE [DocRefs] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [DocId] int NOT NULL REFERENCES [Docs] ([Id]),
    [Label] nvarchar(max) NOT NULL
);

CREATE TABLE [Memos] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Text] nvarchar(max) NOT NULL,
    [IsArchived] bit NOT NULL
);

INSERT INTO [Folders] ([Name]) VALUES (N'Inbox'), (N'Archive');
INSERT INTO [Docs] ([FolderId], [Title], [IsDeleted], [TenantId]) VALUES
    (1, N'A-live-1', 0, 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'),
    (1, N'A-live-2', 0, 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'),
    (1, N'A-deleted', 1, 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'),
    (2, N'A-live-3', 0, 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'),
    (1, N'B-live-1', 0, 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb'),
    (2, N'B-deleted', 1, 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb');
INSERT INTO [DocRefs] ([DocId], [Label]) VALUES (1, N'to-live'), (3, N'to-deleted'), (5, N'to-other-tenant');
INSERT INTO [Memos] ([Text], [IsArchived]) VALUES (N'current-1', 0), (N'archived', 1), (N'current-2', 0);
GO
-- ============================================================ value objects and converters (ValueDb)
CREATE TABLE [People] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Name] nvarchar(max) NOT NULL,
    [HomeAddress_Street] nvarchar(max) NOT NULL,
    [HomeAddress_City] nvarchar(max) NOT NULL,
    [HomeAddress_Country] nvarchar(max) NOT NULL,
    [HomeAddress_Location_Lat] float NOT NULL,
    [HomeAddress_Location_Lng] float NOT NULL,
    [Office_Building] nvarchar(max) NULL,
    [Office_Floor] int NULL,
    [Salary] decimal(18,2) NOT NULL,
    [Mood] nvarchar(20) NOT NULL,
    [ExternalRef] nvarchar(36) NOT NULL,
    [IsVip] int NOT NULL,
    [Email] nvarchar(max) NOT NULL,
    [LegacyKey] varbinary(16) NULL
);

CREATE TABLE [Pets] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [OwnerId] int NOT NULL REFERENCES [People] ([Id]),
    [Name] nvarchar(max) NOT NULL
);

INSERT INTO [People] ([Name], [HomeAddress_Street], [HomeAddress_City], [HomeAddress_Country], [HomeAddress_Location_Lat], [HomeAddress_Location_Lng], [Office_Building], [Office_Floor], [Salary], [Mood], [ExternalRef], [IsVip], [Email], [LegacyKey]) VALUES
    (N'Ann', N'1 Rynek', N'Kraków', N'PL', 50.06, 19.94, N'HQ', 3, 1000.00, N'Happy', N'3f2504e0-4f89-11d3-9a0c-0305e82c3301', 1, N'ann@example.com', NULL),
    (N'Ben', N'2 Gate', N'Oslo', N'NO', 59.91, 10.75, NULL, NULL, 2500.50, N'Sad', N'6ba7b810-9dad-11d1-80b4-00c04fd430c8', 0, N'ben@example.com', NULL),
    (N'Cid', N'3 Dock', N'Gdańsk', N'PL', 54.35, 18.65, N'Dock', 0, 1000.00, N'Neutral', N'6ba7b811-9dad-11d1-80b4-00c04fd430c8', 0, N'cid@example.com', NULL);

INSERT INTO [Pets] ([OwnerId], [Name]) VALUES (1, N'Rex'), (1, N'Tom'), (3, N'Kit');
GO
-- ============================================================ mapping (MappingDb, SnakeDb, LowerDb)
CREATE TABLE [Cities] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Name] nvarchar(max) NOT NULL,
    [Population] int NOT NULL
);

CREATE TABLE [Accounts] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Owner] nvarchar(max) NOT NULL,
    [Iban] nvarchar(max) NOT NULL,
    [Balance] decimal(18,2) NOT NULL,
    [Nickname] nvarchar(max) NULL
);

CREATE TABLE [legacy_widgets] (
    [widget_no] int NOT NULL PRIMARY KEY,
    [label] nvarchar(max) NOT NULL,
    [Code] nvarchar(20) NOT NULL
);

CREATE TABLE [celestial_bodies] (
    [body_id] int NOT NULL PRIMARY KEY,
    [body_name] nvarchar(max) NOT NULL
);

CREATE TABLE [invoice_headers] (
    [InvoiceNo] nvarchar(20) NOT NULL PRIMARY KEY,
    [amount_cents] bigint NOT NULL,
    [IssuedOn] date NOT NULL
);

CREATE TABLE [blog_posts] (
    [id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [blog_title] nvarchar(max) NOT NULL,
    [published_on] datetime2 NULL,
    [author_name] nvarchar(max) NOT NULL,
    [view_count] int NOT NULL,
    [meta_slug] nvarchar(max) NOT NULL,
    [meta_word_count] int NOT NULL
);

CREATE TABLE [blog_comments] (
    [id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [blog_post_id] int NOT NULL REFERENCES [blog_posts] ([id]),
    [comment_text] nvarchar(max) NOT NULL
);

CREATE TABLE [StampedNotes] (
    [Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Text] nvarchar(max) NOT NULL,
    [RowVersion] rowversion NOT NULL
);

CREATE TABLE [lowerthings] (
    [id] int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [displayname] nvarchar(max) NOT NULL,
    [sortorder] int NOT NULL
);

INSERT INTO [Cities] ([Name], [Population]) VALUES (N'Oslo', 700000), (N'Kraków', 800000);
INSERT INTO [legacy_widgets] ([widget_no], [label], [Code]) VALUES (100, N'Sprocket', N'SPR');
INSERT INTO [celestial_bodies] ([body_id], [body_name]) VALUES (1, N'Mercury'), (2, N'Venus');
INSERT INTO [invoice_headers] ([InvoiceNo], [amount_cents], [IssuedOn]) VALUES (N'INV-1', 1999, '2026-01-01');
INSERT INTO [blog_posts] ([blog_title], [published_on], [author_name], [view_count], [meta_slug], [meta_word_count]) VALUES
    (N'Hello World', NULL, N'ann', 10, N'hello-world', 120),
    (N'Second Post', '2026-02-02T00:00:00', N'ben', 0, N'second', 300);
INSERT INTO [blog_comments] ([blog_post_id], [comment_text]) VALUES (1, N'First!'), (1, N'Nice'), (2, N'Meh');
INSERT INTO [lowerthings] ([displayname], [sortorder]) VALUES (N'Alpha', 2), (N'Beta', 1);
""";
}

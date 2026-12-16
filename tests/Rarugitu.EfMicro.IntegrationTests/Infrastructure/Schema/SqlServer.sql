-- Test schema for SQL Server. Lines with only GO separate batches (CREATE VIEW must start a batch).

CREATE TABLE [Customers] (
    [Id] int IDENTITY(1,1) PRIMARY KEY,
    [Name] nvarchar(100) NOT NULL,
    [Email] nvarchar(max) NULL,
    [Address_Street] nvarchar(max) NOT NULL,
    [Address_City] nvarchar(max) NOT NULL,
    [Address_PostCode] nvarchar(max) NULL,
    [TenantId] uniqueidentifier NOT NULL
);

CREATE TABLE [Products] (
    [Id] int IDENTITY(1,1) PRIMARY KEY,
    [Sku] nvarchar(50) NOT NULL UNIQUE,
    [Name] nvarchar(max) NOT NULL,
    [Price] decimal(18,2) NOT NULL,
    [IsActive] bit NOT NULL,
    [Category] nvarchar(max) NULL,
    [Version] int NOT NULL DEFAULT 0
);

CREATE TABLE [Orders] (
    [Id] int IDENTITY(1,1) PRIMARY KEY,
    [CustomerId] int NOT NULL REFERENCES [Customers] ([Id]),
    [Status] nvarchar(20) NOT NULL,
    [Total] decimal(18,2) NOT NULL,
    [IsDeleted] bit NOT NULL DEFAULT 0,
    [TenantId] uniqueidentifier NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [RowVersion] rowversion NOT NULL
);

CREATE TABLE [OrderLines] (
    [Id] int IDENTITY(1,1) PRIMARY KEY,
    [OrderId] int NOT NULL REFERENCES [Orders] ([Id]),
    [ProductId] int NOT NULL REFERENCES [Products] ([Id]),
    [Quantity] int NOT NULL,
    [UnitPrice] decimal(18,2) NOT NULL
);

CREATE TABLE [ProductTags] (
    [ProductId] int NOT NULL REFERENCES [Products] ([Id]),
    [Tag] nvarchar(50) NOT NULL,
    PRIMARY KEY ([ProductId], [Tag])
);

CREATE TABLE [Payments] (
    [Id] uniqueidentifier PRIMARY KEY,
    [OrderId] int NOT NULL REFERENCES [Orders] ([Id]),
    [Amount] decimal(18,2) NOT NULL,
    [PaidAt] datetime2 NOT NULL
);
GO
CREATE VIEW [CustomerOrderSummaries] AS
SELECT c.[Id] AS [CustomerId],
       c.[Name] AS [CustomerName],
       CAST(COUNT(o.[Id]) AS int) AS [OrderCount],
       CAST(COALESCE(SUM(o.[Total]), 0) AS decimal(18,2)) AS [TotalSpent]
FROM [Customers] AS c
LEFT JOIN [Orders] AS o ON o.[CustomerId] = c.[Id] AND o.[IsDeleted] = 0
GROUP BY c.[Id], c.[Name];
GO
-- Seed data (see TestData).
INSERT INTO [Products] ([Sku], [Name], [Price], [IsActive], [Category]) VALUES
    (N'SKU-001', N'Pen', 10.00, 1, N'Office'),
    (N'SKU-002', N'Notebook', 20.00, 1, N'Office'),
    (N'SKU-003', N'Lamp', 30.00, 1, N'Home'),
    (N'SKU-004', N'Mug', 40.00, 1, NULL),
    (N'SKU-005', N'Chair', 50.00, 0, N'Home');

INSERT INTO [Customers] ([Name], [Email], [Address_Street], [Address_City], [Address_PostCode], [TenantId]) VALUES
    (N'Alice', N'alice@example.com', N'1 Main St', N'Oslo', N'0150', '11111111-1111-1111-1111-111111111111'),
    (N'Bob', NULL, N'2 High St', N'Bergen', NULL, '11111111-1111-1111-1111-111111111111'),
    (N'Carol', N'carol@example.com', N'3 Side St', N'Oslo', N'0151', '22222222-2222-2222-2222-222222222222');

INSERT INTO [Orders] ([CustomerId], [Status], [Total], [IsDeleted], [TenantId], [CreatedAt]) VALUES
    (1, N'Paid', 30.00, 0, '11111111-1111-1111-1111-111111111111', '2026-01-10T10:00:00'),
    (1, N'Shipped', 20.00, 0, '11111111-1111-1111-1111-111111111111', '2026-02-10T10:00:00'),
    (1, N'Cancelled', 99.00, 1, '11111111-1111-1111-1111-111111111111', '2026-03-10T10:00:00'),
    (2, N'Pending', 40.00, 0, '11111111-1111-1111-1111-111111111111', '2026-04-10T10:00:00'),
    (3, N'Paid', 50.00, 0, '22222222-2222-2222-2222-222222222222', '2026-05-10T10:00:00');

INSERT INTO [OrderLines] ([OrderId], [ProductId], [Quantity], [UnitPrice]) VALUES
    (1, 1, 1, 10.00),
    (1, 2, 1, 20.00),
    (2, 2, 1, 20.00),
    (4, 4, 1, 40.00),
    (5, 5, 1, 50.00);

INSERT INTO [ProductTags] ([ProductId], [Tag]) VALUES (1, N'writing'), (1, N'office'), (3, N'light');

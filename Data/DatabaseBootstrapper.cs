using Microsoft.EntityFrameworkCore;
using Webstore.Services.AI;

namespace Webstore.Data
{
    /// <summary>
    /// Khởi tạo / nâng cấp schema khi ứng dụng khởi động.
    /// Tách khỏi Program.cs để giữ entrypoint gọn và dễ bảo trì.
    /// Lưu ý: dự án đang dùng EnsureCreated; khi chuyển hẳn sang EF Migrations
    /// chỉ cần thay nội dung EnsureSchemaAsync bằng db.Database.MigrateAsync().
    /// </summary>
    public static class DatabaseBootstrapper
    {
        public static async Task EnsureSchemaAsync(IServiceProvider services)
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            try
            {
                if (!db.Database.CanConnect())
                {
                    Console.WriteLine("❌ Không thể kết nối database. Kiểm tra connection string!");
                    return;
                }

                Console.WriteLine("✅ Kết nối database thành công!");

                // Đảm bảo database được tạo
                db.Database.EnsureCreated();

                // EnsureCreated không tạo thêm bảng nếu DB đã tồn tại → chạy bổ sung an toàn
                await EnsureOrderDetailsAsync(db);
                await EnsureKnowledgeChunksAsync(db);
                await EnsureReceiptsShipmentsAsync(db);
                await EnsureCoreTablesAsync(db);
                await EnsureAccountsAsync(db);
                await EnsureCartItemsAsync(db);
                await EnsureProductsColumnsAsync(db);
                await EnsureOrdersAccountNullableAsync(db);

                // Seed dữ liệu mẫu
                await SeedData.SeedAsync(db);
                Console.WriteLine("✅ Đã thêm dữ liệu mẫu vào database!");

                try
                {
                    var knowledgeBase = scope.ServiceProvider.GetRequiredService<KnowledgeBaseService>();
                    await knowledgeBase.BuildOrRefreshAsync();
                    Console.WriteLine("✅ Đã xây dựng Knowledge Base vector cho AI Chat.");
                }
                catch (Exception exKbBuild)
                {
                    Console.WriteLine($"⚠️ Không thể xây dựng Knowledge Base: {exKbBuild.Message}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("❌ Lỗi khi kết nối database:");
                Console.WriteLine($"Main Error: {ex.Message}");
                var inner = ex.InnerException;
                while (inner != null)
                {
                    Console.WriteLine($"Inner Error: {inner.Message}");
                    inner = inner.InnerException;
                }
                Console.WriteLine("Full StackTrace:");
                Console.WriteLine(ex.ToString());
            }
        }

        private static async Task EnsureOrderDetailsAsync(ApplicationDbContext db)
        {
            const string createOrderDetailsIfMissing = @"
IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[OrderDetails]') AND type in (N'U'))
BEGIN
    CREATE TABLE [dbo].[OrderDetails](
        [order_detail_id] [int] IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [OrderID] [int] NOT NULL,
        [ProductID] [int] NOT NULL,
        [VariantID] [int] NULL,
        [Quantity] [int] NOT NULL,
        [Price] [decimal](18, 2) NOT NULL
    );
END";
            try
            {
                await db.Database.ExecuteSqlRawAsync(createOrderDetailsIfMissing);
                Console.WriteLine("✅ Đảm bảo bảng OrderDetails tồn tại (nếu cần đã tạo).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Không thể đảm bảo bảng OrderDetails: {ex.Message}");
            }

            const string upgradeOrderDetails = @"
IF EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[OrderDetails]') AND type in (N'U'))
BEGIN
    IF COL_LENGTH('dbo.OrderDetails', 'order_detail_id') IS NULL
        ALTER TABLE [dbo].[OrderDetails] ADD [order_detail_id] [int] IDENTITY(1,1) NOT NULL;

    IF COL_LENGTH('dbo.OrderDetails', 'VariantID') IS NULL
        ALTER TABLE [dbo].[OrderDetails] ADD [VariantID] [int] NULL;

    DECLARE @pkName nvarchar(128);
    SELECT @pkName = kc.name
    FROM sys.key_constraints kc
    WHERE kc.parent_object_id = OBJECT_ID(N'[dbo].[OrderDetails]') AND kc.type = 'PK';

    IF @pkName IS NOT NULL AND @pkName <> 'PK_OrderDetails_OrderDetailId'
    BEGIN
        EXEC('ALTER TABLE [dbo].[OrderDetails] DROP CONSTRAINT [' + @pkName + ']');
    END

    IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = 'PK_OrderDetails_OrderDetailId' AND parent_object_id = OBJECT_ID(N'[dbo].[OrderDetails]'))
    BEGIN
        ALTER TABLE [dbo].[OrderDetails] ADD CONSTRAINT [PK_OrderDetails_OrderDetailId] PRIMARY KEY CLUSTERED ([order_detail_id]);
    END
END";
            try
            {
                await db.Database.ExecuteSqlRawAsync(upgradeOrderDetails);
                Console.WriteLine("✅ Đã kiểm tra nâng cấp bảng OrderDetails (nếu cần).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Không thể nâng cấp bảng OrderDetails: {ex.Message}");
            }
        }

        private static async Task EnsureKnowledgeChunksAsync(ApplicationDbContext db)
        {
            const string createKnowledgeChunksIfMissing = @"
IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[KnowledgeChunks]') AND type in (N'U'))
BEGIN
    CREATE TABLE [dbo].[KnowledgeChunks](
        [chunk_id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [source_type] NVARCHAR(20) NOT NULL,
        [source_id] INT NOT NULL,
        [chunk_type] NVARCHAR(30) NOT NULL,
        [raw_text] NVARCHAR(MAX) NOT NULL,
        [normalized_text] NVARCHAR(MAX) NOT NULL,
        [embedding] NVARCHAR(MAX) NOT NULL,
        [price] DECIMAL(10,2) NULL,
        [category] NVARCHAR(100) NULL,
        [priority] INT NOT NULL DEFAULT 0,
        [created_at] DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
END

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_KnowledgeChunks_Source' AND object_id = OBJECT_ID(N'[dbo].[KnowledgeChunks]')
)
BEGIN
    CREATE NONCLUSTERED INDEX [IX_KnowledgeChunks_Source] ON [dbo].[KnowledgeChunks]([source_type], [source_id]);
END

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_KnowledgeChunks_Category' AND object_id = OBJECT_ID(N'[dbo].[KnowledgeChunks]')
)
BEGIN
    CREATE NONCLUSTERED INDEX [IX_KnowledgeChunks_Category] ON [dbo].[KnowledgeChunks]([category]);
END";
            try
            {
                await db.Database.ExecuteSqlRawAsync(createKnowledgeChunksIfMissing);
                Console.WriteLine("✅ Đảm bảo bảng KnowledgeChunks tồn tại (nếu cần đã tạo).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Không thể đảm bảo bảng KnowledgeChunks: {ex.Message}");
            }
        }

        private static async Task EnsureReceiptsShipmentsAsync(ApplicationDbContext db)
        {
            const string createReceiptsShipmentsIfMissing = @"
IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[Receipts_Shipments]') AND type in (N'U'))
BEGIN
    CREATE TABLE [dbo].[Receipts_Shipments](
        [movement_id] [int] IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [product_id] [int] NOT NULL,
        [movement_type] [nvarchar](10) NOT NULL,
        [quantity] [int] NOT NULL,
        [movement_date] [datetime2] NOT NULL DEFAULT GETDATE(),
        [related_order_id] [int] NULL,
        CONSTRAINT [FK_Receipts_Shipments_Products] FOREIGN KEY ([product_id]) REFERENCES [Products]([product_id])
    );
END";
            try
            {
                await db.Database.ExecuteSqlRawAsync(createReceiptsShipmentsIfMissing);
                Console.WriteLine("✅ Đảm bảo bảng Receipts_Shipments tồn tại.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Lỗi khi kiểm tra bảng Receipts_Shipments: {ex.Message}");
            }
        }

        private static async Task EnsureCoreTablesAsync(ApplicationDbContext db)
        {
            // 1. Carts
            const string hardeningCarts = @"
IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[Carts]') AND type in (N'U'))
BEGIN
    CREATE TABLE [dbo].[Carts](
        [cart_id] [int] IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [account_id] [int] NULL,
        [session_id] [nvarchar](64) NULL,
        [role_name] [nvarchar](30) NULL,
        [created_at] [datetime2] NOT NULL DEFAULT SYSUTCDATETIME()
    );
END
ELSE
BEGIN
    IF COL_LENGTH('dbo.Carts', 'session_id') IS NULL
        ALTER TABLE [dbo].[Carts] ADD [session_id] [nvarchar](64) NULL;
    IF COL_LENGTH('dbo.Carts', 'role_name') IS NULL
        ALTER TABLE [dbo].[Carts] ADD [role_name] [nvarchar](30) NULL;
END

-- Unique index có filter: SQL Server coi nhiều NULL là trùng nhau trong unique index thường
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_Carts_AccountId' AND object_id = OBJECT_ID('Carts'))
    CREATE UNIQUE NONCLUSTERED INDEX [UX_Carts_AccountId] ON [dbo].[Carts]([account_id]) WHERE [account_id] IS NOT NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_Carts_SessionId' AND object_id = OBJECT_ID('Carts'))
    CREATE UNIQUE NONCLUSTERED INDEX [UX_Carts_SessionId] ON [dbo].[Carts]([session_id]) WHERE [session_id] IS NOT NULL;";

            // 2. Roles
            const string hardeningRoles = @"
IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[Roles]') AND type in (N'U'))
BEGIN
    CREATE TABLE [dbo].[Roles](
        [role_id] [int] IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [role_name] [nvarchar](30) NOT NULL
    );
    CREATE UNIQUE INDEX [IX_Roles_RoleName] ON [dbo].[Roles]([role_name]);
END";

            // 3. ProductImages
            const string hardeningProductImages = @"
IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[ProductImages]') AND type in (N'U'))
BEGIN
    CREATE TABLE [dbo].[ProductImages](
        [image_id] [int] IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [product_id] [int] NOT NULL,
        [variant_id] [int] NULL,
        [image_url] [nvarchar](500) NOT NULL,
        [is_primary] [bit] NOT NULL DEFAULT 0,
        [is_thumbnail] [bit] NOT NULL DEFAULT 0,
        [display_order] [int] NOT NULL DEFAULT 0,
        [alt_text] [nvarchar](255) NULL
    );
END
ELSE
BEGIN
    IF COL_LENGTH('dbo.ProductImages', 'display_order') IS NULL
        ALTER TABLE [dbo].[ProductImages] ADD [display_order] [int] NOT NULL DEFAULT 0;
    IF COL_LENGTH('dbo.ProductImages', 'is_thumbnail') IS NULL
        ALTER TABLE [dbo].[ProductImages] ADD [is_thumbnail] [bit] NOT NULL DEFAULT 0;
    IF COL_LENGTH('dbo.ProductImages', 'alt_text') IS NULL
        ALTER TABLE [dbo].[ProductImages] ADD [alt_text] [nvarchar](255) NULL;
END";

            try
            {
                await db.Database.ExecuteSqlRawAsync(hardeningCarts);
                await db.Database.ExecuteSqlRawAsync(hardeningRoles);
                await db.Database.ExecuteSqlRawAsync(hardeningProductImages);
                Console.WriteLine("✅ Database Hardening: Carts/Roles/ProductImages OK.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Lỗi Hardening: {ex.Message}");
            }
        }

        private static async Task EnsureAccountsAsync(ApplicationDbContext db)
        {
            const string hardeningAccounts = @"
IF EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[Accounts]') AND type in (N'U'))
BEGIN
    IF COL_LENGTH('dbo.Accounts', 'role_id') IS NULL
        ALTER TABLE [dbo].[Accounts] ADD [role_id] [int] NULL;
END";
            await db.Database.ExecuteSqlRawAsync(hardeningAccounts);

            const string addResetTokenColumns = @"
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Object_ID = Object_ID('[dbo].[Accounts]') AND name = 'reset_token')
BEGIN
    ALTER TABLE [dbo].[Accounts] ADD [reset_token] NVARCHAR(64) NULL;
END
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Object_ID = Object_ID('[dbo].[Accounts]') AND name = 'reset_token_expiry')
BEGIN
    ALTER TABLE [dbo].[Accounts] ADD [reset_token_expiry] DATETIME NULL;
END";
            try
            {
                await db.Database.ExecuteSqlRawAsync(addResetTokenColumns);
                Console.WriteLine("✅ Đảm bảo các cột ResetToken tồn tại trong bảng Accounts.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Không thể thêm các cột ResetToken: {ex.Message}");
            }
        }

        private static async Task EnsureCartItemsAsync(ApplicationDbContext db)
        {
            // Upgrade Cart_Items columns
            const string hardeningCartItems = @"
IF EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[Cart_Items]') AND type in (N'U'))
BEGIN
    IF COL_LENGTH('dbo.Cart_Items', 'cart_item_id') IS NULL
        ALTER TABLE [dbo].[Cart_Items] ADD [cart_item_id] [int] IDENTITY(1,1) NOT NULL;

    IF COL_LENGTH('dbo.Cart_Items', 'cart_id') IS NULL
        ALTER TABLE [dbo].[Cart_Items] ADD [cart_id] [int] NULL;

    IF COL_LENGTH('dbo.Cart_Items', 'variant_id') IS NULL
        ALTER TABLE [dbo].[Cart_Items] ADD [variant_id] [int] NULL;
END";
            await db.Database.ExecuteSqlRawAsync(hardeningCartItems);

            // Unique (cart_id, product_id, variant_id): NULL trong unique constraint bị coi là trùng
            // → dùng sentinel computed column. Tên cột thực tế trong DB là variant_id.
            const string fixCartItemsUnique = @"
IF EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[Cart_Items]') AND type in (N'U'))
BEGIN
    IF COL_LENGTH('dbo.Cart_Items', 'variant_sentinel') IS NULL
    BEGIN
        ALTER TABLE [dbo].[Cart_Items] ADD [variant_sentinel] AS (ISNULL(variant_id, -999999)) PERSISTED;
    END

    -- Bỏ unique constraint cũ (có thể đang chặn nhiều dòng variant_id = NULL)
    DECLARE @oldUqName sysname;
    SELECT @oldUqName = kc.name
    FROM sys.key_constraints kc
    WHERE kc.parent_object_id = OBJECT_ID(N'[dbo].[Cart_Items]') AND kc.type = 'UQ'
      AND kc.name <> 'IX_Cart_Items_Cart_Product_Variant_Sentinel';

    IF @oldUqName IS NOT NULL
    BEGIN
        BEGIN TRY
            EXEC('ALTER TABLE [dbo].[Cart_Items] DROP CONSTRAINT [' + @oldUqName + ']');
        END TRY BEGIN CATCH END CATCH
    END

    IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Cart_Items_Cart_Product_Variant' AND object_id = OBJECT_ID('Cart_Items'))
        DROP INDEX [IX_Cart_Items_Cart_Product_Variant] ON [dbo].[Cart_Items];

    IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = 'IX_Cart_Items_Cart_Product_Variant_Sentinel' AND parent_object_id = OBJECT_ID('Cart_Items'))
    BEGIN
        BEGIN TRY
            ALTER TABLE [dbo].[Cart_Items] ADD CONSTRAINT [IX_Cart_Items_Cart_Product_Variant_Sentinel]
                UNIQUE NONCLUSTERED ([cart_id], [product_id], [variant_sentinel]);
        END TRY BEGIN CATCH END CATCH
    END
END";
            try
            {
                await db.Database.ExecuteSqlRawAsync(fixCartItemsUnique);
                Console.WriteLine("✅ Database: Cart_Items unique constraint OK.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Cart_Items unique constraint: {ex.Message}");
            }

            // FK nullable cho guest cart
            const string fixCartItemsFk = @"
IF EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[Cart_Items]') AND type in (N'U'))
BEGIN
    DECLARE @fkToDrop NVARCHAR(128);
    DECLARE fk_cursor CURSOR FOR
        SELECT fk.name
        FROM sys.foreign_keys fk
        INNER JOIN sys.tables t ON fk.parent_object_id = t.object_id
        WHERE t.name = 'Cart_Items';
    OPEN fk_cursor;
    FETCH NEXT FROM fk_cursor INTO @fkToDrop;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        BEGIN TRY
            EXEC('ALTER TABLE [dbo].[Cart_Items] DROP CONSTRAINT [' + @fkToDrop + ']');
        END TRY BEGIN CATCH END CATCH
        FETCH NEXT FROM fk_cursor INTO @fkToDrop;
    END
    CLOSE fk_cursor;
    DEALLOCATE fk_cursor;

    IF EXISTS (
        SELECT 1 FROM sys.columns
        WHERE object_id = OBJECT_ID('Cart_Items') AND name = 'cart_id' AND is_nullable = 0
    )
    BEGIN
        ALTER TABLE [dbo].[Cart_Items] ALTER COLUMN [cart_id] INT NULL;
    END

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_Cart_Items_Carts' AND parent_object_id = OBJECT_ID('Cart_Items'))
    BEGIN
        BEGIN TRY
            ALTER TABLE [dbo].[Cart_Items] WITH NOCHECK
            ADD CONSTRAINT [FK_Cart_Items_Carts] FOREIGN KEY ([cart_id]) REFERENCES [Carts]([cart_id]);
            ALTER TABLE [dbo].[Cart_Items] NOCHECK CONSTRAINT [FK_Cart_Items_Carts];
        END TRY BEGIN CATCH END CATCH
    END

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_Cart_Items_Products' AND parent_object_id = OBJECT_ID('Cart_Items'))
    BEGIN
        BEGIN TRY
            ALTER TABLE [dbo].[Cart_Items] WITH NOCHECK
            ADD CONSTRAINT [FK_Cart_Items_Products] FOREIGN KEY ([product_id]) REFERENCES [Products]([product_id]);
            ALTER TABLE [dbo].[Cart_Items] NOCHECK CONSTRAINT [FK_Cart_Items_Products];
        END TRY BEGIN CATCH END CATCH
    END

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_Cart_Items_ProductVariants' AND parent_object_id = OBJECT_ID('Cart_Items'))
    BEGIN
        BEGIN TRY
            ALTER TABLE [dbo].[Cart_Items] WITH NOCHECK
            ADD CONSTRAINT [FK_Cart_Items_ProductVariants] FOREIGN KEY ([variant_id]) REFERENCES [ProductVariants]([variant_id]);
            ALTER TABLE [dbo].[Cart_Items] NOCHECK CONSTRAINT [FK_Cart_Items_ProductVariants];
        END TRY BEGIN CATCH END CATCH
    END
END";
            try
            {
                await db.Database.ExecuteSqlRawAsync(fixCartItemsFk);
                Console.WriteLine("✅ Database: Cart_Items FK constraints fixed (nullable).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Cart_Items FK fix: {ex.Message}");
            }
        }

        private static async Task EnsureProductsColumnsAsync(ApplicationDbContext db)
        {
            const string addIsAvailableColumn = @"
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Object_ID = Object_ID('[dbo].[Products]') AND name = 'is_available')
BEGIN
    ALTER TABLE [dbo].[Products] ADD [is_available] BIT NOT NULL DEFAULT 1;
END";
            try
            {
                await db.Database.ExecuteSqlRawAsync(addIsAvailableColumn);
                Console.WriteLine("✅ Đảm bảo cột is_available tồn tại trong bảng Products.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Không thể thêm cột is_available: {ex.Message}");
            }

            const string addSkuColumn = @"
IF EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[ProductVariants]') AND type in (N'U'))
BEGIN
    IF COL_LENGTH('dbo.ProductVariants', 'sku') IS NULL
        ALTER TABLE [dbo].[ProductVariants] ADD [sku] NVARCHAR(50) NULL;
END";
            try
            {
                await db.Database.ExecuteSqlRawAsync(addSkuColumn);
                Console.WriteLine("✅ Đảm bảo cột sku tồn tại trong bảng ProductVariants.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Không thể thêm cột sku: {ex.Message}");
            }
        }

        private static async Task EnsureOrdersAccountNullableAsync(ApplicationDbContext db)
        {
            const string fixAccountIdMigration = @"
BEGIN TRY
    DECLARE @fkName NVARCHAR(128);
    SELECT @fkName = fk.name
    FROM sys.foreign_keys fk
    INNER JOIN sys.tables t ON fk.parent_object_id = t.object_id
    WHERE t.name = 'Orders' AND fk.parent_object_id = OBJECT_ID('Orders');
    IF @fkName IS NOT NULL
    BEGIN
        EXEC('ALTER TABLE Orders DROP CONSTRAINT [' + @fkName + ']');
        PRINT 'Dropped FK on Orders.account_id';
    END
    IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('Orders') AND name = 'account_id' AND is_nullable = 0)
    BEGIN
        ALTER TABLE Orders ALTER COLUMN account_id INT NULL;
        PRINT 'Made Orders.account_id nullable';
    END
END TRY BEGIN CATCH END CATCH";
            try
            {
                await db.Database.ExecuteSqlRawAsync(fixAccountIdMigration);
                Console.WriteLine("✅ Migration: Orders.account_id is now nullable (guest checkout).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Migration warning: {ex.Message}");
            }
        }
    }
}

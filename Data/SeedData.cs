using ECommerce.Models;
using System.Data;
using Dapper;
using BCrypt.Net;
using Npgsql;

namespace ECommerce.Data;

public static class SeedData
{
    public static async Task InitializeAsync(IServiceProvider serviceProvider)
    {
        var connection = serviceProvider.GetRequiredService<IDbConnection>();
        if (connection.State != ConnectionState.Open)
        {
            connection.Open();
        }

        try
        {
            await connection.ExecuteAsync("SELECT set_config('app.bypass_rls', 'on', false);");

            // Seed users if none exist (5 users)
            var userCount = await connection.QueryFirstOrDefaultAsync<int>("SELECT COUNT(*) FROM users");
            if (userCount == 0)
            {
                var users = new[]
                {
                    new { Id = Guid.Parse("11111111-1111-1111-1111-111111111111"), Email = "admin@ecommerce.com", Name = "Admin User", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Role = "Admin" },
                    new { Id = Guid.Parse("22222222-2222-2222-2222-222222222222"), Email = "john.doe@example.com", Name = "John Doe", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Password123!"), Role = "Customer" },
                    new { Id = Guid.Parse("33333333-3333-3333-3333-333333333333"), Email = "jane.smith@example.com", Name = "Jane Smith", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Password123!"), Role = "Customer" },
                    new { Id = Guid.Parse("44444444-4444-4444-4444-444444444444"), Email = "bob.johnson@example.com", Name = "Bob Johnson", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Password123!"), Role = "Customer" },
                    new { Id = Guid.Parse("55555555-5555-5555-5555-555555555555"), Email = "alice.williams@example.com", Name = "Alice Williams", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Password123!"), Role = "Customer" }
                };

                foreach (var user in users)
                {
                    await connection.ExecuteAsync(@"
                        INSERT INTO users (id, email, name, password, role, created_at)
                        VALUES (@Id, @Email, @Name, @PasswordHash, @Role, CURRENT_TIMESTAMP)
                        ON CONFLICT (email) DO NOTHING",
                        user);
                }
                Console.WriteLine("✓ Seeded 5 users");
            }

            // Seed addresses
            var addressCount = await connection.QueryFirstOrDefaultAsync<int>("SELECT COUNT(*) FROM addresses");
            if (addressCount == 0)
            {
                var addresses = new[]
                {
                    new { Id = Guid.Parse("a1111111-1111-1111-1111-111111111111"), UserId = Guid.Parse("22222222-2222-2222-2222-222222222222"), AddressLine1 = "123 Main Street", AddressLine2 = "Apt 4B", City = "New York", State = "NY", PostalCode = "10001", Country = "United States", IsDefault = true },
                    new { Id = Guid.Parse("a2222222-2222-2222-2222-222222222222"), UserId = Guid.Parse("33333333-3333-3333-3333-333333333333"), AddressLine1 = "456 Oak Avenue", AddressLine2 = (string?)null, City = "Los Angeles", State = "CA", PostalCode = "90001", Country = "United States", IsDefault = true },
                    new { Id = Guid.Parse("a3333333-3333-3333-3333-333333333333"), UserId = Guid.Parse("44444444-4444-4444-4444-444444444444"), AddressLine1 = "789 Pine Road", AddressLine2 = "Suite 200", City = "Chicago", State = "IL", PostalCode = "60601", Country = "United States", IsDefault = true },
                    new { Id = Guid.Parse("a4444444-4444-4444-4444-444444444444"), UserId = Guid.Parse("55555555-5555-5555-5555-555555555555"), AddressLine1 = "321 Elm Street", AddressLine2 = (string?)null, City = "Houston", State = "TX", PostalCode = "77001", Country = "United States", IsDefault = true }
                };

                foreach (var address in addresses)
                {
                    await connection.ExecuteAsync(@"
                        INSERT INTO addresses (id, user_id, address_line1, address_line2, city, state, postal_code, country, is_default, created_at)
                        VALUES (@Id, @UserId, @AddressLine1, @AddressLine2, @City, @State, @PostalCode, @Country, @IsDefault, CURRENT_TIMESTAMP)
                        ON CONFLICT DO NOTHING",
                        address);
                }
                Console.WriteLine("✓ Seeded 4 addresses");
            }

            // Seed products if none exist (5 products)
            var productCount = await connection.QueryFirstOrDefaultAsync<int>("SELECT COUNT(*) FROM products");
            if (productCount == 0)
            {
                var products = new[]
                {
                    new
                    {
                        Id = Guid.Parse("e1111111-1111-1111-1111-111111111111"),
                        Name = "Wireless Bluetooth Headphones",
                        Description = "Premium noise-cancelling wireless headphones with 30-hour battery life and superior sound quality. Perfect for music lovers and professionals.",
                        Price = 129.99m,
                        Images = new[] { "https://cdn.shopify.com/s/files/1/0199/7596/files/airpods-main.jpg?v=1723220700" },
                        AvailableQuantity = 150,
                        Category = "Electronics",
                        Sku = "ELEC-001",
                        IsActive = true
                    },
                    new
                    {
                        Id = Guid.Parse("e2222222-2222-2222-2222-222222222222"),
                        Name = "Smart Fitness Watch",
                        Description = "Advanced fitness tracking watch with heart rate monitor, GPS, and 7-day battery life. Track your workouts and health metrics.",
                        Price = 249.99m,
                        Images = new[] { "https://cdn.shopify.com/s/files/1/0808/0067/files/title_web_apple_watch_athlex_air_m_blk_orange_01.jpg?v=1793310828" },
                        AvailableQuantity = 75,
                        Category = "Electronics",
                        Sku = "ELEC-002",
                        IsActive = true
                    },
                    new
                    {
                        Id = Guid.Parse("e3333333-3333-3333-3333-333333333333"),
                        Name = "Organic Cotton T-Shirt",
                        Description = "Comfortable and sustainable organic cotton t-shirt. Available in multiple colors. Perfect for everyday wear.",
                        Price = 29.99m,
                        Images = new[] { "https://images.unsplash.com/photo-1521572163474-6864f9cf17ab?w=500", "https://images.unsplash.com/photo-1583743814966-8936f5b7be1a?w=500" },
                        AvailableQuantity = 200,
                        Category = "Clothing",
                        Sku = "CLOTH-001",
                        IsActive = false
                    },
                    new
                    {
                        Id = Guid.Parse("e4444444-4444-4444-4444-444444444444"),
                        Name = "Stainless Steel Water Bottle",
                        Description = "Eco-friendly 32oz insulated water bottle keeps drinks cold for 24 hours or hot for 12 hours. BPA-free and dishwasher safe.",
                        Price = 34.99m,
                        Images = new[] { "https://images.unsplash.com/photo-1602143407151-7111542de6e8?w=500" },
                        AvailableQuantity = 300,
                        Category = "Accessories",
                        Sku = "ACC-001",
                        IsActive = false
                    },
                    new
                    {
                        Id = Guid.Parse("e5555555-5555-5555-5555-555555555555"),
                        Name = "Premium Coffee Beans",
                        Description = "Artisan roasted coffee beans from Colombia. Medium roast with notes of chocolate and caramel. 1lb bag.",
                        Price = 24.99m,
                        Images = new[] { "https://images.unsplash.com/photo-1559056199-641a0ac8b55e?w=500", "https://images.unsplash.com/photo-1511920170033-f8396924c348?w=500" },
                        AvailableQuantity = 100,
                        Category = "Food & Beverage",
                        Sku = "FOOD-001",
                        IsActive = false
                    }
                };

                foreach (var product in products)
                {
                    // Convert string array to PostgreSQL array format
                    var imagesArray = product.Images.ToArray();
                    await connection.ExecuteAsync(@"
                        INSERT INTO products (id, name, description, price, images, available_quantity, category, sku, is_active, created_at, updated_at)
                        VALUES (@Id, @Name, @Description, @Price, @Images, @AvailableQuantity, @Category, @Sku, @IsActive, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
                        ON CONFLICT (sku) DO NOTHING",
                        new
                        {
                            product.Id,
                            product.Name,
                            product.Description,
                            product.Price,
                            Images = imagesArray, // PostgreSQL array
                            product.AvailableQuantity,
                            product.Category,
                            product.Sku,
                            product.IsActive
                        });
                }
                Console.WriteLine("✓ Seeded 5 products");
            }

            // Seed coupons if none exist (2 coupons)
            var couponCount = await connection.QueryFirstOrDefaultAsync<int>("SELECT COUNT(*) FROM coupons");
            if (couponCount == 0)
            {
                var coupons = new[]
                {
                    new
                    {
                        Id = Guid.Parse("c1111111-1111-1111-1111-111111111111"),
                        Code = "WELCOME10",
                        DiscountType = "Percentage",
                        DiscountValue = 10.00m,
                        ExpiryDate = DateTime.UtcNow.AddDays(30),
                        UsageLimit = 100,
                        UsageCount = 0,
                        IsActive = true,
                        MinPurchaseAmount = 50.00m,
                        MaxDiscountAmount = 25.00m
                    },
                    new
                    {
                        Id = Guid.Parse("c2222222-2222-2222-2222-222222222222"),
                        Code = "SAVE20",
                        DiscountType = "Percentage",
                        DiscountValue = 20.00m,
                        ExpiryDate = DateTime.UtcNow.AddDays(60),
                        UsageLimit = 50,
                        UsageCount = 0,
                        IsActive = true,
                        MinPurchaseAmount = 100.00m,
                        MaxDiscountAmount = 50.00m
                    }
                };

                foreach (var coupon in coupons)
                {
                    await connection.ExecuteAsync(@"
                        INSERT INTO coupons (id, code, discount_type, discount_value, expiry_date, usage_limit, usage_count, is_active, min_purchase_amount, max_discount_amount, created_at)
                        VALUES (@Id, @Code, @DiscountType, @DiscountValue, @ExpiryDate, @UsageLimit, @UsageCount, @IsActive, @MinPurchaseAmount, @MaxDiscountAmount, CURRENT_TIMESTAMP)
                        ON CONFLICT (code) DO NOTHING",
                        coupon);
                }
                Console.WriteLine("✓ Seeded 2 coupons");
            }

            await SeedDemoMarketplaceAsync(connection);

            Console.WriteLine("✓ Database seeding completed successfully");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"✗ Error seeding database: {ex.Message}");
            Console.WriteLine($"Stack trace: {ex.StackTrace}");
            throw;
        }
    }

    private static readonly Guid DefaultTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid DefaultStoreId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static async Task<bool> TableExistsAsync(IDbConnection connection, string tableName)
    {
        return await connection.QueryFirstOrDefaultAsync<bool>(
            @"SELECT EXISTS (
                SELECT 1 FROM information_schema.tables
                WHERE table_schema = 'public' AND table_name = @Table)",
            new { Table = tableName });
    }

    private static async Task<bool> ColumnExistsAsync(IDbConnection connection, string tableName, string columnName)
    {
        return await connection.QueryFirstOrDefaultAsync<bool>(
            @"SELECT EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_schema = 'public' AND table_name = @Table AND column_name = @Column)",
            new { Table = tableName, Column = columnName });
    }

    /// <summary>
    /// Rich demo marketplace data (additive). Safe to run on every API start in development.
    /// </summary>
    public static async Task SeedDemoMarketplaceAsync(IDbConnection connection)
    {
        var customerPasswordHash = BCrypt.Net.BCrypt.HashPassword("Password123!");
        var hasProductTenant = await ColumnExistsAsync(connection, "products", "tenant_id");
        var hasCouponTenant = await ColumnExistsAsync(connection, "coupons", "tenant_id");
        var hasAddressTenant = await ColumnExistsAsync(connection, "addresses", "tenant_id");

        var demoUsers = new[]
        {
            new { Id = Guid.Parse("66666666-6666-6666-6666-666666666666"), Email = "priya.nair@example.com", Name = "Priya Nair" },
            new { Id = Guid.Parse("77777777-7777-7777-7777-777777777777"), Email = "rahul.sharma@example.com", Name = "Rahul Sharma" },
            new { Id = Guid.Parse("88888888-8888-8888-8888-888888888888"), Email = "emma.mueller@example.com", Name = "Emma Mueller" },
            new { Id = Guid.Parse("99999999-9999-9999-9999-999999999999"), Email = "lucas.martin@example.com", Name = "Lucas Martin" },
            new { Id = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), Email = "sofia.rossi@example.com", Name = "Sofia Rossi" },
            new { Id = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), Email = "maya.chen@example.com", Name = "Maya Chen" },
        };

        var usersSeeded = 0;
        foreach (var user in demoUsers)
        {
            usersSeeded += await connection.ExecuteAsync(@"
                INSERT INTO users (id, email, name, password, role, created_at)
                VALUES (@Id, @Email, @Name, @PasswordHash, 'Customer', CURRENT_TIMESTAMP)
                ON CONFLICT (email) DO NOTHING",
                new { user.Id, user.Email, user.Name, PasswordHash = customerPasswordHash });
        }

        var demoAddresses = new[]
        {
            new { Id = Guid.Parse("b6666666-6666-6666-6666-666666666666"), UserId = demoUsers[0].Id, AddressLine1 = "14 MG Road", AddressLine2 = "Flat 3A", City = "Bengaluru", State = "Karnataka", PostalCode = "560001", Country = "India" },
            new { Id = Guid.Parse("b7777777-7777-7777-7777-777777777777"), UserId = demoUsers[1].Id, AddressLine1 = "22 Linking Road", AddressLine2 = (string?)null, City = "Mumbai", State = "Maharashtra", PostalCode = "400050", Country = "India" },
            new { Id = Guid.Parse("b8888888-8888-8888-8888-888888888888"), UserId = demoUsers[2].Id, AddressLine1 = "Hauptstraße 12", AddressLine2 = (string?)null, City = "Berlin", State = "Berlin", PostalCode = "10115", Country = "Germany" },
            new { Id = Guid.Parse("b9999999-9999-9999-9999-999999999999"), UserId = demoUsers[3].Id, AddressLine1 = "8 Rue de Rivoli", AddressLine2 = "Apt 5", City = "Paris", State = "Île-de-France", PostalCode = "75001", Country = "France" },
            new { Id = Guid.Parse("baaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), UserId = demoUsers[4].Id, AddressLine1 = "Via Roma 44", AddressLine2 = (string?)null, City = "Milan", State = "Lombardy", PostalCode = "20121", Country = "Italy" },
            new { Id = Guid.Parse("b0bbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), UserId = demoUsers[5].Id, AddressLine1 = "500 Market Street", AddressLine2 = "Unit 12", City = "San Francisco", State = "CA", PostalCode = "94105", Country = "United States" },
        };

        var addressesSeeded = 0;
        foreach (var address in demoAddresses)
        {
            if (hasAddressTenant)
            {
                addressesSeeded += await connection.ExecuteAsync(@"
                    INSERT INTO addresses (id, user_id, tenant_id, address_line1, address_line2, city, state, postal_code, country, is_default, created_at)
                    VALUES (@Id, @UserId, @TenantId, @AddressLine1, @AddressLine2, @City, @State, @PostalCode, @Country, TRUE, CURRENT_TIMESTAMP)
                    ON CONFLICT (id) DO NOTHING",
                    new
                    {
                        address.Id,
                        address.UserId,
                        TenantId = DefaultTenantId,
                        address.AddressLine1,
                        address.AddressLine2,
                        address.City,
                        address.State,
                        address.PostalCode,
                        address.Country,
                    });
            }
            else
            {
                addressesSeeded += await connection.ExecuteAsync(@"
                    INSERT INTO addresses (id, user_id, address_line1, address_line2, city, state, postal_code, country, is_default, created_at)
                    VALUES (@Id, @UserId, @AddressLine1, @AddressLine2, @City, @State, @PostalCode, @Country, TRUE, CURRENT_TIMESTAMP)
                    ON CONFLICT (id) DO NOTHING",
                    address);
            }
        }

        var demoProducts = new[]
        {
            // Shopify CDN stills reused from imported catalog hosts (cdn.shopify.com) — names match the assets.
            new { Id = Guid.Parse("f1111111-1111-1111-1111-111111111111"), Sku = "IOT-001", Name = "Anker Nano Charger 45W", Category = "Charging & Cables", Price = 24.99m, Qty = 240, Images = new[] { "https://cdn.shopify.com/s/files/1/0493/9834/9974/files/A121D111_Rich_image_TD01_US_V1.png?v=1788952109" }, Description = "Compact GaN wall charger with smart display and foldable prongs for travel." },
            new { Id = Guid.Parse("f2222222-2222-2222-2222-222222222222"), Sku = "IOT-002", Name = "Classic LS MagFit Phone Holder", Category = "Mobile Accessories", Price = 19.99m, Qty = 310, Images = new[] { "https://cdn.shopify.com/s/files/1/0808/0067/files/detail_classic_ls_magfit_ring_02.jpg?v=1789411226" }, Description = "Magnetic MagFit ring holder for secure one-hand grip and kickstand use." },
            new { Id = Guid.Parse("f3333333-3333-3333-3333-333333333333"), Sku = "IOT-003", Name = "HaloLock 3-in-1 Charging Station", Category = "Charging & Cables", Price = 49.99m, Qty = 180, Images = new[] { "https://cdn.shopify.com/s/files/1/0694/0242/7619/files/15W-3-in-1-Wireless-Charging-Station-with-CryoBoost-_HaloLock_-Black-US-Plug-ESR-234379163.jpg?v=1767183219" }, Description = "15W HaloLock station with CryoBoost for phone, watch, and earbuds." },
            new { Id = Guid.Parse("f4444444-4444-4444-4444-444444444444"), Sku = "IOT-004", Name = "CamShield CamProp Case", Category = "Mobile Cases", Price = 89.99m, Qty = 120, Images = new[] { "https://cdn.shopify.com/s/files/1/0659/6932/4250/files/CamShield-CamProp-Case-with-Camera-Cover-for-iPhone-18ProMax-Black_1.jpg?v=1788934411" }, Description = "Camera-cover MagSafe case with sliding shield for iPhone 18 series." },
            new { Id = Guid.Parse("f5555555-5555-5555-5555-555555555555"), Sku = "IOT-005", Name = "Baseus MagPro Power Bank 20W", Category = "Mobile Accessories", Price = 59.99m, Qty = 200, Images = new[] { "https://cdn.shopify.com/s/files/1/0555/8432/5709/files/Baseus_MagPro_Magnetic_Power_Bank_20W_5000mAh_Black_01.jpg?v=1708409179" }, Description = "Magnetic MagSafe-compatible 5000mAh pack with 20W pass-through charging." },
            new { Id = Guid.Parse("f6666666-6666-6666-6666-666666666666"), Sku = "IOT-006", Name = "Baseus EnerFill GaN 70W Charger", Category = "Charging & Cables", Price = 44.99m, Qty = 165, Images = new[] { "https://cdn.shopify.com/s/files/1/0555/8432/5709/files/Baseus_EnerFill_FE22_GaN_Fast_Charger_2C_U_70W_US_1.jpg?v=1781171590" }, Description = "2C+U GaN6 charger — laptop, tablet, and phone from one brick." },
            new { Id = Guid.Parse("f7777777-7777-7777-7777-777777777777"), Sku = "IOT-007", Name = "Satechi Magnetic Charging Stand", Category = "Charging & Cables", Price = 129.99m, Qty = 85, Images = new[] { "https://cdn.shopify.com/s/files/1/1520/4366/products/aluminum-2-in-1-magnetic-wireless-charging-stand-wireless-chargers-satechi-430621.jpg?v=1762440707" }, Description = "Aluminum 2-in-1 magnetic wireless stand for phone and earbuds." },
            new { Id = Guid.Parse("f8888888-8888-8888-8888-888888888888"), Sku = "IOT-008", Name = "AirPods Protective Case", Category = "Audio Accessories", Price = 79.99m, Qty = 140, Images = new[] { "https://cdn.shopify.com/s/files/1/0199/7596/files/airpods-main.jpg?v=1723220700" }, Description = "Drop-ready shell for AirPods / AirPods Pro with precise cutouts." },
            new { Id = Guid.Parse("f9999999-9999-9999-9999-999999999999"), Sku = "IOT-009", Name = "Duo Wireless Charger Power Stand", Category = "Electronics", Price = 299.99m, Qty = 45, Images = new[] { "https://cdn.shopify.com/s/files/1/1520/4366/products/duo-wireless-charger-power-stand-charging-stations-wireless-chargers-satechi-752969.jpg?v=1762441300" }, Description = "Dual wireless charging stand for phone + watch in one footprint." },
        };

        var productsUpserted = 0;
        foreach (var product in demoProducts)
        {
            if (hasProductTenant)
            {
                productsUpserted += await connection.ExecuteAsync(@"
                    INSERT INTO products (id, name, description, price, images, available_quantity, category, sku, is_active, created_at, updated_at, tenant_id, store_id)
                    VALUES (@Id, @Name, @Description, @Price, @Images, @Qty, @Category, @Sku, TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP, @TenantId, @StoreId)
                    ON CONFLICT (sku) DO UPDATE SET
                        name = EXCLUDED.name,
                        description = EXCLUDED.description,
                        price = EXCLUDED.price,
                        images = EXCLUDED.images,
                        available_quantity = GREATEST(products.available_quantity, EXCLUDED.available_quantity),
                        category = EXCLUDED.category,
                        is_active = TRUE,
                        updated_at = CURRENT_TIMESTAMP,
                        tenant_id = COALESCE(products.tenant_id, EXCLUDED.tenant_id),
                        store_id = COALESCE(products.store_id, EXCLUDED.store_id)",
                    new
                    {
                        product.Id,
                        product.Name,
                        product.Description,
                        product.Price,
                        Images = product.Images,
                        product.Qty,
                        product.Category,
                        product.Sku,
                        TenantId = DefaultTenantId,
                        StoreId = DefaultStoreId,
                    });
            }
            else
            {
                productsUpserted += await connection.ExecuteAsync(@"
                    INSERT INTO products (id, name, description, price, images, available_quantity, category, sku, is_active, created_at, updated_at)
                    VALUES (@Id, @Name, @Description, @Price, @Images, @Qty, @Category, @Sku, TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
                    ON CONFLICT (sku) DO UPDATE SET
                        name = EXCLUDED.name,
                        description = EXCLUDED.description,
                        price = EXCLUDED.price,
                        images = EXCLUDED.images,
                        available_quantity = GREATEST(products.available_quantity, EXCLUDED.available_quantity),
                        category = EXCLUDED.category,
                        is_active = TRUE,
                        updated_at = CURRENT_TIMESTAMP",
                    new
                    {
                        product.Id,
                        product.Name,
                        product.Description,
                        product.Price,
                        Images = product.Images,
                        product.Qty,
                        product.Category,
                        product.Sku,
                    });
            }
        }

        var extraCoupons = new[]
        {
            new { Id = Guid.Parse("c3333333-3333-3333-3333-333333333333"), Code = "IOT15", DiscountType = "Percentage", DiscountValue = 15.00m, Min = 40.00m, Max = (decimal?)40.00m },
            new { Id = Guid.Parse("c4444444-4444-4444-4444-444444444444"), Code = "FREESHIP50", DiscountType = "FixedAmount", DiscountValue = 9.99m, Min = 50.00m, Max = (decimal?)9.99m },
            new { Id = Guid.Parse("c5555555-5555-5555-5555-555555555555"), Code = "INDIA100", DiscountType = "FixedAmount", DiscountValue = 12.00m, Min = 75.00m, Max = (decimal?)12.00m },
        };

        var couponsSeeded = 0;
        foreach (var coupon in extraCoupons)
        {
            if (hasCouponTenant)
            {
                couponsSeeded += await connection.ExecuteAsync(@"
                    INSERT INTO coupons (id, code, discount_type, discount_value, expiry_date, usage_limit, usage_count, is_active, min_purchase_amount, max_discount_amount, created_at, tenant_id)
                    VALUES (@Id, @Code, @DiscountType, @DiscountValue, @Expiry, 500, 0, TRUE, @Min, @Max, CURRENT_TIMESTAMP, @TenantId)
                    ON CONFLICT (code) DO NOTHING",
                    new
                    {
                        coupon.Id,
                        coupon.Code,
                        coupon.DiscountType,
                        coupon.DiscountValue,
                        Expiry = DateTime.UtcNow.AddMonths(6),
                        coupon.Min,
                        coupon.Max,
                        TenantId = DefaultTenantId,
                    });
            }
            else
            {
                couponsSeeded += await connection.ExecuteAsync(@"
                    INSERT INTO coupons (id, code, discount_type, discount_value, expiry_date, usage_limit, usage_count, is_active, min_purchase_amount, max_discount_amount, created_at)
                    VALUES (@Id, @Code, @DiscountType, @DiscountValue, @Expiry, 500, 0, TRUE, @Min, @Max, CURRENT_TIMESTAMP)
                    ON CONFLICT (code) DO NOTHING",
                    new
                    {
                        coupon.Id,
                        coupon.Code,
                        coupon.DiscountType,
                        coupon.DiscountValue,
                        Expiry = DateTime.UtcNow.AddMonths(6),
                        coupon.Min,
                        coupon.Max,
                    });
            }
        }

        var giftCardsSeeded = 0;
        if (await TableExistsAsync(connection, "gift_cards") && await TableExistsAsync(connection, "gift_card_ledger"))
        {
            var giftCards = new[]
            {
                new { Id = Guid.Parse("d1111111-1111-1111-1111-111111111111"), Code = "DEMO-GIFT-25", Amount = 25.00m },
                new { Id = Guid.Parse("d2222222-2222-2222-2222-222222222222"), Code = "DEMO-GIFT-50", Amount = 50.00m },
                new { Id = Guid.Parse("d3333333-3333-3333-3333-333333333333"), Code = "DEMO-GIFT-75", Amount = 75.00m },
                new { Id = Guid.Parse("d4444444-4444-4444-4444-444444444444"), Code = "DEMO-GIFT-100", Amount = 100.00m },
                new { Id = Guid.Parse("d5555555-5555-5555-5555-555555555555"), Code = "DEMO-GIFT-15", Amount = 15.00m },
            };

            foreach (var card in giftCards)
            {
                var inserted = await connection.ExecuteAsync(@"
                    INSERT INTO gift_cards (id, tenant_id, code, initial_balance, balance, currency, status, note, created_at, updated_at)
                    VALUES (@Id, @TenantId, @Code, @Amount, @Amount, 'USD', 'Active', 'Demo seed gift card', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
                    ON CONFLICT (tenant_id, code) DO NOTHING",
                    new { card.Id, TenantId = DefaultTenantId, card.Code, card.Amount });

                if (inserted > 0)
                {
                    giftCardsSeeded++;
                    await connection.ExecuteAsync(@"
                        INSERT INTO gift_card_ledger (tenant_id, gift_card_id, entry_type, amount, balance_after, note)
                        VALUES (@TenantId, @Id, 'Issue', @Amount, @Amount, 'Demo seed issue')",
                        new { TenantId = DefaultTenantId, card.Id, card.Amount });
                }
            }
        }

        var john = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var jane = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var bob = Guid.Parse("44444444-4444-4444-4444-444444444444");
        var alice = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var addrJohn = Guid.Parse("a1111111-1111-1111-1111-111111111111");
        var addrJane = Guid.Parse("a2222222-2222-2222-2222-222222222222");

        var demoOrders = new (Guid Id, string Code, Guid UserId, Guid? AddressId, string Status, int DaysAgo, (Guid ProductId, int Qty, decimal Price)[] Lines)[]
        {
            (Guid.Parse("00111111-1111-1111-1111-111111111111"), "DEMO-1001", john, addrJohn, "Delivered", 12, new[] { (demoProducts[0].Id, 2, demoProducts[0].Price), (demoProducts[1].Id, 1, demoProducts[1].Price) }),
            (Guid.Parse("00222222-2222-2222-2222-222222222222"), "DEMO-1002", jane, addrJane, "Shipped", 9, new[] { (demoProducts[4].Id, 1, demoProducts[4].Price), (demoProducts[5].Id, 1, demoProducts[5].Price) }),
            (Guid.Parse("00333333-3333-3333-3333-333333333333"), "DEMO-1003", demoUsers[0].Id, demoAddresses[0].Id, "Packed", 6, new[] { (demoProducts[6].Id, 1, demoProducts[6].Price) }),
            (Guid.Parse("00444444-4444-4444-4444-444444444444"), "DEMO-1004", demoUsers[1].Id, demoAddresses[1].Id, "Paid", 5, new[] { (demoProducts[2].Id, 2, demoProducts[2].Price) }),
            (Guid.Parse("00555555-5555-5555-5555-555555555555"), "DEMO-1005", demoUsers[2].Id, demoAddresses[2].Id, "Delivered", 4, new[] { (demoProducts[3].Id, 1, demoProducts[3].Price), (demoProducts[7].Id, 1, demoProducts[7].Price) }),
            (Guid.Parse("00666666-6666-6666-6666-666666666666"), "DEMO-1006", demoUsers[3].Id, demoAddresses[3].Id, "Pending", 3, new[] { (demoProducts[8].Id, 1, demoProducts[8].Price) }),
            (Guid.Parse("00777777-7777-7777-7777-777777777777"), "DEMO-1007", bob, addrJohn, "Shipped", 2, new[] { (demoProducts[0].Id, 1, demoProducts[0].Price), (demoProducts[3].Id, 1, demoProducts[3].Price) }),
            (Guid.Parse("00888888-8888-8888-8888-888888888888"), "DEMO-1008", alice, addrJane, "Paid", 2, new[] { (demoProducts[5].Id, 2, demoProducts[5].Price) }),
            (Guid.Parse("00999999-9999-9999-9999-999999999999"), "DEMO-1009", demoUsers[4].Id, demoAddresses[4].Id, "Delivered", 1, new[] { (demoProducts[1].Id, 3, demoProducts[1].Price) }),
            (Guid.Parse("00aaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), "DEMO-1010", demoUsers[5].Id, demoAddresses[5].Id, "Pending", 0, new[] { (demoProducts[4].Id, 1, demoProducts[4].Price), (demoProducts[6].Id, 1, demoProducts[6].Price) }),
        };

        var ordersSeeded = 0;
        var orderItemsSeeded = 0;
        var hasOrderTenant = await ColumnExistsAsync(connection, "orders", "tenant_id");

        foreach (var order in demoOrders)
        {
            var exists = await connection.QueryFirstOrDefaultAsync<bool>(
                "SELECT EXISTS (SELECT 1 FROM orders WHERE order_code = @Code)",
                new { order.Code });
            if (exists) continue;

            var total = order.Lines.Sum(l => l.Price * l.Qty);
            var createdAt = DateTime.UtcNow.AddDays(-order.DaysAgo);

            if (hasOrderTenant)
            {
                await connection.ExecuteAsync(@"
                    INSERT INTO orders (id, order_code, user_id, total_amount, status, shipping_address_id, tenant_id, store_id, created_at, updated_at)
                    VALUES (@Id, @Code, @UserId, @Total, @Status, @AddressId, @TenantId, @StoreId, @CreatedAt, @CreatedAt)",
                    new
                    {
                        order.Id,
                        order.Code,
                        order.UserId,
                        Total = total,
                        order.Status,
                        AddressId = order.AddressId,
                        TenantId = DefaultTenantId,
                        StoreId = DefaultStoreId,
                        CreatedAt = createdAt,
                    });
            }
            else
            {
                await connection.ExecuteAsync(@"
                    INSERT INTO orders (id, order_code, user_id, total_amount, status, shipping_address_id, created_at, updated_at)
                    VALUES (@Id, @Code, @UserId, @Total, @Status, @AddressId, @CreatedAt, @CreatedAt)",
                    new
                    {
                        order.Id,
                        order.Code,
                        order.UserId,
                        Total = total,
                        order.Status,
                        AddressId = order.AddressId,
                        CreatedAt = createdAt,
                    });
            }

            ordersSeeded++;
            var lineIdx = 0;
            foreach (var line in order.Lines)
            {
                lineIdx++;
                var orderIdParts = order.Id.ToString().Split('-');
                orderIdParts[4] = lineIdx.ToString("D12");
                var itemId = Guid.Parse(string.Join("-", orderIdParts));
                orderItemsSeeded += await connection.ExecuteAsync(@"
                    INSERT INTO order_items (id, order_id, product_id, quantity, price, created_at)
                    VALUES (@Id, @OrderId, @ProductId, @Qty, @Price, @CreatedAt)
                    ON CONFLICT (id) DO NOTHING",
                    new
                    {
                        Id = itemId,
                        OrderId = order.Id,
                        line.ProductId,
                        Qty = line.Qty,
                        line.Price,
                        CreatedAt = createdAt,
                    });
            }
        }

        Console.WriteLine($"✓ Demo marketplace: +{usersSeeded} users, +{addressesSeeded} addresses, {productsUpserted} product upserts, +{couponsSeeded} coupons, {giftCardsSeeded} gift cards, +{ordersSeeded} orders ({orderItemsSeeded} line items)");
    }
}

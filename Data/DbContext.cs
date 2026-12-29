using System.Data;
using Npgsql;
using Dapper;
using ECommerce.Models;
using ECommerce.Utils;
using Microsoft.Extensions.Configuration;
using Serilog;

namespace ECommerce.Data;

public interface IDbContext
{
    IDbConnection Connection { get; }
    Task InitializeDatabaseAsync();
    Task RunMigrationsOnlyAsync();
}

public class DbContext : IDbContext
{
    private readonly string _connectionString;
    private readonly string _migrationConnectionString;

    public DbContext(IDbConnection connection, IConfiguration configuration)
    {
        Connection = connection;
        _connectionString = connection.ConnectionString ?? string.Empty;
        // Owner/superuser for CREATE ROLE + FORCE RLS; runtime uses storepilot_app (DefaultConnection).
        _migrationConnectionString =
            configuration.GetConnectionString("MigrationConnection")
            ?? _connectionString;
    }

    public IDbConnection Connection { get; private set; }

    public async Task InitializeDatabaseAsync()
    {
        var csBuilder = new NpgsqlConnectionStringBuilder(_migrationConnectionString);
        var managedHost = DatabaseConnectionConfiguration.IsManagedPostgresHost(csBuilder.Host);

        using var connection = new NpgsqlConnection(_migrationConnectionString);
        await connection.OpenAsync();

        // Neon/Render/etc.: database already exists; connecting to "postgres" via pooler often fails.
        if (!managedHost)
        {
            await EnsureDatabaseExistsAsync(csBuilder);
            if (connection.State == ConnectionState.Open)
            {
                await connection.CloseAsync();
            }

            await connection.OpenAsync();
        }

        await ExecuteSchemaAsync(connection);
        await RunMigrationsAsync(connection);
    }

    private async Task EnsureDatabaseExistsAsync(NpgsqlConnectionStringBuilder csBuilder)
    {
        var dbName = csBuilder.Database;
        if (string.IsNullOrWhiteSpace(dbName))
        {
            return;
        }

        csBuilder.Database = "postgres";
        using var masterConnection = new NpgsqlConnection(csBuilder.ConnectionString);
        await masterConnection.OpenAsync();

        var dbExists = await masterConnection.QueryFirstOrDefaultAsync<int>(
            "SELECT 1 FROM pg_database WHERE datname = @dbName",
            new { dbName });

        if (dbExists == 0)
        {
            await masterConnection.ExecuteAsync($"CREATE DATABASE \"{dbName}\"");
        }
    }

    public async Task RunMigrationsOnlyAsync()
    {
        using var connection = new NpgsqlConnection(_migrationConnectionString);
        await connection.OpenAsync();
        await RunMigrationsAsync(connection);
    }

    private async Task ExecuteSchemaAsync(IDbConnection connection)
    {
        // Read and execute schema SQL file
        var schemaPath = Path.Combine(AppContext.BaseDirectory, "Data", "PostgreSQL", "schema.sql");
        
        if (File.Exists(schemaPath))
        {
            var schemaSql = await File.ReadAllTextAsync(schemaPath);
            // Split by semicolons and execute each statement
            var statements = schemaSql.Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim());

            foreach (var statement in statements)
            {
                if (!string.IsNullOrWhiteSpace(statement) && !statement.StartsWith("--"))
                {
                    try
                    {
                        await connection.ExecuteAsync(statement);
                    }
                    catch (Exception ex)
                    {
                        // Log error but continue (table might already exist)
                        Log.Warning(ex, "Schema execution warning: {Message}", ex.Message);
                    }
                }
            }
        }
        else
        {
            // Fallback: Create tables programmatically if schema file doesn't exist
            await CreateTablesAsync(connection);
        }
    }

    private async Task CreateTablesAsync(IDbConnection connection)
    {
        // Enable UUID extension
        await connection.ExecuteAsync("CREATE EXTENSION IF NOT EXISTS \"uuid-ossp\"");

        // Users table
        await connection.ExecuteAsync(@"
            CREATE TABLE IF NOT EXISTS users (
                id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
                name VARCHAR(255) NOT NULL,
                email VARCHAR(255) NOT NULL UNIQUE,
                password VARCHAR(255),
                role VARCHAR(50) NOT NULL DEFAULT 'Customer' CHECK (role IN ('Customer', 'Admin')),
                cancellation_count INTEGER NOT NULL DEFAULT 0,
                order_blocked_until TIMESTAMP WITH TIME ZONE,
                provider VARCHAR(50),
                provider_id VARCHAR(255),
                phone_number VARCHAR(30),
                created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                updated_at TIMESTAMP WITH TIME ZONE,
                CONSTRAINT unique_provider_user UNIQUE (provider, provider_id)
            )");

        // Products table
        await connection.ExecuteAsync(@"
            CREATE TABLE IF NOT EXISTS products (
                id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
                name VARCHAR(255) NOT NULL,
                description TEXT,
                price DECIMAL(18, 2) NOT NULL CHECK (price >= 0),
                sale_price DECIMAL(18, 2) CHECK (sale_price >= 0 AND (sale_price IS NULL OR sale_price < price)),
                images TEXT[] DEFAULT ARRAY[]::TEXT[],
                available_quantity INTEGER NOT NULL DEFAULT 0 CHECK (available_quantity >= 0),
                category VARCHAR(100),
                brand VARCHAR(100),
                sku VARCHAR(100) UNIQUE,
                is_active BOOLEAN DEFAULT TRUE,
                created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
            )");

        // Addresses table (user_id null for guest checkout shipping)
        await connection.ExecuteAsync(@"
            CREATE TABLE IF NOT EXISTS addresses (
                id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
                user_id UUID,
                address_line1 VARCHAR(255) NOT NULL,
                address_line2 VARCHAR(255),
                city VARCHAR(100) NOT NULL,
                state VARCHAR(100) NOT NULL,
                postal_code VARCHAR(20) NOT NULL,
                country VARCHAR(100) NOT NULL DEFAULT 'United States',
                phone VARCHAR(30),
                is_default BOOLEAN DEFAULT FALSE,
                created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                updated_at TIMESTAMP WITH TIME ZONE,
                CONSTRAINT fk_addresses_user FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
            )");

        // Cart Items table
        await connection.ExecuteAsync(@"
            CREATE TABLE IF NOT EXISTS cart_items (
                id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
                user_id UUID NOT NULL,
                product_id UUID NOT NULL,
                quantity INTEGER NOT NULL CHECK (quantity > 0),
                created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                updated_at TIMESTAMP WITH TIME ZONE,
                CONSTRAINT fk_cart_items_user FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE,
                CONSTRAINT fk_cart_items_product FOREIGN KEY (product_id) REFERENCES products(id) ON DELETE CASCADE,
                CONSTRAINT uq_cart_user_product UNIQUE (user_id, product_id)
            )");

        // Coupons table
        await connection.ExecuteAsync(@"
            CREATE TABLE IF NOT EXISTS coupons (
                id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
                code VARCHAR(50) NOT NULL UNIQUE,
                discount_type VARCHAR(50) NOT NULL CHECK (discount_type IN ('Percentage', 'FixedAmount')),
                discount_value DECIMAL(18, 2) NOT NULL CHECK (discount_value > 0),
                expiry_date TIMESTAMP WITH TIME ZONE,
                usage_limit INTEGER,
                usage_count INTEGER DEFAULT 0 CHECK (usage_count >= 0),
                is_active BOOLEAN DEFAULT TRUE,
                min_purchase_amount DECIMAL(18, 2) DEFAULT 0 CHECK (min_purchase_amount >= 0),
                max_discount_amount DECIMAL(18, 2),
                created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
            )");

        // Orders table
        await connection.ExecuteAsync(@"
            CREATE TABLE IF NOT EXISTS orders (
                id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
                order_code VARCHAR(20) NOT NULL UNIQUE,
                user_id UUID,
                guest_email VARCHAR(255),
                guest_name VARCHAR(255),
                total_amount DECIMAL(18, 2) NOT NULL CHECK (total_amount >= 0),
                status VARCHAR(50) NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending', 'Paid', 'Packed', 'Shipped', 'Delivered', 'Cancelled')),
                coupon_id UUID,
                shipping_address_id UUID,
                stripe_payment_intent_id VARCHAR(255),
                tracking_number VARCHAR(100),
                tracking_url VARCHAR(500),
                notes TEXT,
                cancellation_reason TEXT,
                created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                updated_at TIMESTAMP WITH TIME ZONE,
                CONSTRAINT fk_orders_user FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE SET NULL,
                CONSTRAINT fk_orders_coupon FOREIGN KEY (coupon_id) REFERENCES coupons(id) ON DELETE SET NULL,
                CONSTRAINT fk_orders_address FOREIGN KEY (shipping_address_id) REFERENCES addresses(id) ON DELETE SET NULL
            )");

        // OrderItems table
        await connection.ExecuteAsync(@"
            CREATE TABLE IF NOT EXISTS order_items (
                id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
                order_id UUID NOT NULL,
                product_id UUID NOT NULL,
                quantity INTEGER NOT NULL CHECK (quantity > 0),
                price DECIMAL(18, 2) NOT NULL CHECK (price >= 0),
                created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                CONSTRAINT fk_order_items_order FOREIGN KEY (order_id) REFERENCES orders(id) ON DELETE CASCADE,
                CONSTRAINT fk_order_items_product FOREIGN KEY (product_id) REFERENCES products(id) ON DELETE RESTRICT
            )");

        // Payments table
        await connection.ExecuteAsync(@"
            CREATE TABLE IF NOT EXISTS payments (
                id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
                order_id UUID NOT NULL,
                stripe_payment_id VARCHAR(255) NOT NULL UNIQUE,
                amount DECIMAL(18, 2) NOT NULL CHECK (amount >= 0),
                status VARCHAR(50) NOT NULL CHECK (status IN ('Pending', 'Processing', 'Completed', 'Failed', 'Refunded')),
                payment_method VARCHAR(50),
                currency VARCHAR(10) DEFAULT 'USD',
                created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                updated_at TIMESTAMP WITH TIME ZONE,
                CONSTRAINT fk_payments_order FOREIGN KEY (order_id) REFERENCES orders(id) ON DELETE RESTRICT
            )");

        // Slideshow table
        await connection.ExecuteAsync(@"
            CREATE TABLE IF NOT EXISTS slideshow (
                id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
                image_url TEXT NOT NULL,
                alt VARCHAR(255) NOT NULL,
                title VARCHAR(255),
                subtitle TEXT,
                cta_text VARCHAR(100),
                cta_link VARCHAR(500),
                ""order"" INTEGER NOT NULL DEFAULT 0,
                is_active BOOLEAN DEFAULT TRUE,
                created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                updated_at TIMESTAMP WITH TIME ZONE
            )");

        // Create indexes
        await CreateIndexesAsync(connection);
    }

    private async Task RunMigrationsAsync(IDbConnection connection)
    {
        // Migration: Add cancellation tracking fields
        try
        {
            // FORCE RLS applies to table owner too — allow migrations/seeds to proceed.
            await connection.ExecuteAsync("SELECT set_config('app.bypass_rls', 'on', false);");

            // Add cancellation_count to users table if it doesn't exist
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'users' AND column_name = 'cancellation_count'
                    ) THEN
                        ALTER TABLE users ADD COLUMN cancellation_count INTEGER NOT NULL DEFAULT 0;
                    END IF;
                END $$;");

            // Add order_blocked_until to users table if it doesn't exist
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'users' AND column_name = 'order_blocked_until'
                    ) THEN
                        ALTER TABLE users ADD COLUMN order_blocked_until TIMESTAMP WITH TIME ZONE;
                    END IF;
                END $$;");

            // Add cancellation_reason to orders table if it doesn't exist
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'orders' AND column_name = 'cancellation_reason'
                    ) THEN
                        ALTER TABLE orders ADD COLUMN cancellation_reason TEXT;
                    END IF;
                END $$;");

            // Migration: Add social login fields
            // Make password nullable for social login users
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'users' AND column_name = 'password' AND is_nullable = 'NO'
                    ) THEN
                        ALTER TABLE users ALTER COLUMN password DROP NOT NULL;
                    END IF;
                END $$;");

            // Add provider column if it doesn't exist
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'users' AND column_name = 'provider'
                    ) THEN
                        ALTER TABLE users ADD COLUMN provider VARCHAR(50);
                    END IF;
                END $$;");

            // Add provider_id column if it doesn't exist
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'users' AND column_name = 'provider_id'
                    ) THEN
                        ALTER TABLE users ADD COLUMN provider_id VARCHAR(255);
                    END IF;
                END $$;");

            // Migration: Add sale_price to products table
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'products' AND column_name = 'sale_price'
                    ) THEN
                        ALTER TABLE products ADD COLUMN sale_price DECIMAL(18, 2) 
                        CHECK (sale_price >= 0 AND (sale_price IS NULL OR sale_price < price));
                    END IF;
                END $$;");

            // Migration: Add brand to products (PLP facets / PDP)
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = 'products' AND column_name = 'brand'
                    ) THEN
                        ALTER TABLE products ADD COLUMN brand VARCHAR(100);
                    END IF;
                END $$;");
            await connection.ExecuteAsync(@"
                CREATE INDEX IF NOT EXISTS idx_products_brand
                ON products (tenant_id, store_id, lower(brand))
                WHERE brand IS NOT NULL AND brand <> '';");

            // Add unique constraint on provider + provider_id if it doesn't exist
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM pg_constraint 
                        WHERE conname = 'unique_provider_user'
                    ) THEN
                        ALTER TABLE users ADD CONSTRAINT unique_provider_user UNIQUE (provider, provider_id);
                    END IF;
                END $$;");

            // Migration: Add colors and sizes arrays to products table
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'products' AND column_name = 'colors'
                    ) THEN
                        ALTER TABLE products ADD COLUMN colors TEXT[] DEFAULT ARRAY[]::TEXT[];
                    END IF;
                END $$;");

            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'products' AND column_name = 'sizes'
                    ) THEN
                        ALTER TABLE products ADD COLUMN sizes INTEGER[] DEFAULT ARRAY[]::INTEGER[];
                    END IF;
                END $$;");

            // Migration: Add selected_color and selected_size to cart_items
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'cart_items' AND column_name = 'selected_color'
                    ) THEN
                        ALTER TABLE cart_items ADD COLUMN selected_color VARCHAR(50);
                    END IF;
                END $$;");

            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'cart_items' AND column_name = 'selected_size'
                    ) THEN
                        ALTER TABLE cart_items ADD COLUMN selected_size INTEGER;
                    END IF;
                END $$;");

            // Migration: Add selected_color and selected_size to order_items
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'order_items' AND column_name = 'selected_color'
                    ) THEN
                        ALTER TABLE order_items ADD COLUMN selected_color VARCHAR(50);
                    END IF;
                END $$;");

            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'order_items' AND column_name = 'selected_size'
                    ) THEN
                        ALTER TABLE order_items ADD COLUMN selected_size INTEGER;
                    END IF;
                END $$;");

            // Migration: Add phone to addresses table
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'addresses' AND column_name = 'phone'
                    ) THEN
                        ALTER TABLE addresses ADD COLUMN phone VARCHAR(30);
                    END IF;
                END $$;");

            // Migration: Add phone_number to users table
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns 
                        WHERE table_name = 'users' AND column_name = 'phone_number'
                    ) THEN
                        ALTER TABLE users ADD COLUMN phone_number VARCHAR(30);
                    END IF;
                END $$;");

            await connection.ExecuteAsync(@"
                CREATE TABLE IF NOT EXISTS stripe_webhook_events (
                    id VARCHAR(255) PRIMARY KEY,
                    event_type VARCHAR(120) NOT NULL,
                    received_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );");
            await connection.ExecuteAsync(
                "CREATE INDEX IF NOT EXISTS idx_stripe_webhook_events_received_at ON stripe_webhook_events (received_at);");

            await connection.ExecuteAsync(@"
                CREATE TABLE IF NOT EXISTS stripe_checkout_pending (
                    payment_intent_id VARCHAR(255) PRIMARY KEY,
                    payload_json TEXT NOT NULL,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );");
            await connection.ExecuteAsync(
                "CREATE INDEX IF NOT EXISTS idx_stripe_checkout_pending_created_at ON stripe_checkout_pending (created_at);");

            await connection.ExecuteAsync(@"
                CREATE TABLE IF NOT EXISTS stripe_hosted_checkout_pending (
                    session_id VARCHAR(255) PRIMARY KEY,
                    payload_json TEXT NOT NULL,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );");
            await connection.ExecuteAsync(
                "CREATE INDEX IF NOT EXISTS idx_stripe_hosted_checkout_pending_created_at ON stripe_hosted_checkout_pending (created_at);");

            await connection.ExecuteAsync(@"
                CREATE TABLE IF NOT EXISTS exception_logs (
                    id UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
                    severity VARCHAR(20) NOT NULL DEFAULT 'Error',
                    exception_type VARCHAR(500) NOT NULL,
                    message TEXT NOT NULL,
                    stack_trace TEXT,
                    source VARCHAR(200) NOT NULL,
                    http_method VARCHAR(10),
                    request_path VARCHAR(2000),
                    status_code INTEGER,
                    correlation_id VARCHAR(64),
                    user_id UUID,
                    client_ip VARCHAR(45),
                    additional_data JSONB,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );");
            await connection.ExecuteAsync(
                "CREATE INDEX IF NOT EXISTS idx_exception_logs_created_at ON exception_logs (created_at DESC);");
            await connection.ExecuteAsync(
                "CREATE INDEX IF NOT EXISTS idx_exception_logs_severity ON exception_logs (severity);");
            await connection.ExecuteAsync(
                "CREATE INDEX IF NOT EXISTS idx_exception_logs_correlation_id ON exception_logs (correlation_id) WHERE correlation_id IS NOT NULL;");

            await connection.ExecuteAsync(@"
                ALTER TABLE products ADD COLUMN IF NOT EXISTS is_new_arrival BOOLEAN NOT NULL DEFAULT FALSE;
                ALTER TABLE products ADD COLUMN IF NOT EXISTS is_best_seller BOOLEAN NOT NULL DEFAULT FALSE;
                ALTER TABLE products ADD COLUMN IF NOT EXISTS is_featured BOOLEAN NOT NULL DEFAULT FALSE;");

            await connection.ExecuteAsync(@"
                CREATE UNIQUE INDEX IF NOT EXISTS uq_orders_stripe_payment_intent_id
                ON orders (stripe_payment_intent_id)
                WHERE stripe_payment_intent_id IS NOT NULL;");

            // Migration: color_images + customization_type on products
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = 'products' AND column_name = 'color_images'
                    ) THEN
                        ALTER TABLE products ADD COLUMN color_images JSONB NOT NULL DEFAULT '{}'::jsonb;
                    END IF;
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = 'products' AND column_name = 'color_hex'
                    ) THEN
                        ALTER TABLE products ADD COLUMN color_hex JSONB NOT NULL DEFAULT '{}'::jsonb;
                    END IF;
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = 'products' AND column_name = 'customization_type'
                    ) THEN
                        ALTER TABLE products ADD COLUMN customization_type VARCHAR(50);
                    END IF;
                END $$;");

            // Migration: wristband customization on cart_items / order_items
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = 'cart_items' AND column_name = 'custom_number'
                    ) THEN
                        ALTER TABLE cart_items ADD COLUMN custom_number VARCHAR(20);
                    END IF;
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = 'cart_items' AND column_name = 'writing_color'
                    ) THEN
                        ALTER TABLE cart_items ADD COLUMN writing_color VARCHAR(50);
                    END IF;
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = 'order_items' AND column_name = 'custom_number'
                    ) THEN
                        ALTER TABLE order_items ADD COLUMN custom_number VARCHAR(20);
                    END IF;
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = 'order_items' AND column_name = 'writing_color'
                    ) THEN
                        ALTER TABLE order_items ADD COLUMN writing_color VARCHAR(50);
                    END IF;
                END $$;");

            // Allow multiple cart lines per product (color / customization variants)
            await connection.ExecuteAsync(@"
                ALTER TABLE cart_items DROP CONSTRAINT IF EXISTS uq_cart_user_product;");

            // Guest checkout addresses (no user account)
            await connection.ExecuteAsync(@"
                ALTER TABLE addresses ALTER COLUMN user_id DROP NOT NULL;");

            // Guest name on orders for admin fulfillment
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = 'orders' AND column_name = 'guest_name'
                    ) THEN
                        ALTER TABLE orders ADD COLUMN guest_name VARCHAR(255);
                    END IF;
                END $$;");

            await connection.ExecuteAsync(@"
                ALTER TABLE orders ADD COLUMN IF NOT EXISTS shipping_latitude DECIMAL(10, 7);
                ALTER TABLE orders ADD COLUMN IF NOT EXISTS shipping_longitude DECIMAL(10, 7);
                ALTER TABLE orders ADD COLUMN IF NOT EXISTS checkout_latitude DECIMAL(10, 7);
                ALTER TABLE orders ADD COLUMN IF NOT EXISTS checkout_longitude DECIMAL(10, 7);
                ALTER TABLE orders ADD COLUMN IF NOT EXISTS checkout_location_at TIMESTAMPTZ;
                ALTER TABLE orders ADD COLUMN IF NOT EXISTS shipping_geocoded_at TIMESTAMPTZ;
                ALTER TABLE orders ADD COLUMN IF NOT EXISTS location_distance_km DECIMAL(10, 2);
                ALTER TABLE orders ADD COLUMN IF NOT EXISTS location_mismatch_flag BOOLEAN NOT NULL DEFAULT FALSE;
                ALTER TABLE addresses ADD COLUMN IF NOT EXISTS latitude DECIMAL(10, 7);
                ALTER TABLE addresses ADD COLUMN IF NOT EXISTS longitude DECIMAL(10, 7);
                ALTER TABLE addresses ADD COLUMN IF NOT EXISTS geocoded_at TIMESTAMPTZ;");

            await connection.ExecuteAsync(@"
                ALTER TABLE products ADD COLUMN IF NOT EXISTS color_surcharge DECIMAL(18, 2) NOT NULL DEFAULT 0;
                ALTER TABLE products ADD COLUMN IF NOT EXISTS no_surcharge_colors TEXT[] DEFAULT ARRAY[]::TEXT[];
                ALTER TABLE products ADD COLUMN IF NOT EXISTS customization_policy TEXT;
                ALTER TABLE products ADD COLUMN IF NOT EXISTS image_object_position VARCHAR(50);
                ALTER TABLE products ADD COLUMN IF NOT EXISTS slug VARCHAR(120);");

            await connection.ExecuteAsync(@"
                CREATE UNIQUE INDEX IF NOT EXISTS idx_products_slug ON products(slug)
                WHERE slug IS NOT NULL AND trim(slug) <> '';");

            // Catalog depth: cost, shipping dimensions, SEO overrides, scheduled publishing, variants
            await connection.ExecuteAsync(@"
                ALTER TABLE products ADD COLUMN IF NOT EXISTS cost_price DECIMAL(18, 2);
                ALTER TABLE products ADD COLUMN IF NOT EXISTS weight_kg DECIMAL(10, 3);
                ALTER TABLE products ADD COLUMN IF NOT EXISTS length_cm DECIMAL(10, 2);
                ALTER TABLE products ADD COLUMN IF NOT EXISTS width_cm DECIMAL(10, 2);
                ALTER TABLE products ADD COLUMN IF NOT EXISTS height_cm DECIMAL(10, 2);
                ALTER TABLE products ADD COLUMN IF NOT EXISTS seo_title VARCHAR(160);
                ALTER TABLE products ADD COLUMN IF NOT EXISTS seo_description VARCHAR(320);
                ALTER TABLE products ADD COLUMN IF NOT EXISTS publish_at TIMESTAMPTZ;
                ALTER TABLE products ADD COLUMN IF NOT EXISTS variants JSONB NOT NULL DEFAULT '[]'::jsonb;
                ALTER TABLE products ADD COLUMN IF NOT EXISTS barcode VARCHAR(64);");

            await connection.ExecuteAsync(@"
                CREATE UNIQUE INDEX IF NOT EXISTS idx_products_barcode
                ON products (tenant_id, store_id, lower(barcode))
                WHERE barcode IS NOT NULL AND trim(barcode) <> '';");

            await connection.ExecuteAsync(@"
                ALTER TABLE products ADD COLUMN IF NOT EXISTS subcategory VARCHAR(100);
                CREATE TABLE IF NOT EXISTS store_categories (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    store_id UUID NOT NULL REFERENCES stores(id) ON DELETE CASCADE,
                    parent_id UUID REFERENCES store_categories(id) ON DELETE CASCADE,
                    name VARCHAR(100) NOT NULL,
                    is_enabled BOOLEAN NOT NULL DEFAULT TRUE,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE UNIQUE INDEX IF NOT EXISTS idx_store_categories_unique_name
                    ON store_categories (
                        tenant_id,
                        store_id,
                        COALESCE(parent_id, '00000000-0000-0000-0000-000000000000'::uuid),
                        lower(btrim(name))
                    );
                CREATE INDEX IF NOT EXISTS idx_store_categories_store
                    ON store_categories (tenant_id, store_id, parent_id);");

            await connection.ExecuteAsync(@"
                INSERT INTO store_categories (tenant_id, store_id, parent_id, name, is_enabled, sort_order)
                SELECT p.tenant_id, p.store_id, NULL, MIN(BTRIM(p.category)), TRUE, 0
                FROM products p
                WHERE p.tenant_id IS NOT NULL
                  AND p.store_id IS NOT NULL
                  AND p.category IS NOT NULL
                  AND BTRIM(p.category) <> ''
                  AND NOT EXISTS (
                      SELECT 1 FROM store_categories c
                      WHERE c.tenant_id = p.tenant_id
                        AND c.store_id = p.store_id
                        AND c.parent_id IS NULL
                        AND LOWER(BTRIM(c.name)) = LOWER(BTRIM(p.category))
                  )
                GROUP BY p.tenant_id, p.store_id, LOWER(BTRIM(p.category));");

            // Stock history: every change to available_quantity is recorded with the reason set by the caller
            await connection.ExecuteAsync(@"
                CREATE TABLE IF NOT EXISTS product_stock_events (
                    id BIGSERIAL PRIMARY KEY,
                    product_id UUID NOT NULL REFERENCES products(id) ON DELETE CASCADE,
                    tenant_id UUID NOT NULL,
                    previous_quantity INTEGER NOT NULL,
                    new_quantity INTEGER NOT NULL,
                    delta INTEGER NOT NULL,
                    reason VARCHAR(40) NOT NULL DEFAULT 'system',
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS idx_product_stock_events_product
                    ON product_stock_events (product_id, created_at DESC);

                CREATE OR REPLACE FUNCTION log_product_stock_change() RETURNS trigger AS $$
                BEGIN
                    IF NEW.available_quantity IS DISTINCT FROM OLD.available_quantity THEN
                        INSERT INTO product_stock_events (product_id, tenant_id, previous_quantity, new_quantity, delta, reason)
                        VALUES (
                            NEW.id,
                            NEW.tenant_id,
                            OLD.available_quantity,
                            NEW.available_quantity,
                            NEW.available_quantity - OLD.available_quantity,
                            COALESCE(NULLIF(current_setting('app.stock_reason', true), ''), 'system')
                        );
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;

                DROP TRIGGER IF EXISTS trg_products_stock_history ON products;
                CREATE TRIGGER trg_products_stock_history
                    AFTER UPDATE OF available_quantity ON products
                    FOR EACH ROW EXECUTE FUNCTION log_product_stock_change();");

            // Apparel sizes as text (XS, S, M, L, XL) and cart/order size columns
            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = 'products' AND column_name = 'sizes'
                          AND udt_name = '_int4'
                    ) THEN
                ALTER TABLE products ALTER COLUMN sizes TYPE TEXT[]
                    USING ARRAY[]::TEXT[];
                    END IF;
                END $$;");

            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = 'cart_items' AND column_name = 'selected_size'
                          AND data_type = 'integer'
                    ) THEN
                        ALTER TABLE cart_items ALTER COLUMN selected_size TYPE VARCHAR(20)
                            USING selected_size::text;
                    END IF;
                END $$;");

            await connection.ExecuteAsync(@"
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = 'order_items' AND column_name = 'selected_size'
                          AND data_type = 'integer'
                    ) THEN
                        ALTER TABLE order_items ALTER COLUMN selected_size TYPE VARCHAR(20)
                            USING selected_size::text;
                    END IF;
                END $$;");

            // Multi-tenant store_settings uses PRIMARY KEY (tenant_id, key). Bootstrap only the table shape here;
            // seed defaults are applied per-tenant elsewhere (avoid ON CONFLICT (key) which breaks migrations).
            await connection.ExecuteAsync(@"
                CREATE TABLE IF NOT EXISTS store_settings (
                    key VARCHAR(100) NOT NULL,
                    value TEXT NOT NULL,
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                DO $$ BEGIN
                    -- Legacy single-tenant PK may already exist; ignore.
                    IF NOT EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_name = 'store_settings' AND column_name = 'tenant_id'
                    ) AND NOT EXISTS (
                        SELECT 1 FROM pg_constraint WHERE conname = 'store_settings_pkey'
                    ) THEN
                        ALTER TABLE store_settings ADD PRIMARY KEY (key);
                    END IF;
                END $$;

                CREATE TABLE IF NOT EXISTS countries (
                    code CHAR(2) PRIMARY KEY,
                    name VARCHAR(100) NOT NULL
                );

                UPDATE addresses SET country = 'US'
                WHERE country ILIKE '%united states%'
                   OR UPPER(TRIM(country)) IN ('US', 'USA', 'U.S.', 'U.S.A.');

                UPDATE addresses SET country = UPPER(TRIM(country))
                WHERE LENGTH(TRIM(country)) = 2;

                CREATE TABLE IF NOT EXISTS password_reset_tokens (
                    token VARCHAR(128) PRIMARY KEY,
                    user_id UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    expires_at TIMESTAMP WITH TIME ZONE NOT NULL,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
                );

                CREATE INDEX IF NOT EXISTS idx_password_reset_tokens_user_id
                    ON password_reset_tokens(user_id);

                CREATE INDEX IF NOT EXISTS idx_password_reset_tokens_expires_at
                    ON password_reset_tokens(expires_at);

                CREATE TABLE IF NOT EXISTS refresh_tokens (
                    token_hash VARCHAR(128) PRIMARY KEY,
                    user_id UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    expires_at TIMESTAMP WITH TIME ZONE NOT NULL,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
                );

                CREATE UNIQUE INDEX IF NOT EXISTS idx_refresh_tokens_user_id
                    ON refresh_tokens(user_id);

                CREATE INDEX IF NOT EXISTS idx_refresh_tokens_expires_at
                    ON refresh_tokens(expires_at);");

            // StorePilot multi-tenant foundation (expand: tables + nullable ownership columns + Default Tenant seed)
            await connection.ExecuteAsync(@"
                CREATE EXTENSION IF NOT EXISTS pgcrypto;

                CREATE TABLE IF NOT EXISTS tenants (
                    id UUID PRIMARY KEY,
                    name VARCHAR(200) NOT NULL,
                    slug VARCHAR(100) NOT NULL,
                    status VARCHAR(40) NOT NULL DEFAULT 'Active',
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE
                );
                CREATE UNIQUE INDEX IF NOT EXISTS idx_tenants_slug ON tenants(slug);

                CREATE TABLE IF NOT EXISTS stores (
                    id UUID PRIMARY KEY,
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    name VARCHAR(200) NOT NULL,
                    slug VARCHAR(100) NOT NULL,
                    status VARCHAR(40) NOT NULL DEFAULT 'Published',
                    theme_id VARCHAR(100),
                    logo_url TEXT,
                    primary_color VARCHAR(32),
                    secondary_color VARCHAR(32),
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE
                );
                CREATE UNIQUE INDEX IF NOT EXISTS idx_stores_tenant_slug ON stores(tenant_id, slug);

                CREATE TABLE IF NOT EXISTS tenant_memberships (
                    id UUID PRIMARY KEY,
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    user_id UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    role VARCHAR(40) NOT NULL DEFAULT 'Owner',
                    status VARCHAR(40) NOT NULL DEFAULT 'Active',
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE,
                    UNIQUE (tenant_id, user_id)
                );
                CREATE INDEX IF NOT EXISTS idx_tenant_memberships_user ON tenant_memberships(user_id);

                CREATE TABLE IF NOT EXISTS tenant_invites (
                    id UUID PRIMARY KEY,
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    email VARCHAR(320) NOT NULL,
                    role VARCHAR(40) NOT NULL DEFAULT 'Admin',
                    token_hash VARCHAR(128) NOT NULL,
                    status VARCHAR(40) NOT NULL DEFAULT 'Pending',
                    expires_at TIMESTAMP WITH TIME ZONE NOT NULL,
                    invited_by UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    accepted_at TIMESTAMP WITH TIME ZONE
                );
                CREATE INDEX IF NOT EXISTS idx_tenant_invites_tenant ON tenant_invites(tenant_id);
                CREATE INDEX IF NOT EXISTS idx_tenant_invites_email ON tenant_invites(tenant_id, lower(email));
                CREATE UNIQUE INDEX IF NOT EXISTS idx_tenant_invites_token_hash ON tenant_invites(token_hash);

                CREATE TABLE IF NOT EXISTS store_domains (
                    id UUID PRIMARY KEY,
                    store_id UUID NOT NULL REFERENCES stores(id) ON DELETE CASCADE,
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    hostname VARCHAR(253) NOT NULL,
                    domain_type VARCHAR(40) NOT NULL DEFAULT 'PlatformSubdomain',
                    verification_status VARCHAR(40) NOT NULL DEFAULT 'Verified',
                    verification_token VARCHAR(64),
                    is_primary BOOLEAN NOT NULL DEFAULT FALSE,
                    status VARCHAR(40) NOT NULL DEFAULT 'Active',
                    verified_at TIMESTAMP WITH TIME ZONE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE
                );
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'store_domains')
                       AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'store_domains' AND column_name = 'verification_token') THEN
                        ALTER TABLE store_domains ADD COLUMN verification_token VARCHAR(64);
                    END IF;
                END $$;
                CREATE UNIQUE INDEX IF NOT EXISTS idx_store_domains_hostname ON store_domains(hostname);
                CREATE UNIQUE INDEX IF NOT EXISTS idx_store_domains_one_primary
                    ON store_domains(store_id) WHERE is_primary = TRUE AND status = 'Active';

                CREATE TABLE IF NOT EXISTS onboarding_progress (
                    tenant_id UUID PRIMARY KEY REFERENCES tenants(id) ON DELETE CASCADE,
                    step VARCHAR(60) NOT NULL DEFAULT 'Published',
                    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
                );

                CREATE TABLE IF NOT EXISTS store_themes (
                    id VARCHAR(64) PRIMARY KEY,
                    name VARCHAR(120) NOT NULL,
                    primary_color VARCHAR(32) NOT NULL,
                    secondary_color VARCHAR(32) NOT NULL,
                    is_active BOOLEAN NOT NULL DEFAULT TRUE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE
                );

                INSERT INTO store_themes (id, name, primary_color, secondary_color, is_active, created_at)
                VALUES
                    ('default', 'Classic Red', '#DC2626', '#5A5D68', TRUE, CURRENT_TIMESTAMP),
                    ('ocean', 'Ocean', '#0EA5E9', '#0F172A', TRUE, CURRENT_TIMESTAMP),
                    ('forest', 'Forest', '#16A34A', '#14532D', TRUE, CURRENT_TIMESTAMP),
                    ('slate', 'Slate', '#334155', '#94A3B8', TRUE, CURRENT_TIMESTAMP),
                    ('teal', 'StorePilot Teal', '#0F766E', '#5A5D68', TRUE, CURRENT_TIMESTAMP)
                ON CONFLICT (id) DO NOTHING;

                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'store_domains')
                       AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'store_domains' AND column_name = 'tls_status') THEN
                        ALTER TABLE store_domains ADD COLUMN tls_status VARCHAR(40) NOT NULL DEFAULT 'NotRequired';
                        UPDATE store_domains
                        SET tls_status = CASE
                            WHEN domain_type = 'CustomDomain' AND verification_status = 'Verified' THEN 'Pending'
                            ELSE 'NotRequired'
                        END;
                    END IF;
                END $$;

                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'products')
                       AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'products' AND column_name = 'tenant_id') THEN
                        ALTER TABLE products ADD COLUMN tenant_id UUID REFERENCES tenants(id);
                    END IF;
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'products')
                       AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'products' AND column_name = 'store_id') THEN
                        ALTER TABLE products ADD COLUMN store_id UUID REFERENCES stores(id);
                    END IF;
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'orders')
                       AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'orders' AND column_name = 'tenant_id') THEN
                        ALTER TABLE orders ADD COLUMN tenant_id UUID REFERENCES tenants(id);
                    END IF;
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'orders')
                       AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'orders' AND column_name = 'store_id') THEN
                        ALTER TABLE orders ADD COLUMN store_id UUID REFERENCES stores(id);
                    END IF;
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'cart_items')
                       AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'cart_items' AND column_name = 'tenant_id') THEN
                        ALTER TABLE cart_items ADD COLUMN tenant_id UUID REFERENCES tenants(id);
                    END IF;
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'coupons')
                       AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'coupons' AND column_name = 'tenant_id') THEN
                        ALTER TABLE coupons ADD COLUMN tenant_id UUID REFERENCES tenants(id);
                    END IF;
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'payments')
                       AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'payments' AND column_name = 'tenant_id') THEN
                        ALTER TABLE payments ADD COLUMN tenant_id UUID REFERENCES tenants(id);
                    END IF;
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'slideshow')
                       AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'slideshow' AND column_name = 'tenant_id') THEN
                        ALTER TABLE slideshow ADD COLUMN tenant_id UUID REFERENCES tenants(id);
                    END IF;
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'contact_messages')
                       AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'contact_messages' AND column_name = 'tenant_id') THEN
                        ALTER TABLE contact_messages ADD COLUMN tenant_id UUID REFERENCES tenants(id);
                    END IF;
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'store_settings')
                       AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'store_settings' AND column_name = 'tenant_id') THEN
                        ALTER TABLE store_settings ADD COLUMN tenant_id UUID REFERENCES tenants(id);
                    END IF;
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'addresses')
                       AND NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'addresses' AND column_name = 'tenant_id') THEN
                        ALTER TABLE addresses ADD COLUMN tenant_id UUID REFERENCES tenants(id);
                    END IF;
                END $$;
                CREATE INDEX IF NOT EXISTS idx_addresses_tenant_user ON addresses(tenant_id, user_id);

                -- Default Tenant (fixed ids for idempotent seed)
                INSERT INTO tenants (id, name, slug, status, created_at)
                VALUES ('11111111-1111-1111-1111-111111111111', 'Tillwise', 'default', 'Active', CURRENT_TIMESTAMP)
                ON CONFLICT (id) DO NOTHING;

                INSERT INTO stores (id, tenant_id, name, slug, status, theme_id, primary_color, secondary_color, created_at)
                VALUES (
                    '22222222-2222-2222-2222-222222222222',
                    '11111111-1111-1111-1111-111111111111',
                    'Tillwise',
                    'default',
                    'Published',
                    'default',
                    '#DC2626',
                    '#5A5D68',
                    CURRENT_TIMESTAMP
                )
                ON CONFLICT (id) DO NOTHING;

                INSERT INTO store_domains (id, store_id, tenant_id, hostname, domain_type, verification_status, is_primary, status, verified_at, created_at)
                VALUES (
                    '33333333-3333-3333-3333-333333333333',
                    '22222222-2222-2222-2222-222222222222',
                    '11111111-1111-1111-1111-111111111111',
                    'localhost',
                    'PlatformSubdomain',
                    'Verified',
                    TRUE,
                    'Active',
                    CURRENT_TIMESTAMP,
                    CURRENT_TIMESTAMP
                )
                ON CONFLICT (id) DO NOTHING;

                INSERT INTO onboarding_progress (tenant_id, step, updated_at)
                VALUES ('11111111-1111-1111-1111-111111111111', 'Published', CURRENT_TIMESTAMP)
                ON CONFLICT (tenant_id) DO NOTHING;

                UPDATE products SET tenant_id = '11111111-1111-1111-1111-111111111111', store_id = '22222222-2222-2222-2222-222222222222'
                WHERE tenant_id IS NULL;
                UPDATE orders SET tenant_id = '11111111-1111-1111-1111-111111111111', store_id = '22222222-2222-2222-2222-222222222222'
                WHERE tenant_id IS NULL;
                UPDATE cart_items SET tenant_id = '11111111-1111-1111-1111-111111111111' WHERE tenant_id IS NULL;
                UPDATE coupons SET tenant_id = '11111111-1111-1111-1111-111111111111' WHERE tenant_id IS NULL;
                UPDATE payments SET tenant_id = '11111111-1111-1111-1111-111111111111' WHERE tenant_id IS NULL;
                UPDATE slideshow SET tenant_id = '11111111-1111-1111-1111-111111111111' WHERE tenant_id IS NULL;

                -- Default promo slides for home discovery (idempotent)
                INSERT INTO slideshow (id, image_url, alt, title, subtitle, cta_text, cta_link, ""order"", is_active, tenant_id, created_at)
                VALUES
                (
                    'a1111111-1111-1111-1111-111111111111',
                    'https://cdn.shopify.com/s/files/1/0678/9175/7374/files/PLP12RO25.jpg?v=1774612374',
                    '12 inch round disposable areca palm leaf plates',
                    'Disposable Items',
                    'Plates, bowls, cups, and takeout packs',
                    'Shop disposables',
                    '/products?category=Disposable+Items',
                    0,
                    TRUE,
                    '11111111-1111-1111-1111-111111111111',
                    CURRENT_TIMESTAMP
                ),
                (
                    'a2222222-2222-2222-2222-222222222222',
                    'https://cdn.shopify.com/s/files/1/0588/2570/3606/files/India_Gate_Classic_Basmati_Rice_5kg-_Hero.jpg?v=1797051804',
                    'India Gate Classic Basmati Rice 5kg',
                    'Rice',
                    'Basmati, sona masoori, and everyday rice',
                    'Shop rice',
                    '/products?category=Rice',
                    1,
                    TRUE,
                    '11111111-1111-1111-1111-111111111111',
                    CURRENT_TIMESTAMP
                ),
                (
                    'a3333333-3333-3333-3333-333333333333',
                    'https://cdn.shopify.com/s/files/1/0678/9175/7374/files/CBP10RO3C10UB.jpg?v=1774606863',
                    '10 inch round 3 compartment disposable bagasse plates',
                    'Bagasse plates',
                    'Compartment plates for meals and takeaway',
                    'Shop plates',
                    '/products?category=Disposable+Items',
                    2,
                    TRUE,
                    '11111111-1111-1111-1111-111111111111',
                    CURRENT_TIMESTAMP
                )
                ON CONFLICT (id) DO NOTHING;

                UPDATE store_settings SET tenant_id = '11111111-1111-1111-1111-111111111111' WHERE tenant_id IS NULL;
                -- Per-tenant settings: composite PK (tenant_id, key) so new stores can seed defaults.
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM information_schema.table_constraints
                        WHERE table_name = 'store_settings' AND constraint_name = 'store_settings_pkey'
                    ) AND EXISTS (
                        SELECT 1 FROM information_schema.key_column_usage
                        WHERE table_name = 'store_settings' AND constraint_name = 'store_settings_pkey' AND column_name = 'key'
                    ) AND NOT EXISTS (
                        SELECT 1 FROM information_schema.key_column_usage
                        WHERE table_name = 'store_settings' AND constraint_name = 'store_settings_pkey' AND column_name = 'tenant_id'
                    ) THEN
                        ALTER TABLE store_settings ALTER COLUMN tenant_id SET NOT NULL;
                        ALTER TABLE store_settings DROP CONSTRAINT store_settings_pkey;
                        ALTER TABLE store_settings ADD PRIMARY KEY (tenant_id, key);
                    END IF;
                END $$;
                UPDATE addresses SET tenant_id = '11111111-1111-1111-1111-111111111111' WHERE tenant_id IS NULL;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = 'contact_messages') THEN
                        UPDATE contact_messages SET tenant_id = '11111111-1111-1111-1111-111111111111' WHERE tenant_id IS NULL;
                    END IF;
                END $$;

                INSERT INTO tenant_memberships (id, tenant_id, user_id, role, status, created_at)
                SELECT gen_random_uuid(),
                       '11111111-1111-1111-1111-111111111111',
                       u.id,
                       'Owner',
                       'Active',
                       CURRENT_TIMESTAMP
                FROM users u
                WHERE LOWER(u.role) = 'admin'
                  AND NOT EXISTS (
                      SELECT 1 FROM tenant_memberships m
                      WHERE m.tenant_id = '11111111-1111-1111-1111-111111111111' AND m.user_id = u.id
                  );
            ");

            // Platform monetization + configurable payment gateways
            await connection.ExecuteAsync(@"
                CREATE TABLE IF NOT EXISTS platform_plans (
                    id VARCHAR(64) PRIMARY KEY,
                    name VARCHAR(120) NOT NULL,
                    description TEXT,
                    monthly_price NUMERIC(12,2) NOT NULL DEFAULT 0,
                    yearly_price NUMERIC(12,2) NOT NULL DEFAULT 0,
                    currency VARCHAR(8) NOT NULL DEFAULT 'INR',
                    sort_order INT NOT NULL DEFAULT 0,
                    is_active BOOLEAN NOT NULL DEFAULT TRUE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE
                );

                CREATE TABLE IF NOT EXISTS platform_plan_entitlements (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    plan_id VARCHAR(64) NOT NULL REFERENCES platform_plans(id) ON DELETE CASCADE,
                    feature_key VARCHAR(80) NOT NULL,
                    limit_value INT,
                    is_enabled BOOLEAN NOT NULL DEFAULT TRUE,
                    UNIQUE (plan_id, feature_key)
                );

                CREATE TABLE IF NOT EXISTS platform_add_ons (
                    id VARCHAR(64) PRIMARY KEY,
                    name VARCHAR(120) NOT NULL,
                    description TEXT,
                    monthly_price NUMERIC(12,2) NOT NULL DEFAULT 0,
                    currency VARCHAR(8) NOT NULL DEFAULT 'INR',
                    feature_key VARCHAR(80),
                    is_active BOOLEAN NOT NULL DEFAULT TRUE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE
                );

                CREATE TABLE IF NOT EXISTS platform_fee_configs (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    plan_id VARCHAR(64) REFERENCES platform_plans(id) ON DELETE CASCADE,
                    fee_type VARCHAR(40) NOT NULL DEFAULT 'GmvPercent',
                    percent NUMERIC(8,4),
                    flat_amount NUMERIC(12,2),
                    currency VARCHAR(8) NOT NULL DEFAULT 'INR',
                    is_active BOOLEAN NOT NULL DEFAULT TRUE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE
                );

                CREATE TABLE IF NOT EXISTS platform_concierge_packages (
                    id VARCHAR(64) PRIMARY KEY,
                    name VARCHAR(120) NOT NULL,
                    description TEXT,
                    price NUMERIC(12,2) NOT NULL DEFAULT 0,
                    currency VARCHAR(8) NOT NULL DEFAULT 'INR',
                    is_active BOOLEAN NOT NULL DEFAULT TRUE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE
                );

                CREATE TABLE IF NOT EXISTS payment_gateway_providers (
                    id VARCHAR(64) PRIMARY KEY,
                    name VARCHAR(120) NOT NULL,
                    is_active BOOLEAN NOT NULL DEFAULT TRUE,
                    sort_order INT NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS payment_gateway_configs (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    scope VARCHAR(20) NOT NULL DEFAULT 'platform',
                    tenant_id UUID REFERENCES tenants(id) ON DELETE CASCADE,
                    provider_id VARCHAR(64) NOT NULL REFERENCES payment_gateway_providers(id),
                    credentials_json TEXT NOT NULL DEFAULT '{}',
                    publishable_key VARCHAR(256),
                    is_active BOOLEAN NOT NULL DEFAULT TRUE,
                    is_default BOOLEAN NOT NULL DEFAULT FALSE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE,
                    CONSTRAINT payment_gateway_configs_scope_chk CHECK (scope IN ('platform', 'tenant')),
                    CONSTRAINT payment_gateway_configs_tenant_chk CHECK (
                        (scope = 'platform' AND tenant_id IS NULL) OR (scope = 'tenant' AND tenant_id IS NOT NULL)
                    )
                );
                CREATE UNIQUE INDEX IF NOT EXISTS idx_payment_gateway_configs_platform_provider
                    ON payment_gateway_configs(provider_id) WHERE scope = 'platform';
                CREATE UNIQUE INDEX IF NOT EXISTS idx_payment_gateway_configs_tenant_provider
                    ON payment_gateway_configs(tenant_id, provider_id) WHERE scope = 'tenant';
                CREATE UNIQUE INDEX IF NOT EXISTS idx_payment_gateway_configs_platform_default
                    ON payment_gateway_configs(scope) WHERE scope = 'platform' AND is_default = TRUE AND is_active = TRUE;
                CREATE UNIQUE INDEX IF NOT EXISTS idx_payment_gateway_configs_tenant_default
                    ON payment_gateway_configs(tenant_id) WHERE scope = 'tenant' AND is_default = TRUE AND is_active = TRUE;

                CREATE TABLE IF NOT EXISTS tenant_subscriptions (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    plan_id VARCHAR(64) NOT NULL REFERENCES platform_plans(id),
                    status VARCHAR(40) NOT NULL DEFAULT 'Active',
                    billing_interval VARCHAR(20) NOT NULL DEFAULT 'monthly',
                    current_period_start TIMESTAMP WITH TIME ZONE,
                    current_period_end TIMESTAMP WITH TIME ZONE,
                    payment_provider VARCHAR(64),
                    provider_subscription_id VARCHAR(200),
                    provider_customer_id VARCHAR(200),
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE,
                    UNIQUE (tenant_id)
                );

                CREATE TABLE IF NOT EXISTS tenant_add_on_subscriptions (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    add_on_id VARCHAR(64) NOT NULL REFERENCES platform_add_ons(id),
                    status VARCHAR(40) NOT NULL DEFAULT 'Active',
                    payment_provider VARCHAR(64),
                    provider_subscription_id VARCHAR(200),
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE,
                    UNIQUE (tenant_id, add_on_id)
                );

                CREATE TABLE IF NOT EXISTS tenant_fee_ledger (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    period_start DATE NOT NULL,
                    period_end DATE NOT NULL,
                    gmv_amount NUMERIC(14,2) NOT NULL DEFAULT 0,
                    fee_amount NUMERIC(14,2) NOT NULL DEFAULT 0,
                    currency VARCHAR(8) NOT NULL DEFAULT 'INR',
                    status VARCHAR(40) NOT NULL DEFAULT 'Pending',
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE
                );

                CREATE TABLE IF NOT EXISTS platform_support_tickets (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    subject VARCHAR(200) NOT NULL,
                    body TEXT NOT NULL DEFAULT '',
                    status VARCHAR(40) NOT NULL DEFAULT 'Open',
                    priority VARCHAR(20) NOT NULL DEFAULT 'Normal',
                    requester_email VARCHAR(320),
                    created_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    assigned_to_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    resolution_note TEXT,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE,
                    CONSTRAINT platform_support_tickets_status_chk CHECK (status IN ('Open', 'InProgress', 'Resolved', 'Closed')),
                    CONSTRAINT platform_support_tickets_priority_chk CHECK (priority IN ('Low', 'Normal', 'High', 'Urgent'))
                );
                CREATE INDEX IF NOT EXISTS idx_platform_support_tickets_tenant ON platform_support_tickets(tenant_id);
                CREATE INDEX IF NOT EXISTS idx_platform_support_tickets_status ON platform_support_tickets(status);

                CREATE TABLE IF NOT EXISTS store_support_tickets (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    store_id UUID NOT NULL REFERENCES stores(id) ON DELETE CASCADE,
                    user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    name VARCHAR(120) NOT NULL,
                    email VARCHAR(320) NOT NULL,
                    subject VARCHAR(200) NOT NULL,
                    body TEXT NOT NULL DEFAULT '',
                    status VARCHAR(40) NOT NULL DEFAULT 'Open',
                    priority VARCHAR(20) NOT NULL DEFAULT 'Normal',
                    order_code VARCHAR(64),
                    source VARCHAR(40) NOT NULL DEFAULT 'contact',
                    admin_note TEXT,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE,
                    CONSTRAINT store_support_tickets_status_chk CHECK (status IN ('Open', 'InProgress', 'Resolved', 'Closed')),
                    CONSTRAINT store_support_tickets_priority_chk CHECK (priority IN ('Low', 'Normal', 'High'))
                );
                CREATE INDEX IF NOT EXISTS idx_store_support_tickets_store_status ON store_support_tickets(store_id, status);
                CREATE INDEX IF NOT EXISTS idx_store_support_tickets_store_created ON store_support_tickets(store_id, created_at DESC);

                CREATE TABLE IF NOT EXISTS tenant_concierge_orders (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    package_id VARCHAR(64) NOT NULL REFERENCES platform_concierge_packages(id),
                    amount NUMERIC(12,2) NOT NULL DEFAULT 0,
                    currency VARCHAR(8) NOT NULL DEFAULT 'INR',
                    payment_status VARCHAR(40) NOT NULL DEFAULT 'Pending',
                    provider_payment_id VARCHAR(200),
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE
                );

                CREATE TABLE IF NOT EXISTS platform_invoices (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    invoice_type VARCHAR(40) NOT NULL DEFAULT 'Plan',
                    reference_id VARCHAR(120),
                    amount NUMERIC(12,2) NOT NULL DEFAULT 0,
                    currency VARCHAR(8) NOT NULL DEFAULT 'INR',
                    status VARCHAR(40) NOT NULL DEFAULT 'Pending',
                    payment_provider VARCHAR(64),
                    provider_payment_id VARCHAR(200),
                    provider_order_id VARCHAR(200),
                    checkout_url TEXT,
                    paid_at TIMESTAMP WITH TIME ZONE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE
                );
                CREATE INDEX IF NOT EXISTS idx_platform_invoices_tenant ON platform_invoices(tenant_id);

                ALTER TABLE platform_invoices ADD COLUMN IF NOT EXISTS billing_interval VARCHAR(20);
                ALTER TABLE tenant_fee_ledger ADD COLUMN IF NOT EXISTS order_id UUID;
                ALTER TABLE tenant_fee_ledger ADD COLUMN IF NOT EXISTS invoice_id UUID;
                CREATE UNIQUE INDEX IF NOT EXISTS idx_tenant_fee_ledger_order
                    ON tenant_fee_ledger(order_id) WHERE order_id IS NOT NULL;
                ALTER TABLE coupons ADD COLUMN IF NOT EXISTS starts_at TIMESTAMP WITH TIME ZONE;
                ALTER TABLE orders ADD COLUMN IF NOT EXISTS tax_amount DECIMAL(18, 2) NOT NULL DEFAULT 0;
                ALTER TABLE orders ADD COLUMN IF NOT EXISTS shipping_amount DECIMAL(18, 2) NOT NULL DEFAULT 0;
                ALTER TABLE orders ADD COLUMN IF NOT EXISTS discount_amount DECIMAL(18, 2) NOT NULL DEFAULT 0;

                INSERT INTO payment_gateway_providers (id, name, is_active, sort_order) VALUES
                    ('razorpay', 'Razorpay', TRUE, 1),
                    ('stripe', 'Stripe', TRUE, 2)
                ON CONFLICT (id) DO NOTHING;

                INSERT INTO platform_plans (id, name, description, monthly_price, yearly_price, currency, sort_order, is_active)
                VALUES
                    ('starter', 'Starter', 'Launch with core storefront features', 5999, 59990, 'INR', 1, TRUE),
                    ('growth', 'Growth', 'More products, custom domain, and conversion tools', 1499, 14990, 'INR', 2, TRUE),
                    ('pro', 'Pro', 'Highest limits, lower GMV fee, concierge priority', 3999, 39990, 'INR', 3, TRUE)
                ON CONFLICT (id) DO UPDATE SET
                    name = EXCLUDED.name,
                    description = EXCLUDED.description,
                    monthly_price = EXCLUDED.monthly_price,
                    yearly_price = EXCLUDED.yearly_price,
                    currency = EXCLUDED.currency,
                    sort_order = EXCLUDED.sort_order,
                    is_active = EXCLUDED.is_active,
                    updated_at = CURRENT_TIMESTAMP;

                -- Legacy Free (₹0) → Starter (paid minimum)
                INSERT INTO platform_plan_entitlements (plan_id, feature_key, limit_value, is_enabled)
                SELECT 'starter', feature_key, limit_value, is_enabled
                FROM platform_plan_entitlements WHERE plan_id = 'free'
                ON CONFLICT (plan_id, feature_key) DO NOTHING;
                UPDATE tenant_subscriptions SET plan_id = 'starter', updated_at = CURRENT_TIMESTAMP WHERE plan_id = 'free';
                UPDATE platform_fee_configs SET plan_id = 'starter', updated_at = CURRENT_TIMESTAMP
                WHERE plan_id = 'free'
                  AND NOT EXISTS (
                      SELECT 1 FROM platform_fee_configs x
                      WHERE x.plan_id = 'starter' AND x.fee_type = platform_fee_configs.fee_type
                  );
                DELETE FROM platform_fee_configs WHERE plan_id = 'free';
                DELETE FROM platform_plan_entitlements WHERE plan_id = 'free';
                DELETE FROM platform_plans WHERE id = 'free';

                INSERT INTO platform_plan_entitlements (plan_id, feature_key, limit_value, is_enabled)
                VALUES
                    ('starter', 'max_products', 25, TRUE),
                    ('starter', 'custom_domain', 0, FALSE),
                    ('starter', 'max_themes', 2, TRUE),
                    ('starter', 'abandoned_cart', 0, FALSE),
                    ('starter', 'product_upsells', 0, FALSE),
                    ('starter', 'product_bundles', 0, FALSE),
                    ('starter', 'review_moderation', 1, TRUE),
                    ('growth', 'max_products', 250, TRUE),
                    ('growth', 'custom_domain', 1, TRUE),
                    ('growth', 'max_themes', 10, TRUE),
                    ('growth', 'abandoned_cart', 1, TRUE),
                    ('growth', 'product_upsells', 1, TRUE),
                    ('growth', 'product_bundles', 1, TRUE),
                    ('growth', 'review_moderation', 1, TRUE),
                    ('pro', 'max_products', NULL, TRUE),
                    ('pro', 'custom_domain', 5, TRUE),
                    ('pro', 'max_themes', NULL, TRUE),
                    ('pro', 'abandoned_cart', 1, TRUE),
                    ('pro', 'product_upsells', 1, TRUE),
                    ('pro', 'product_bundles', 1, TRUE),
                    ('pro', 'review_moderation', 1, TRUE)
                ON CONFLICT (plan_id, feature_key) DO NOTHING;

                INSERT INTO platform_add_ons (id, name, description, monthly_price, currency, feature_key, is_active)
                VALUES
                    ('sms-credits', 'SMS Credits Pack', 'Transactional SMS allowance', 499, 'INR', 'sms_credits', TRUE),
                    ('extra-seats', 'Extra Team Seats', 'Additional admin seats', 299, 'INR', 'extra_seats', TRUE)
                ON CONFLICT (id) DO NOTHING;

                INSERT INTO platform_fee_configs (id, plan_id, fee_type, percent, flat_amount, currency, is_active)
                VALUES
                    ('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1', 'starter', 'GmvPercent', 2.5, NULL, 'INR', TRUE),
                    ('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2', 'growth', 'GmvPercent', 1.5, NULL, 'INR', TRUE),
                    ('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa3', 'pro', 'GmvPercent', 0.9, NULL, 'INR', TRUE)
                ON CONFLICT (id) DO UPDATE SET
                    plan_id = EXCLUDED.plan_id,
                    percent = EXCLUDED.percent,
                    is_active = EXCLUDED.is_active,
                    updated_at = CURRENT_TIMESTAMP;

                INSERT INTO platform_concierge_packages (id, name, description, price, currency, is_active)
                VALUES
                    ('launch', 'Launch Concierge', 'Guided store setup and launch checklist', 9999, 'INR', TRUE),
                    ('migrate', 'Migration Concierge', 'Catalog and domain migration assistance', 19999, 'INR', TRUE)
                ON CONFLICT (id) DO NOTHING;

                INSERT INTO tenant_subscriptions (tenant_id, plan_id, status, billing_interval, current_period_start, current_period_end)
                SELECT t.id, 'starter', 'PendingPlan', 'monthly', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP + INTERVAL '30 days'
                FROM tenants t
                WHERE NOT EXISTS (SELECT 1 FROM tenant_subscriptions s WHERE s.tenant_id = t.id);

                -- Default Tillwise tenant catalog exceeds Growth (250). Pro keeps conversion tools and unlimited products.
                UPDATE tenant_subscriptions
                SET plan_id = 'pro', status = 'Active', updated_at = CURRENT_TIMESTAMP
                WHERE tenant_id = '11111111-1111-1111-1111-111111111111';
            ");

            // Phase 2: store conversion — abandoned cart, upsells, bundles
            await connection.ExecuteAsync(@"
                INSERT INTO platform_plan_entitlements (plan_id, feature_key, limit_value, is_enabled)
                VALUES
                    ('starter', 'product_upsells', 0, FALSE),
                    ('starter', 'product_bundles', 0, FALSE),
                    ('growth', 'product_upsells', 1, TRUE),
                    ('growth', 'product_bundles', 1, TRUE),
                    ('pro', 'product_upsells', 1, TRUE),
                    ('pro', 'product_bundles', 1, TRUE)
                ON CONFLICT (plan_id, feature_key) DO NOTHING;

                CREATE TABLE IF NOT EXISTS abandoned_cart_settings (
                    tenant_id UUID PRIMARY KEY REFERENCES tenants(id) ON DELETE CASCADE,
                    is_enabled BOOLEAN NOT NULL DEFAULT FALSE,
                    delay_minutes INT NOT NULL DEFAULT 60,
                    step2_delay_minutes INT NOT NULL DEFAULT 1440,
                    step3_delay_minutes INT NOT NULL DEFAULT 2880,
                    incentive_min_cart_total NUMERIC(12,2) NOT NULL DEFAULT 75,
                    email_subject VARCHAR(200) NOT NULL DEFAULT 'You left something in your cart',
                    email_intro TEXT NOT NULL DEFAULT 'Still thinking it over? Your cart is waiting.',
                    discount_coupon_code VARCHAR(64),
                    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
                );
                ALTER TABLE abandoned_cart_settings ADD COLUMN IF NOT EXISTS step2_delay_minutes INT NOT NULL DEFAULT 1440;
                ALTER TABLE abandoned_cart_settings ADD COLUMN IF NOT EXISTS step3_delay_minutes INT NOT NULL DEFAULT 2880;
                ALTER TABLE abandoned_cart_settings ADD COLUMN IF NOT EXISTS incentive_min_cart_total NUMERIC(12,2) NOT NULL DEFAULT 75;

                CREATE TABLE IF NOT EXISTS abandoned_carts (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    store_id UUID REFERENCES stores(id) ON DELETE SET NULL,
                    user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    email VARCHAR(256) NOT NULL,
                    recovery_token VARCHAR(64) NOT NULL,
                    items_json TEXT NOT NULL DEFAULT '[]',
                    cart_total NUMERIC(12,2) NOT NULL DEFAULT 0,
                    currency VARCHAR(8) NOT NULL DEFAULT 'INR',
                    status VARCHAR(40) NOT NULL DEFAULT 'Open',
                    reminder_step INT NOT NULL DEFAULT 0,
                    reminder_sent_at TIMESTAMP WITH TIME ZONE,
                    last_reminder_at TIMESTAMP WITH TIME ZONE,
                    incentive_offered BOOLEAN NOT NULL DEFAULT FALSE,
                    recovered_at TIMESTAMP WITH TIME ZONE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
                );
                ALTER TABLE abandoned_carts ADD COLUMN IF NOT EXISTS reminder_step INT NOT NULL DEFAULT 0;
                ALTER TABLE abandoned_carts ADD COLUMN IF NOT EXISTS last_reminder_at TIMESTAMP WITH TIME ZONE;
                ALTER TABLE abandoned_carts ADD COLUMN IF NOT EXISTS incentive_offered BOOLEAN NOT NULL DEFAULT FALSE;
                CREATE UNIQUE INDEX IF NOT EXISTS idx_abandoned_carts_token ON abandoned_carts(recovery_token);
                CREATE INDEX IF NOT EXISTS idx_abandoned_carts_tenant_status ON abandoned_carts(tenant_id, status);
                CREATE INDEX IF NOT EXISTS idx_abandoned_carts_email ON abandoned_carts(tenant_id, lower(email));
                CREATE INDEX IF NOT EXISTS idx_abandoned_carts_due
                    ON abandoned_carts(status, reminder_step, created_at)
                    WHERE status = 'Open';

                CREATE TABLE IF NOT EXISTS product_upsells (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    store_id UUID NOT NULL REFERENCES stores(id) ON DELETE CASCADE,
                    source_product_id UUID NOT NULL REFERENCES products(id) ON DELETE CASCADE,
                    target_product_id UUID NOT NULL REFERENCES products(id) ON DELETE CASCADE,
                    headline VARCHAR(200),
                    sort_order INT NOT NULL DEFAULT 0,
                    is_active BOOLEAN NOT NULL DEFAULT TRUE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE,
                    UNIQUE (tenant_id, source_product_id, target_product_id)
                );
                CREATE INDEX IF NOT EXISTS idx_product_upsells_source ON product_upsells(source_product_id) WHERE is_active = TRUE;

                CREATE TABLE IF NOT EXISTS product_bundles (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    store_id UUID NOT NULL REFERENCES stores(id) ON DELETE CASCADE,
                    name VARCHAR(160) NOT NULL,
                    description TEXT,
                    discount_percent NUMERIC(5,2) NOT NULL DEFAULT 0,
                    is_active BOOLEAN NOT NULL DEFAULT TRUE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE
                );

                CREATE TABLE IF NOT EXISTS product_bundle_items (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    bundle_id UUID NOT NULL REFERENCES product_bundles(id) ON DELETE CASCADE,
                    product_id UUID NOT NULL REFERENCES products(id) ON DELETE CASCADE,
                    quantity INT NOT NULL DEFAULT 1 CHECK (quantity > 0),
                    UNIQUE (bundle_id, product_id)
                );

                CREATE TABLE IF NOT EXISTS product_reviews (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    store_id UUID REFERENCES stores(id) ON DELETE SET NULL,
                    product_id UUID NOT NULL REFERENCES products(id) ON DELETE CASCADE,
                    user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    author_name VARCHAR(120) NOT NULL,
                    rating SMALLINT NOT NULL CHECK (rating >= 1 AND rating <= 5),
                    title VARCHAR(160),
                    body TEXT NOT NULL,
                    is_published BOOLEAN NOT NULL DEFAULT TRUE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
                );
                CREATE INDEX IF NOT EXISTS idx_product_reviews_product
                    ON product_reviews(product_id, created_at DESC)
                    WHERE is_published = TRUE;
                ALTER TABLE product_reviews ADD COLUMN IF NOT EXISTS photo_urls TEXT[] NOT NULL DEFAULT '{}';
                ALTER TABLE product_reviews ADD COLUMN IF NOT EXISTS is_verified_buyer BOOLEAN NOT NULL DEFAULT FALSE;

                ALTER TABLE abandoned_carts ADD COLUMN IF NOT EXISTS phone VARCHAR(30);
                ALTER TABLE abandoned_carts ADD COLUMN IF NOT EXISTS sms_consent BOOLEAN NOT NULL DEFAULT FALSE;
                ALTER TABLE abandoned_carts ADD COLUMN IF NOT EXISTS whatsapp_consent BOOLEAN NOT NULL DEFAULT FALSE;

                ALTER TABLE users ADD COLUMN IF NOT EXISTS referral_code VARCHAR(16);
                ALTER TABLE users ADD COLUMN IF NOT EXISTS referred_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL;
                CREATE UNIQUE INDEX IF NOT EXISTS idx_users_referral_code
                    ON users (lower(referral_code)) WHERE referral_code IS NOT NULL;

                CREATE TABLE IF NOT EXISTS welcome_offers_sent (
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    email VARCHAR(256) NOT NULL,
                    coupon_code VARCHAR(64) NOT NULL,
                    sent_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    PRIMARY KEY (tenant_id, email)
                );

                CREATE TABLE IF NOT EXISTS referral_rewards (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    referrer_user_id UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    referred_user_id UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    order_id UUID REFERENCES orders(id) ON DELETE SET NULL,
                    credit_coupon_code VARCHAR(64) NOT NULL,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    UNIQUE (tenant_id, referred_user_id)
                );

                CREATE TABLE IF NOT EXISTS stock_alerts (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    store_id UUID REFERENCES stores(id) ON DELETE SET NULL,
                    product_id UUID NOT NULL REFERENCES products(id) ON DELETE CASCADE,
                    email VARCHAR(255) NOT NULL,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    notified_at TIMESTAMP WITH TIME ZONE
                );
                CREATE UNIQUE INDEX IF NOT EXISTS idx_stock_alerts_unique_email
                    ON stock_alerts (tenant_id, product_id, lower(email));
                CREATE INDEX IF NOT EXISTS idx_stock_alerts_pending
                    ON stock_alerts(product_id)
                    WHERE notified_at IS NULL;
            ");

            // Shared-schema RLS: defense in depth with connection GUCs (app.tenant_id / app.bypass_rls).
            await ApplyRowLevelSecurityAsync(connection);
        }
        catch (Exception ex)
        {
            // Log error but don't fail startup
            Log.Warning(ex, "Migration error: {Message}", ex.Message);
        }

        try
        {
            await connection.ExecuteAsync(@"
                ALTER TABLE products ADD COLUMN IF NOT EXISTS subcategory VARCHAR(100);
                CREATE TABLE IF NOT EXISTS store_categories (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    store_id UUID NOT NULL REFERENCES stores(id) ON DELETE CASCADE,
                    parent_id UUID REFERENCES store_categories(id) ON DELETE CASCADE,
                    name VARCHAR(100) NOT NULL,
                    is_enabled BOOLEAN NOT NULL DEFAULT TRUE,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE UNIQUE INDEX IF NOT EXISTS idx_store_categories_unique_name
                    ON store_categories (
                        tenant_id,
                        store_id,
                        COALESCE(parent_id, '00000000-0000-0000-0000-000000000000'::uuid),
                        lower(btrim(name))
                    );");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Category registry migration error: {Message}", ex.Message);
        }

        // Ensure platform control-plane tables even if an earlier migration statement aborted the batch.
        try
        {
            await connection.ExecuteAsync(@"
                CREATE TABLE IF NOT EXISTS platform_support_tickets (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    subject VARCHAR(200) NOT NULL,
                    body TEXT NOT NULL DEFAULT '',
                    status VARCHAR(40) NOT NULL DEFAULT 'Open',
                    priority VARCHAR(20) NOT NULL DEFAULT 'Normal',
                    requester_email VARCHAR(320),
                    created_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    assigned_to_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    resolution_note TEXT,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE,
                    CONSTRAINT platform_support_tickets_status_chk CHECK (status IN ('Open', 'InProgress', 'Resolved', 'Closed')),
                    CONSTRAINT platform_support_tickets_priority_chk CHECK (priority IN ('Low', 'Normal', 'High', 'Urgent'))
                );
                CREATE INDEX IF NOT EXISTS idx_platform_support_tickets_tenant ON platform_support_tickets(tenant_id);
                CREATE INDEX IF NOT EXISTS idx_platform_support_tickets_status ON platform_support_tickets(status);

                CREATE TABLE IF NOT EXISTS store_support_tickets (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    store_id UUID NOT NULL REFERENCES stores(id) ON DELETE CASCADE,
                    user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    name VARCHAR(120) NOT NULL,
                    email VARCHAR(320) NOT NULL,
                    subject VARCHAR(200) NOT NULL,
                    body TEXT NOT NULL DEFAULT '',
                    status VARCHAR(40) NOT NULL DEFAULT 'Open',
                    priority VARCHAR(20) NOT NULL DEFAULT 'Normal',
                    order_code VARCHAR(64),
                    source VARCHAR(40) NOT NULL DEFAULT 'contact',
                    admin_note TEXT,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE,
                    CONSTRAINT store_support_tickets_status_chk CHECK (status IN ('Open', 'InProgress', 'Resolved', 'Closed')),
                    CONSTRAINT store_support_tickets_priority_chk CHECK (priority IN ('Low', 'Normal', 'High'))
                );
                CREATE INDEX IF NOT EXISTS idx_store_support_tickets_store_status ON store_support_tickets(store_id, status);
                CREATE INDEX IF NOT EXISTS idx_store_support_tickets_store_created ON store_support_tickets(store_id, created_at DESC);
            ");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Platform support tickets migration error: {Message}", ex.Message);
        }

        // Social login (Google / Apple) — plan-gated, platform + tenant credentials
        try
        {
            await connection.ExecuteAsync(@"
                CREATE TABLE IF NOT EXISTS social_auth_configs (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    scope VARCHAR(20) NOT NULL DEFAULT 'platform',
                    tenant_id UUID REFERENCES tenants(id) ON DELETE CASCADE,
                    provider VARCHAR(40) NOT NULL,
                    client_id VARCHAR(512) NOT NULL DEFAULT '',
                    credentials_json TEXT NOT NULL DEFAULT '{}',
                    is_active BOOLEAN NOT NULL DEFAULT TRUE,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE,
                    CONSTRAINT social_auth_configs_scope_chk CHECK (scope IN ('platform', 'tenant')),
                    CONSTRAINT social_auth_configs_provider_chk CHECK (provider IN ('google', 'apple')),
                    CONSTRAINT social_auth_configs_tenant_chk CHECK (
                        (scope = 'platform' AND tenant_id IS NULL) OR (scope = 'tenant' AND tenant_id IS NOT NULL)
                    )
                );
                CREATE UNIQUE INDEX IF NOT EXISTS idx_social_auth_configs_platform_provider
                    ON social_auth_configs(provider) WHERE scope = 'platform';
                CREATE UNIQUE INDEX IF NOT EXISTS idx_social_auth_configs_tenant_provider
                    ON social_auth_configs(tenant_id, provider) WHERE scope = 'tenant';

                INSERT INTO platform_plan_entitlements (plan_id, feature_key, limit_value, is_enabled)
                VALUES
                    ('starter', 'social_login_google', 0, FALSE),
                    ('starter', 'social_login_apple', 0, FALSE),
                    ('growth', 'social_login_google', 1, TRUE),
                    ('growth', 'social_login_apple', 0, FALSE),
                    ('pro', 'social_login_google', 1, TRUE),
                    ('pro', 'social_login_apple', 1, TRUE)
                ON CONFLICT (plan_id, feature_key) DO NOTHING;

                INSERT INTO platform_add_ons (id, name, description, monthly_price, currency, feature_key, is_active)
                VALUES
                    ('apple-signin', 'Sign in with Apple', 'Enable Apple Sign-In on the storefront (Growth+)', 299, 'INR', 'social_login_apple', TRUE)
                ON CONFLICT (id) DO NOTHING;
            ");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Social auth configs migration error: {Message}", ex.Message);
        }

        // Platform control plane: audit logs, settings, staff is_active
        try
        {
            await connection.ExecuteAsync(@"
                ALTER TABLE users ADD COLUMN IF NOT EXISTS is_active BOOLEAN NOT NULL DEFAULT TRUE;

                CREATE TABLE IF NOT EXISTS platform_audit_logs (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    actor_user_id UUID,
                    scope VARCHAR(20) NOT NULL DEFAULT 'Platform',
                    action VARCHAR(120) NOT NULL,
                    entity_type VARCHAR(80) NOT NULL,
                    entity_id VARCHAR(120),
                    details_json TEXT,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
                );
                CREATE INDEX IF NOT EXISTS idx_platform_audit_logs_created
                    ON platform_audit_logs(created_at DESC);
                CREATE INDEX IF NOT EXISTS idx_platform_audit_logs_action
                    ON platform_audit_logs(action);
                CREATE INDEX IF NOT EXISTS idx_platform_audit_logs_entity
                    ON platform_audit_logs(entity_type, entity_id);

                CREATE TABLE IF NOT EXISTS platform_settings (
                    key VARCHAR(120) PRIMARY KEY,
                    value TEXT NOT NULL DEFAULT '',
                    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
                );

                INSERT INTO platform_settings (key, value, updated_at)
                VALUES ('Tls:AutoMarkReadyAfterDnsVerify', 'true', CURRENT_TIMESTAMP)
                ON CONFLICT (key) DO NOTHING;

                CREATE TABLE IF NOT EXISTS platform_feature_catalog (
                    feature_key VARCHAR(80) PRIMARY KEY,
                    label VARCHAR(160) NOT NULL,
                    kind VARCHAR(20) NOT NULL DEFAULT 'boolean',
                    sort_order INT NOT NULL DEFAULT 0,
                    is_active BOOLEAN NOT NULL DEFAULT TRUE,
                    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    CONSTRAINT platform_feature_catalog_kind_chk CHECK (kind IN ('boolean', 'limit'))
                );

                INSERT INTO platform_feature_catalog (feature_key, label, kind, sort_order, is_active)
                VALUES
                    ('max_products', 'Max products', 'limit', 10, TRUE),
                    ('custom_domain', 'Custom domains', 'limit', 20, TRUE),
                    ('max_themes', 'Max themes', 'limit', 30, TRUE),
                    ('abandoned_cart', 'Abandoned cart', 'boolean', 40, TRUE),
                    ('product_upsells', 'Product upsells', 'boolean', 50, TRUE),
                    ('product_bundles', 'Product bundles', 'boolean', 60, TRUE),
                    ('review_moderation', 'Review moderation', 'boolean', 70, TRUE),
                    ('social_login_google', 'Google social login', 'boolean', 80, TRUE),
                    ('social_login_apple', 'Apple social login', 'boolean', 90, TRUE),
                    ('extra_seats', 'Team seats', 'limit', 100, TRUE),
                    ('sms_credits', 'SMS credits', 'limit', 110, TRUE)
                ON CONFLICT (feature_key) DO NOTHING;

                INSERT INTO platform_plan_entitlements (plan_id, feature_key, limit_value, is_enabled)
                VALUES
                    ('starter', 'extra_seats', 2, TRUE),
                    ('growth', 'extra_seats', 5, TRUE),
                    ('pro', 'extra_seats', NULL, TRUE),
                    ('starter', 'sms_credits', 0, FALSE),
                    ('growth', 'sms_credits', 500, TRUE),
                    ('pro', 'sms_credits', NULL, TRUE)
                ON CONFLICT (plan_id, feature_key) DO NOTHING;

                INSERT INTO platform_settings (key, value, updated_at)
                VALUES
                    ('Platform:ImpersonationTtlMinutes', '60', CURRENT_TIMESTAMP),
                    ('Platform:AuditRetentionDays', '90', CURRENT_TIMESTAMP),
                    ('Platform:MaintenanceMode', 'false', CURRENT_TIMESTAMP),
                    ('Platform:Banner', '', CURRENT_TIMESTAMP)
                ON CONFLICT (key) DO NOTHING;

                CREATE TABLE IF NOT EXISTS tenant_ops_notes (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    author_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    body TEXT NOT NULL,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE
                );
                CREATE INDEX IF NOT EXISTS idx_tenant_ops_notes_tenant
                    ON tenant_ops_notes(tenant_id, created_at DESC);
                ALTER TABLE tenant_ops_notes
                    ADD COLUMN IF NOT EXISTS updated_at TIMESTAMP WITH TIME ZONE;

                CREATE TABLE IF NOT EXISTS platform_ops_item_state (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    item_key VARCHAR(220) NOT NULL UNIQUE,
                    kind VARCHAR(60) NOT NULL,
                    tenant_id UUID REFERENCES tenants(id) ON DELETE CASCADE,
                    entity_id UUID,
                    status VARCHAR(20) NOT NULL,
                    snooze_until TIMESTAMP WITH TIME ZONE,
                    actor_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
                );
                CREATE INDEX IF NOT EXISTS idx_platform_ops_item_state_active
                    ON platform_ops_item_state(status, snooze_until);

                CREATE TABLE IF NOT EXISTS sms_send_log (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID REFERENCES tenants(id) ON DELETE SET NULL,
                    destination VARCHAR(40) NOT NULL,
                    status VARCHAR(20) NOT NULL,
                    provider VARCHAR(40) NOT NULL DEFAULT 'gupshup',
                    error TEXT,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
                );
                CREATE INDEX IF NOT EXISTS idx_sms_send_log_tenant_created
                    ON sms_send_log(tenant_id, created_at DESC);
                CREATE INDEX IF NOT EXISTS idx_sms_send_log_created
                    ON sms_send_log(created_at DESC);
            ");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Platform audit/settings migration error: {Message}", ex.Message);
        }

        // Pro white-label + gift cards / store credit
        try
        {
            await connection.ExecuteAsync(@"
                INSERT INTO platform_feature_catalog (feature_key, label, kind, sort_order, is_active)
                VALUES
                    ('white_label', 'White-label (strip Tillwise branding)', 'boolean', 120, TRUE),
                    ('gift_cards', 'Gift cards & store credit', 'boolean', 130, TRUE)
                ON CONFLICT (feature_key) DO NOTHING;

                INSERT INTO platform_plan_entitlements (plan_id, feature_key, limit_value, is_enabled)
                VALUES
                    ('starter', 'white_label', 0, FALSE),
                    ('growth', 'white_label', 0, FALSE),
                    ('pro', 'white_label', 1, TRUE),
                    ('starter', 'gift_cards', 0, FALSE),
                    ('growth', 'gift_cards', 1, TRUE),
                    ('pro', 'gift_cards', 1, TRUE)
                ON CONFLICT (plan_id, feature_key) DO NOTHING;

                CREATE TABLE IF NOT EXISTS gift_cards (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    code VARCHAR(40) NOT NULL,
                    initial_balance NUMERIC(18,2) NOT NULL,
                    balance NUMERIC(18,2) NOT NULL,
                    currency VARCHAR(8) NOT NULL DEFAULT 'USD',
                    status VARCHAR(20) NOT NULL DEFAULT 'Active',
                    recipient_email VARCHAR(256),
                    recipient_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    expires_at TIMESTAMP WITH TIME ZONE,
                    note TEXT,
                    created_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    CONSTRAINT gift_cards_balance_chk CHECK (balance >= 0 AND initial_balance >= 0),
                    CONSTRAINT gift_cards_status_chk CHECK (status IN ('Active', 'Depleted', 'Disabled', 'Expired')),
                    CONSTRAINT gift_cards_code_tenant_uq UNIQUE (tenant_id, code)
                );
                CREATE INDEX IF NOT EXISTS idx_gift_cards_tenant ON gift_cards(tenant_id, created_at DESC);
                CREATE INDEX IF NOT EXISTS idx_gift_cards_recipient ON gift_cards(tenant_id, recipient_user_id)
                    WHERE recipient_user_id IS NOT NULL;

                CREATE TABLE IF NOT EXISTS gift_card_ledger (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    gift_card_id UUID NOT NULL REFERENCES gift_cards(id) ON DELETE CASCADE,
                    entry_type VARCHAR(20) NOT NULL,
                    amount NUMERIC(18,2) NOT NULL,
                    balance_after NUMERIC(18,2) NOT NULL,
                    order_id UUID REFERENCES orders(id) ON DELETE SET NULL,
                    note TEXT,
                    created_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    CONSTRAINT gift_card_ledger_type_chk CHECK (entry_type IN ('Issue', 'Redeem', 'Adjust', 'Refund'))
                );
                CREATE INDEX IF NOT EXISTS idx_gift_card_ledger_card ON gift_card_ledger(gift_card_id, created_at DESC);
                CREATE INDEX IF NOT EXISTS idx_gift_card_ledger_tenant ON gift_card_ledger(tenant_id, created_at DESC);

                ALTER TABLE orders ADD COLUMN IF NOT EXISTS gift_card_amount NUMERIC(18,2) NOT NULL DEFAULT 0;
                ALTER TABLE orders ADD COLUMN IF NOT EXISTS gift_card_id UUID REFERENCES gift_cards(id) ON DELETE SET NULL;

                CREATE TABLE IF NOT EXISTS gift_card_purchases (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    amount NUMERIC(18,2) NOT NULL,
                    currency VARCHAR(8) NOT NULL DEFAULT 'USD',
                    recipient_email VARCHAR(256),
                    purchaser_email VARCHAR(256),
                    purchaser_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    note TEXT,
                    status VARCHAR(20) NOT NULL DEFAULT 'Pending',
                    stripe_session_id VARCHAR(255),
                    stripe_payment_intent_id VARCHAR(255),
                    gift_card_id UUID REFERENCES gift_cards(id) ON DELETE SET NULL,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    fulfilled_at TIMESTAMP WITH TIME ZONE,
                    CONSTRAINT gift_card_purchases_amount_chk CHECK (amount > 0),
                    CONSTRAINT gift_card_purchases_status_chk CHECK (status IN ('Pending', 'Fulfilled', 'Cancelled', 'Failed'))
                );
                CREATE INDEX IF NOT EXISTS idx_gift_card_purchases_tenant ON gift_card_purchases(tenant_id, created_at DESC);
                CREATE UNIQUE INDEX IF NOT EXISTS idx_gift_card_purchases_session
                    ON gift_card_purchases(stripe_session_id) WHERE stripe_session_id IS NOT NULL;
                CREATE UNIQUE INDEX IF NOT EXISTS idx_gift_card_purchases_pi
                    ON gift_card_purchases(stripe_payment_intent_id) WHERE stripe_payment_intent_id IS NOT NULL;

                CREATE TABLE IF NOT EXISTS order_returns (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    order_id UUID NOT NULL REFERENCES orders(id) ON DELETE CASCADE,
                    user_id UUID REFERENCES users(id) ON DELETE SET NULL,
                    reason TEXT NOT NULL,
                    notes TEXT,
                    status VARCHAR(20) NOT NULL DEFAULT 'Requested',
                    admin_note TEXT,
                    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    CONSTRAINT order_returns_status_chk CHECK (
                        status IN ('Requested', 'Approved', 'Rejected', 'Received', 'Refunded', 'Cancelled')
                    )
                );
                CREATE INDEX IF NOT EXISTS idx_order_returns_tenant ON order_returns(tenant_id, created_at DESC);
                CREATE INDEX IF NOT EXISTS idx_order_returns_order ON order_returns(order_id, created_at DESC);
                CREATE INDEX IF NOT EXISTS idx_order_returns_user ON order_returns(user_id, created_at DESC);

                ALTER TABLE order_returns ADD COLUMN IF NOT EXISTS return_code VARCHAR(20);
                ALTER TABLE order_returns ADD COLUMN IF NOT EXISTS refund_amount DECIMAL(18, 2);
                ALTER TABLE order_returns ADD COLUMN IF NOT EXISTS received_at TIMESTAMPTZ;
                ALTER TABLE order_returns ADD COLUMN IF NOT EXISTS refunded_at TIMESTAMPTZ;
                ALTER TABLE order_returns ADD COLUMN IF NOT EXISTS stripe_refund_id VARCHAR(255);
                CREATE UNIQUE INDEX IF NOT EXISTS idx_order_returns_code
                    ON order_returns(return_code) WHERE return_code IS NOT NULL;
                ALTER TABLE order_returns ALTER COLUMN user_id DROP NOT NULL;

                CREATE TABLE IF NOT EXISTS order_return_items (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    return_id UUID NOT NULL REFERENCES order_returns(id) ON DELETE CASCADE,
                    order_item_id UUID NOT NULL REFERENCES order_items(id) ON DELETE RESTRICT,
                    product_id UUID NOT NULL REFERENCES products(id) ON DELETE RESTRICT,
                    quantity INTEGER NOT NULL CHECK (quantity > 0),
                    received_quantity INTEGER NOT NULL DEFAULT 0 CHECK (received_quantity >= 0),
                    unit_price DECIMAL(18, 2) NOT NULL CHECK (unit_price >= 0),
                    selected_color VARCHAR(50),
                    selected_size VARCHAR(50),
                    restock BOOLEAN NOT NULL DEFAULT TRUE,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP
                );
                CREATE INDEX IF NOT EXISTS idx_order_return_items_return ON order_return_items(return_id);
            ");

            await ApplyRowLevelSecurityAsync(connection);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "White-label / gift cards migration error: {Message}", ex.Message);
        }

        try
        {
            await connection.ExecuteAsync(@"
                CREATE TABLE IF NOT EXISTS whatsapp_sessions (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    phone VARCHAR(64) NOT NULL,
                    channel VARCHAR(20) NOT NULL DEFAULT 'whatsapp',
                    state VARCHAR(40) NOT NULL DEFAULT 'idle',
                    payload JSONB NOT NULL DEFAULT '{}'::jsonb,
                    profile_name VARCHAR(120),
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    UNIQUE (tenant_id, channel, phone)
                );
                CREATE INDEX IF NOT EXISTS idx_whatsapp_sessions_tenant_updated
                    ON whatsapp_sessions (tenant_id, updated_at DESC);

                CREATE TABLE IF NOT EXISTS whatsapp_inbound_events (
                    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
                    message_id VARCHAR(256) NOT NULL,
                    phone VARCHAR(64) NOT NULL,
                    channel VARCHAR(20) NOT NULL DEFAULT 'whatsapp',
                    body TEXT,
                    processed_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    UNIQUE (tenant_id, message_id)
                );
                CREATE INDEX IF NOT EXISTS idx_whatsapp_inbound_events_phone
                    ON whatsapp_inbound_events (tenant_id, phone, processed_at DESC);

                ALTER TABLE whatsapp_sessions ADD COLUMN IF NOT EXISTS channel VARCHAR(20) NOT NULL DEFAULT 'whatsapp';
                ALTER TABLE whatsapp_sessions ALTER COLUMN phone TYPE VARCHAR(64);
                ALTER TABLE whatsapp_sessions DROP CONSTRAINT IF EXISTS whatsapp_sessions_tenant_id_phone_key;
                CREATE UNIQUE INDEX IF NOT EXISTS uq_whatsapp_sessions_tenant_channel_phone
                    ON whatsapp_sessions (tenant_id, channel, phone);

                ALTER TABLE whatsapp_inbound_events ADD COLUMN IF NOT EXISTS channel VARCHAR(20) NOT NULL DEFAULT 'whatsapp';
                ALTER TABLE whatsapp_inbound_events ALTER COLUMN phone TYPE VARCHAR(64);
                ALTER TABLE whatsapp_inbound_events ALTER COLUMN message_id TYPE VARCHAR(256);
            ");
            await ApplyRowLevelSecurityAsync(connection);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "WhatsApp ordering migration error: {Message}", ex.Message);
        }
    }

    /// <summary>
    /// Enables FORCE ROW LEVEL SECURITY on tenant-owned commerce tables.
    /// Policies honor set_config('app.tenant_id') from TenantDbSessionMiddleware.
    /// Also provisions non-superuser <c>storepilot_app</c> (superusers bypass RLS).
    /// </summary>
    private static async Task ApplyRowLevelSecurityAsync(IDbConnection connection)
    {
        // Bypass while applying policies (table owner still subject to FORCE RLS).
        await connection.ExecuteAsync("SELECT set_config('app.bypass_rls', 'on', false);");

        // POSTGRES_USER is a superuser and bypasses RLS — app must use a restricted role.
        // Build password via concatenation so Dapper does not treat "@Passw0rd" as a parameter.
        const string appRolePassword = "YourStrong" + "@" + "Passw0rd";
        var appRoleExists = await connection.ExecuteScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'storepilot_app')");
        if (!appRoleExists)
        {
            await connection.ExecuteAsync(
                "CREATE ROLE storepilot_app LOGIN PASSWORD " +
                QuotePgLiteral(appRolePassword) +
                " NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOBYPASSRLS");
        }
        else
        {
            await connection.ExecuteAsync(
                "ALTER ROLE storepilot_app WITH LOGIN PASSWORD " + QuotePgLiteral(appRolePassword) +
                " NOSUPERUSER NOBYPASSRLS");
        }

        var dbName = await connection.ExecuteScalarAsync<string>("SELECT current_database()");
        await connection.ExecuteAsync($"GRANT CONNECT ON DATABASE \"{dbName}\" TO storepilot_app");
        await connection.ExecuteAsync(@"
            GRANT USAGE ON SCHEMA public TO storepilot_app;
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO storepilot_app;
            GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO storepilot_app;
            ALTER DEFAULT PRIVILEGES IN SCHEMA public
                GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO storepilot_app;
            ALTER DEFAULT PRIVILEGES IN SCHEMA public
                GRANT USAGE, SELECT ON SEQUENCES TO storepilot_app;
        ");

        var tenantTables = new[]
        {
            "products", "cart_items", "orders", "order_items", "payments",
            "coupons", "slideshow", "contact_messages", "store_settings",
            "tenant_subscriptions", "tenant_add_on_subscriptions", "tenant_fee_ledger",
            "tenant_concierge_orders", "platform_invoices",
            "abandoned_cart_settings", "abandoned_carts", "product_upsells", "product_bundles",
            "product_reviews", "stock_alerts", "welcome_offers_sent", "referral_rewards",
            "gift_cards", "gift_card_ledger", "gift_card_purchases", "order_returns", "order_return_items",
            "store_categories", "whatsapp_sessions", "whatsapp_inbound_events"
        };

        foreach (var table in tenantTables)
        {
            var exists = await connection.ExecuteScalarAsync<bool>(
                "SELECT EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = @Table)",
                new { Table = table });
            if (!exists)
            {
                continue;
            }

            var hasTenantId = await connection.ExecuteScalarAsync<bool>(
                @"SELECT EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = @Table AND column_name = 'tenant_id')",
                new { Table = table });
            if (!hasTenantId)
            {
                continue;
            }

            await connection.ExecuteAsync($@"
                ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE {table} FORCE ROW LEVEL SECURITY;
                DROP POLICY IF EXISTS tenant_isolation_all ON {table};
                CREATE POLICY tenant_isolation_all ON {table}
                    FOR ALL
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR tenant_id::text = NULLIF(current_setting('app.tenant_id', true), '')
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR tenant_id::text = NULLIF(current_setting('app.tenant_id', true), '')
                    );
            ");
        }

        // order_items inherit via order join — still scoped if they gained tenant_id; otherwise skip.
        // Backfill: ensure order_items visible when parent order is in tenant (if no tenant_id column).
        var orderItemsHaveTenant = await connection.ExecuteScalarAsync<bool>(
            @"SELECT EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_schema = 'public' AND table_name = 'order_items' AND column_name = 'tenant_id')");
        if (!orderItemsHaveTenant)
        {
            await connection.ExecuteAsync(@"
                ALTER TABLE order_items ENABLE ROW LEVEL SECURITY;
                ALTER TABLE order_items FORCE ROW LEVEL SECURITY;
                DROP POLICY IF EXISTS tenant_isolation_via_order ON order_items;
                CREATE POLICY tenant_isolation_via_order ON order_items
                    FOR ALL
                    USING (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR EXISTS (
                            SELECT 1 FROM orders o
                            WHERE o.id = order_items.order_id
                              AND o.tenant_id::text = NULLIF(current_setting('app.tenant_id', true), '')
                        )
                    )
                    WITH CHECK (
                        current_setting('app.bypass_rls', true) = 'on'
                        OR EXISTS (
                            SELECT 1 FROM orders o
                            WHERE o.id = order_items.order_id
                              AND o.tenant_id::text = NULLIF(current_setting('app.tenant_id', true), '')
                        )
                    );
            ");
        }

        await connection.ExecuteAsync("SELECT set_config('app.bypass_rls', 'off', false);");
    }

    private static string QuotePgLiteral(string value) =>
        "'" + value.Replace("'", "''") + "'";

    private async Task CreateIndexesAsync(IDbConnection connection)
    {
        var indexes = new[]
        {
            "CREATE INDEX IF NOT EXISTS idx_users_email ON users(email)",
            "CREATE INDEX IF NOT EXISTS idx_users_role ON users(role)",
            "CREATE INDEX IF NOT EXISTS idx_products_name ON products(name)",
            "CREATE INDEX IF NOT EXISTS idx_products_category ON products(category)",
            "CREATE INDEX IF NOT EXISTS idx_products_price ON products(price)",
            "CREATE INDEX IF NOT EXISTS idx_products_sku ON products(sku)",
            "CREATE UNIQUE INDEX IF NOT EXISTS idx_products_slug ON products(slug) WHERE slug IS NOT NULL AND trim(slug) <> ''",
            "CREATE INDEX IF NOT EXISTS idx_coupons_code ON coupons(code)",
            "CREATE INDEX IF NOT EXISTS idx_coupons_is_active ON coupons(is_active)",
            "CREATE INDEX IF NOT EXISTS idx_orders_user_id ON orders(user_id)",
            "CREATE INDEX IF NOT EXISTS idx_orders_status ON orders(status)",
            "CREATE INDEX IF NOT EXISTS idx_order_items_order_id ON order_items(order_id)",
            "            CREATE INDEX IF NOT EXISTS idx_order_items_product_id ON order_items(product_id)",
            "CREATE INDEX IF NOT EXISTS idx_payments_order_id ON payments(order_id)",
            "CREATE INDEX IF NOT EXISTS idx_payments_stripe_payment_id ON payments(stripe_payment_id)",
            "CREATE INDEX IF NOT EXISTS idx_addresses_user_id ON addresses(user_id)",
            "CREATE INDEX IF NOT EXISTS idx_cart_items_user_id ON cart_items(user_id)",
            "CREATE INDEX IF NOT EXISTS idx_cart_items_product_id ON cart_items(product_id)",
            "CREATE INDEX IF NOT EXISTS idx_slideshow_is_active ON slideshow(is_active)",
            "CREATE INDEX IF NOT EXISTS idx_slideshow_order ON slideshow(\"order\")"
        };

        foreach (var index in indexes)
        {
            try
            {
                await connection.ExecuteAsync(index);
            }
            catch
            {
                // Index might already exist
            }
        }
    }
}

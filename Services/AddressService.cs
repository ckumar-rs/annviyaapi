using ECommerce.Models;
using System.Data;
using Dapper;

namespace ECommerce.Services;

public class AddressService : IAddressService
{
    private readonly IDbConnection _connection;
    private readonly ITenantContext _tenantContext;

    public AddressService(IDbConnection connection, ITenantContext tenantContext)
    {
        _connection = connection;
        _tenantContext = tenantContext;
    }

    private Guid TenantId => TenantScope.TenantId(_tenantContext);

    public async Task<List<Address>> GetUserAddressesAsync(Guid userId)
    {
        var addresses = await _connection.QueryAsync<Address>(
            @"SELECT * FROM addresses
              WHERE user_id = @UserId
                AND (tenant_id = @TenantId OR tenant_id IS NULL)
              ORDER BY is_default DESC, created_at DESC",
            new { UserId = userId, TenantId });

        return addresses.ToList();
    }

    public async Task<Address?> GetAddressByIdAsync(Guid addressId, Guid userId)
    {
        return await _connection.QueryFirstOrDefaultAsync<Address>(
            @"SELECT * FROM addresses
              WHERE id = @Id AND user_id = @UserId
                AND (tenant_id = @TenantId OR tenant_id IS NULL)",
            new { Id = addressId, UserId = userId, TenantId });
    }

    public async Task<Address> CreateAddressAsync(
        Guid userId,
        string addressLine1,
        string? addressLine2,
        string city,
        string state,
        string postalCode,
        string country,
        bool isDefault,
        string? phone = null)
    {
        if (isDefault)
        {
            await _connection.ExecuteAsync(
                @"UPDATE addresses SET is_default = FALSE
                  WHERE user_id = @UserId AND (tenant_id = @TenantId OR tenant_id IS NULL)",
                new { UserId = userId, TenantId });
        }

        var address = new Address
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TenantId = TenantId,
            AddressLine1 = addressLine1,
            AddressLine2 = addressLine2,
            City = city,
            State = state,
            PostalCode = postalCode,
            Country = country,
            Phone = phone,
            IsDefault = isDefault,
            CreatedAt = DateTime.UtcNow
        };

        await _connection.ExecuteAsync(@"
            INSERT INTO addresses (id, user_id, tenant_id, address_line1, address_line2, city, state, postal_code, country, phone, is_default, created_at)
            VALUES (@Id, @UserId, @TenantId, @AddressLine1, @AddressLine2, @City, @State, @PostalCode, @Country, @Phone, @IsDefault, @CreatedAt)",
            new
            {
                address.Id,
                address.UserId,
                address.TenantId,
                AddressLine1 = address.AddressLine1,
                AddressLine2 = address.AddressLine2,
                address.City,
                address.State,
                PostalCode = address.PostalCode,
                address.Country,
                address.Phone,
                IsDefault = address.IsDefault,
                address.CreatedAt
            });

        return address;
    }

    public async Task<Address?> UpdateAddressAsync(
        Guid addressId,
        Guid userId,
        string? addressLine1 = null,
        string? addressLine2 = null,
        string? city = null,
        string? state = null,
        string? postalCode = null,
        string? country = null,
        bool? isDefault = null,
        string? phone = null)
    {
        var existingAddress = await GetAddressByIdAsync(addressId, userId);
        if (existingAddress == null)
        {
            return null;
        }

        if (isDefault.HasValue && isDefault.Value)
        {
            await _connection.ExecuteAsync(
                @"UPDATE addresses SET is_default = FALSE
                  WHERE user_id = @UserId AND id != @Id
                    AND (tenant_id = @TenantId OR tenant_id IS NULL)",
                new { UserId = userId, Id = addressId, TenantId });
        }

        var updateFields = new List<string>();
        var parameters = new DynamicParameters();
        parameters.Add("Id", addressId);
        parameters.Add("UserId", userId);
        parameters.Add("TenantId", TenantId);
        parameters.Add("UpdatedAt", DateTime.UtcNow);

        var clearsGeocodeCache = false;

        if (addressLine1 != null)
        {
            updateFields.Add("address_line1 = @AddressLine1");
            parameters.Add("AddressLine1", addressLine1);
            clearsGeocodeCache = true;
        }
        if (addressLine2 != null)
        {
            updateFields.Add("address_line2 = @AddressLine2");
            parameters.Add("AddressLine2", addressLine2);
            clearsGeocodeCache = true;
        }
        if (city != null)
        {
            updateFields.Add("city = @City");
            parameters.Add("City", city);
            clearsGeocodeCache = true;
        }
        if (state != null)
        {
            updateFields.Add("state = @State");
            parameters.Add("State", state);
            clearsGeocodeCache = true;
        }
        if (postalCode != null)
        {
            updateFields.Add("postal_code = @PostalCode");
            parameters.Add("PostalCode", postalCode);
            clearsGeocodeCache = true;
        }
        if (country != null)
        {
            updateFields.Add("country = @Country");
            parameters.Add("Country", country);
            clearsGeocodeCache = true;
        }
        if (isDefault.HasValue)
        {
            updateFields.Add("is_default = @IsDefault");
            parameters.Add("IsDefault", isDefault.Value);
        }
        if (phone != null)
        {
            updateFields.Add("phone = @Phone");
            parameters.Add("Phone", phone);
        }

        if (clearsGeocodeCache)
        {
            updateFields.Add("latitude = NULL");
            updateFields.Add("longitude = NULL");
            updateFields.Add("geocoded_at = NULL");
        }

        // Stamp tenant for legacy NULL rows when updated
        updateFields.Add("tenant_id = COALESCE(tenant_id, @TenantId)");
        updateFields.Add("updated_at = @UpdatedAt");

        if (updateFields.Count == 0)
        {
            return existingAddress;
        }

        await _connection.ExecuteAsync(
            $@"UPDATE addresses SET {string.Join(", ", updateFields)}
               WHERE id = @Id AND user_id = @UserId
                 AND (tenant_id = @TenantId OR tenant_id IS NULL)",
            parameters);

        return await GetAddressByIdAsync(addressId, userId);
    }

    public async Task<bool> DeleteAddressAsync(Guid addressId, Guid userId)
    {
        var deleted = await _connection.ExecuteAsync(
            @"DELETE FROM addresses
              WHERE id = @Id AND user_id = @UserId
                AND (tenant_id = @TenantId OR tenant_id IS NULL)",
            new { Id = addressId, UserId = userId, TenantId });
        return deleted > 0;
    }

    public async Task<Address?> SetDefaultAddressAsync(Guid addressId, Guid userId)
    {
        var existing = await GetAddressByIdAsync(addressId, userId);
        if (existing == null)
        {
            return null;
        }

        await _connection.ExecuteAsync(
            @"UPDATE addresses SET is_default = FALSE
              WHERE user_id = @UserId AND (tenant_id = @TenantId OR tenant_id IS NULL);
              UPDATE addresses SET is_default = TRUE, updated_at = CURRENT_TIMESTAMP,
                     tenant_id = COALESCE(tenant_id, @TenantId)
              WHERE id = @Id AND user_id = @UserId",
            new { Id = addressId, UserId = userId, TenantId });
        return await GetAddressByIdAsync(addressId, userId);
    }

    public Task<bool> AddressExistsAsync(Guid addressId, Guid userId) =>
        _connection.ExecuteScalarAsync<bool>(
            @"SELECT EXISTS(
                SELECT 1 FROM addresses
                WHERE id = @Id AND user_id = @UserId
                  AND (tenant_id = @TenantId OR tenant_id IS NULL))",
            new { Id = addressId, UserId = userId, TenantId });
}

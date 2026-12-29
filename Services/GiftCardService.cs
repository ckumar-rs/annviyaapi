using System.Data;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using ECommerce.DTOs;
using ECommerce.Utils;

namespace ECommerce.Services;

public interface IGiftCardService
{
    Task<IReadOnlyList<GiftCardResponse>> ListAsync(Guid tenantId, int take = 100);
    Task<GiftCardResponse> IssueAsync(Guid tenantId, IssueGiftCardRequest request, Guid? actorUserId);
    Task<GiftCardResponse?> GetAsync(Guid tenantId, Guid id);
    Task<IReadOnlyList<GiftCardLedgerEntryResponse>> ListLedgerAsync(Guid tenantId, Guid giftCardId);
    Task<GiftCardResponse> AdjustAsync(Guid tenantId, Guid id, AdjustGiftCardRequest request, Guid? actorUserId);
    Task<GiftCardResponse> SetStatusAsync(Guid tenantId, Guid id, string status);
    Task<PreviewGiftCardResponse> PreviewAsync(Guid tenantId, string code, decimal orderTotal);
    Task<(Guid GiftCardId, decimal Applied)> RedeemAsync(
        Guid tenantId,
        string code,
        decimal maxAmount,
        Guid orderId,
        Guid? actorUserId);
    /// <summary>Put returned-order credit back on the card. Ledger type Refund.</summary>
    Task RefundAsync(Guid tenantId, Guid giftCardId, decimal amount, Guid orderId, Guid? actorUserId);
    Task<decimal> GetStoreCreditBalanceAsync(Guid tenantId, Guid userId);
    Task<LookupGiftCardResponse> LookupAsync(Guid tenantId, string code);
}

public class GiftCardService : IGiftCardService
{
    private readonly IDbConnection _db;
    private readonly IEntitlementService _entitlements;
    private readonly IStoreSettingsService _storeSettings;

    public GiftCardService(IDbConnection db, IEntitlementService entitlements, IStoreSettingsService storeSettings)
    {
        _db = db;
        _entitlements = entitlements;
        _storeSettings = storeSettings;
    }

    public async Task<IReadOnlyList<GiftCardResponse>> ListAsync(Guid tenantId, int take = 100)
    {
        await _entitlements.EnsureAllowedAsync(tenantId, "gift_cards");
        var rows = await _db.QueryAsync<GiftCardResponse>(@"
            SELECT id AS Id, code AS Code, initial_balance AS InitialBalance, balance AS Balance,
                   currency AS Currency, status AS Status, recipient_email AS RecipientEmail,
                   recipient_user_id AS RecipientUserId, expires_at AS ExpiresAt, note AS Note,
                   created_at AS CreatedAt
            FROM gift_cards
            WHERE tenant_id = @TenantId
            ORDER BY created_at DESC
            LIMIT @Take",
            new { TenantId = tenantId, Take = Math.Clamp(take, 1, 500) });
        return rows.ToList();
    }

    public async Task<GiftCardResponse> IssueAsync(Guid tenantId, IssueGiftCardRequest request, Guid? actorUserId)
    {
        await _entitlements.EnsureAllowedAsync(tenantId, "gift_cards");
        var amount = Math.Round(request.Amount, 2, MidpointRounding.AwayFromZero);
        if (amount <= 0) throw new InvalidOperationException("Amount must be positive.");

        var code = string.IsNullOrWhiteSpace(request.Code)
            ? GenerateCode()
            : NormalizeCode(request.Code!);

        var id = Guid.NewGuid();
        var currency = await ResolveCurrencyAsync(request.Currency);
        await _db.ExecuteAsync(@"
            INSERT INTO gift_cards (
                id, tenant_id, code, initial_balance, balance, currency, status,
                recipient_email, recipient_user_id, expires_at, note, created_by_user_id)
            VALUES (
                @Id, @TenantId, @Code, @Amount, @Amount, @Currency, 'Active',
                @RecipientEmail, @RecipientUserId, @ExpiresAt, @Note, @Actor)",
            new
            {
                Id = id,
                TenantId = tenantId,
                Code = code,
                Amount = amount,
                Currency = currency,
                RecipientEmail = string.IsNullOrWhiteSpace(request.RecipientEmail) ? null : request.RecipientEmail.Trim(),
                request.RecipientUserId,
                request.ExpiresAt,
                Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
                Actor = actorUserId
            });

        await _db.ExecuteAsync(@"
            INSERT INTO gift_card_ledger (
                tenant_id, gift_card_id, entry_type, amount, balance_after, note, created_by_user_id)
            VALUES (@TenantId, @Id, 'Issue', @Amount, @Amount, @Note, @Actor)",
            new
            {
                TenantId = tenantId,
                Id = id,
                Amount = amount,
                Note = request.Note,
                Actor = actorUserId
            });

        return (await GetAsync(tenantId, id))!;
    }

    public async Task<GiftCardResponse?> GetAsync(Guid tenantId, Guid id)
    {
        return await _db.QueryFirstOrDefaultAsync<GiftCardResponse>(@"
            SELECT id AS Id, code AS Code, initial_balance AS InitialBalance, balance AS Balance,
                   currency AS Currency, status AS Status, recipient_email AS RecipientEmail,
                   recipient_user_id AS RecipientUserId, expires_at AS ExpiresAt, note AS Note,
                   created_at AS CreatedAt
            FROM gift_cards WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = id, TenantId = tenantId });
    }

    public async Task<IReadOnlyList<GiftCardLedgerEntryResponse>> ListLedgerAsync(Guid tenantId, Guid giftCardId)
    {
        await _entitlements.EnsureAllowedAsync(tenantId, "gift_cards");
        var rows = await _db.QueryAsync<GiftCardLedgerEntryResponse>(@"
            SELECT id AS Id, entry_type AS EntryType, amount AS Amount, balance_after AS BalanceAfter,
                   order_id AS OrderId, note AS Note, created_at AS CreatedAt
            FROM gift_card_ledger
            WHERE tenant_id = @TenantId AND gift_card_id = @GiftCardId
            ORDER BY created_at DESC",
            new { TenantId = tenantId, GiftCardId = giftCardId });
        return rows.ToList();
    }

    public async Task<GiftCardResponse> AdjustAsync(
        Guid tenantId,
        Guid id,
        AdjustGiftCardRequest request,
        Guid? actorUserId)
    {
        await _entitlements.EnsureAllowedAsync(tenantId, "gift_cards");
        var delta = Math.Round(request.Amount, 2, MidpointRounding.AwayFromZero);
        if (delta == 0) throw new InvalidOperationException("Adjustment amount cannot be zero.");

        var card = await GetActiveCardForUpdateAsync(tenantId, id);
        var next = Math.Round(card.Balance + delta, 2, MidpointRounding.AwayFromZero);
        if (next < 0) throw new InvalidOperationException("Adjustment would make balance negative.");

        var status = next <= 0 ? "Depleted" : "Active";
        await _db.ExecuteAsync(@"
            UPDATE gift_cards
            SET balance = @Balance, status = @Status, updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id AND tenant_id = @TenantId",
            new { Balance = next, Status = status, Id = id, TenantId = tenantId });

        await _db.ExecuteAsync(@"
            INSERT INTO gift_card_ledger (
                tenant_id, gift_card_id, entry_type, amount, balance_after, note, created_by_user_id)
            VALUES (@TenantId, @Id, 'Adjust', @Amount, @Balance, @Note, @Actor)",
            new
            {
                TenantId = tenantId,
                Id = id,
                Amount = delta,
                Balance = next,
                Note = request.Note,
                Actor = actorUserId
            });

        return (await GetAsync(tenantId, id))!;
    }

    public async Task<GiftCardResponse> SetStatusAsync(Guid tenantId, Guid id, string status)
    {
        await _entitlements.EnsureAllowedAsync(tenantId, "gift_cards");
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Active", "Disabled", "Expired", "Depleted"
        };
        if (!allowed.Contains(status)) throw new InvalidOperationException("Invalid gift card status.");

        var n = await _db.ExecuteAsync(@"
            UPDATE gift_cards SET status = @Status, updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id AND tenant_id = @TenantId",
            new { Status = status, Id = id, TenantId = tenantId });
        if (n == 0) throw new InvalidOperationException("Gift card not found.");
        return (await GetAsync(tenantId, id))!;
    }

    public async Task<PreviewGiftCardResponse> PreviewAsync(Guid tenantId, string code, decimal orderTotal)
    {
        if (!await _entitlements.HasAsync(tenantId, "gift_cards"))
        {
            throw new EntitlementDeniedException("Gift cards are not enabled on your plan.");
        }

        var card = await LookupByCodeAsync(tenantId, code);
        EnsureRedeemable(card);
        var applicable = Math.Min(card.Balance, Math.Max(0, Math.Round(orderTotal, 2)));
        return new PreviewGiftCardResponse
        {
            Code = card.Code,
            Balance = card.Balance,
            ApplicableAmount = applicable,
            Currency = card.Currency,
            Status = card.Status
        };
    }

    public async Task<(Guid GiftCardId, decimal Applied)> RedeemAsync(
        Guid tenantId,
        string code,
        decimal maxAmount,
        Guid orderId,
        Guid? actorUserId)
    {
        if (!await _entitlements.HasAsync(tenantId, "gift_cards"))
        {
            return (Guid.Empty, 0);
        }

        var card = await LookupByCodeAsync(tenantId, code);
        EnsureRedeemable(card);
        var apply = Math.Min(card.Balance, Math.Max(0, Math.Round(maxAmount, 2, MidpointRounding.AwayFromZero)));
        if (apply <= 0) return (card.Id, 0);

        var next = Math.Round(card.Balance - apply, 2, MidpointRounding.AwayFromZero);
        var status = next <= 0 ? "Depleted" : "Active";
        await _db.ExecuteAsync(@"
            UPDATE gift_cards
            SET balance = @Balance, status = @Status, updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id AND tenant_id = @TenantId AND balance >= @Apply",
            new { Balance = next, Status = status, Id = card.Id, TenantId = tenantId, Apply = apply });

        await _db.ExecuteAsync(@"
            INSERT INTO gift_card_ledger (
                tenant_id, gift_card_id, entry_type, amount, balance_after, order_id, note, created_by_user_id)
            VALUES (@TenantId, @Id, 'Redeem', @Amount, @Balance, @OrderId, @Note, @Actor)",
            new
            {
                TenantId = tenantId,
                Id = card.Id,
                Amount = -apply,
                Balance = next,
                OrderId = orderId,
                Note = $"Order {orderId:N}",
                Actor = actorUserId
            });

        return (card.Id, apply);
    }

    public async Task RefundAsync(Guid tenantId, Guid giftCardId, decimal amount, Guid orderId, Guid? actorUserId)
    {
        var restore = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        if (restore <= 0) return;

        var card = await GetActiveCardForUpdateAsync(tenantId, giftCardId);
        var next = Math.Round(card.Balance + restore, 2, MidpointRounding.AwayFromZero);
        var status = string.Equals(card.Status, "Disabled", StringComparison.OrdinalIgnoreCase)
            || string.Equals(card.Status, "Expired", StringComparison.OrdinalIgnoreCase)
            ? card.Status
            : "Active";

        await _db.ExecuteAsync(@"
            UPDATE gift_cards
            SET balance = @Balance, status = @Status, updated_at = CURRENT_TIMESTAMP
            WHERE id = @Id AND tenant_id = @TenantId",
            new { Balance = next, Status = status, Id = giftCardId, TenantId = tenantId });

        await _db.ExecuteAsync(@"
            INSERT INTO gift_card_ledger (
                tenant_id, gift_card_id, entry_type, amount, balance_after, order_id, note, created_by_user_id)
            VALUES (@TenantId, @Id, 'Refund', @Amount, @Balance, @OrderId, @Note, @Actor)",
            new
            {
                TenantId = tenantId,
                Id = giftCardId,
                Amount = restore,
                Balance = next,
                OrderId = orderId,
                Note = $"Return refund for order {orderId:N}",
                Actor = actorUserId
            });
    }

    public async Task<decimal> GetStoreCreditBalanceAsync(Guid tenantId, Guid userId)
    {
        if (!await _entitlements.HasAsync(tenantId, "gift_cards")) return 0;
        return await _db.ExecuteScalarAsync<decimal>(@"
            SELECT COALESCE(SUM(balance), 0)
            FROM gift_cards
            WHERE tenant_id = @TenantId
              AND recipient_user_id = @UserId
              AND status = 'Active'
              AND (expires_at IS NULL OR expires_at > CURRENT_TIMESTAMP)",
            new { TenantId = tenantId, UserId = userId });
    }

    public async Task<LookupGiftCardResponse> LookupAsync(Guid tenantId, string code)
    {
        if (!await _entitlements.HasAsync(tenantId, "gift_cards"))
        {
            throw new EntitlementDeniedException("Gift cards are not enabled on your plan.");
        }

        var card = await LookupByCodeAsync(tenantId, code);
        var masked = card.Code.Length <= 4
            ? "****"
            : $"{card.Code[..2]}••••{card.Code[^2..]}";
        return new LookupGiftCardResponse
        {
            MaskedCode = masked,
            Balance = card.Balance,
            Currency = card.Currency,
            Status = card.Status,
            ExpiresAt = card.ExpiresAt
        };
    }

    private async Task<GiftCardRow> LookupByCodeAsync(Guid tenantId, string code)
    {
        var normalized = NormalizeCode(code);
        var card = await _db.QueryFirstOrDefaultAsync<GiftCardRow>(@"
            SELECT id AS Id, code AS Code, balance AS Balance, currency AS Currency,
                   status AS Status, expires_at AS ExpiresAt
            FROM gift_cards
            WHERE tenant_id = @TenantId AND code = @Code",
            new { TenantId = tenantId, Code = normalized });
        if (card == null) throw new InvalidOperationException("Gift card code not found.");
        return card;
    }

    private async Task<GiftCardRow> GetActiveCardForUpdateAsync(Guid tenantId, Guid id)
    {
        var card = await _db.QueryFirstOrDefaultAsync<GiftCardRow>(@"
            SELECT id AS Id, code AS Code, balance AS Balance, currency AS Currency,
                   status AS Status, expires_at AS ExpiresAt
            FROM gift_cards WHERE id = @Id AND tenant_id = @TenantId",
            new { Id = id, TenantId = tenantId });
        if (card == null) throw new InvalidOperationException("Gift card not found.");
        return card;
    }

    private static void EnsureRedeemable(GiftCardRow card)
    {
        if (!string.Equals(card.Status, "Active", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Gift card is {card.Status}.");
        if (card.ExpiresAt.HasValue && card.ExpiresAt.Value < DateTime.UtcNow)
            throw new InvalidOperationException("Gift card has expired.");
        if (card.Balance <= 0)
            throw new InvalidOperationException("Gift card has no remaining balance.");
    }

    private async Task<string> ResolveCurrencyAsync(string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested))
            return requested.Trim().ToUpperInvariant();
        var cfg = await _storeSettings.GetCurrencySettingsAsync();
        return StoreCurrencyFx.PaymentCode(cfg.DefaultRegion).ToUpperInvariant();
    }

    private static string NormalizeCode(string code) =>
        code.Trim().ToUpperInvariant().Replace(" ", "");

    private static string GenerateCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var bytes = RandomNumberGenerator.GetBytes(12);
        var sb = new StringBuilder(14);
        for (var i = 0; i < bytes.Length; i++)
        {
            if (i == 4 || i == 8) sb.Append('-');
            sb.Append(alphabet[bytes[i] % alphabet.Length]);
        }
        return sb.ToString();
    }

    private sealed class GiftCardRow
    {
        public Guid Id { get; set; }
        public string Code { get; set; } = "";
        public decimal Balance { get; set; }
        public string Currency { get; set; } = "USD";
        public string Status { get; set; } = "";
        public DateTime? ExpiresAt { get; set; }
    }
}

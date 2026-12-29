using System.Data;
using Dapper;
using ECommerce.DTOs;
using Stripe.Checkout;

namespace ECommerce.Services;

public interface IGiftCardPurchaseService
{
    Task<PurchaseGiftCardCheckoutResponse> StartCheckoutAsync(
        Guid tenantId,
        PurchaseGiftCardCheckoutRequest request,
        Guid? purchaserUserId);

    Task<GiftCardPurchaseResultResponse?> ResolveSessionAsync(Guid tenantId, string sessionId);

    /// <summary>Idempotent fulfill from Stripe webhook / resolve.</summary>
    Task<GiftCardPurchaseResultResponse?> TryFulfillBySessionIdAsync(string sessionId);

    Task<GiftCardPurchaseResultResponse?> TryFulfillByPaymentIntentIdAsync(string paymentIntentId);
}

public class GiftCardPurchaseService : IGiftCardPurchaseService
{
    private readonly IDbConnection _db;
    private readonly IGiftCardService _giftCards;
    private readonly IEntitlementService _entitlements;
    private readonly IStripeService _stripe;
    private readonly IEmailService _email;
    private readonly IConfiguration _config;
    private readonly IStoreSettingsService _storeSettings;

    public GiftCardPurchaseService(
        IDbConnection db,
        IGiftCardService giftCards,
        IEntitlementService entitlements,
        IStripeService stripe,
        IEmailService email,
        IConfiguration config,
        IStoreSettingsService storeSettings)
    {
        _db = db;
        _giftCards = giftCards;
        _entitlements = entitlements;
        _stripe = stripe;
        _email = email;
        _config = config;
        _storeSettings = storeSettings;
    }

    public async Task<PurchaseGiftCardCheckoutResponse> StartCheckoutAsync(
        Guid tenantId,
        PurchaseGiftCardCheckoutRequest request,
        Guid? purchaserUserId)
    {
        await _entitlements.EnsureAllowedAsync(tenantId, "gift_cards");

        var amount = Math.Round(request.Amount, 2, MidpointRounding.AwayFromZero);
        if (amount < 5m || amount > 1000m)
            throw new InvalidOperationException("Gift card amount must be between 5 and 1000 in catalog units.");

        var currencyCfg = await _storeSettings.GetCurrencySettingsAsync();
        var region = ECommerce.Utils.StoreCurrencyFx.NormalizeRegion(currencyCfg.DefaultRegion);
        var currency = ECommerce.Utils.StoreCurrencyFx.PaymentCode(region).ToUpperInvariant();
        var chargeAmount = ECommerce.Utils.StoreCurrencyFx.FromUsd(amount, region);
        var recipient = string.IsNullOrWhiteSpace(request.RecipientEmail) ? null : request.RecipientEmail.Trim();
        var purchaser = string.IsNullOrWhiteSpace(request.PurchaserEmail) ? null : request.PurchaserEmail.Trim();
        if (purchaser == null && recipient != null) purchaser = recipient;

        var purchaseId = Guid.NewGuid();
        await _db.ExecuteAsync(@"
            INSERT INTO gift_card_purchases (
                id, tenant_id, amount, currency, recipient_email, purchaser_email,
                purchaser_user_id, note, status)
            VALUES (
                @Id, @TenantId, @Amount, @Currency, @Recipient, @Purchaser,
                @UserId, @Note, 'Pending')",
            new
            {
                Id = purchaseId,
                TenantId = tenantId,
                Amount = amount,
                Currency = currency,
                Recipient = recipient,
                Purchaser = purchaser,
                UserId = purchaserUserId,
                Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim()
            });

        var frontend = (_config["FrontendUrl"] ?? "http://localhost:3000").TrimEnd('/');
        var success = string.IsNullOrWhiteSpace(request.SuccessUrl)
            ? $"{frontend}/gift-cards/success?session_id={{CHECKOUT_SESSION_ID}}"
            : request.SuccessUrl!.Trim();
        var cancel = string.IsNullOrWhiteSpace(request.CancelUrl)
            ? $"{frontend}/gift-cards"
            : request.CancelUrl!.Trim();

        var session = await _stripe.CreateGiftCardCheckoutSessionAsync(
            chargeAmount,
            currency.ToLowerInvariant(),
            purchaseId,
            tenantId,
            success,
            cancel,
            purchaser ?? recipient);

        await _db.ExecuteAsync(@"
            UPDATE gift_card_purchases
            SET stripe_session_id = @SessionId
            WHERE id = @Id AND tenant_id = @TenantId",
            new { SessionId = session.SessionId, Id = purchaseId, TenantId = tenantId });

        if (string.IsNullOrWhiteSpace(session.Url))
            throw new InvalidOperationException("Stripe did not return a checkout URL.");

        return new PurchaseGiftCardCheckoutResponse
        {
            PurchaseId = purchaseId,
            SessionId = session.SessionId,
            Url = session.Url
        };
    }

    public async Task<GiftCardPurchaseResultResponse?> ResolveSessionAsync(Guid tenantId, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return null;
        var session = await _stripe.GetCheckoutSessionAsync(sessionId.Trim());
        if (session.PaymentIntentId != null)
        {
            await _db.ExecuteAsync(@"
                UPDATE gift_card_purchases
                SET stripe_payment_intent_id = COALESCE(stripe_payment_intent_id, @Pi)
                WHERE stripe_session_id = @Sid AND tenant_id = @TenantId",
                new { Pi = session.PaymentIntentId, Sid = session.Id, TenantId = tenantId });
        }

        if (string.Equals(session.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase)
            || string.Equals(session.Status, "complete", StringComparison.OrdinalIgnoreCase))
        {
            await TryFulfillBySessionIdAsync(session.Id);
        }

        return await GetResultBySessionAsync(tenantId, session.Id);
    }

    public async Task<GiftCardPurchaseResultResponse?> TryFulfillBySessionIdAsync(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return null;
        var row = await _db.QueryFirstOrDefaultAsync<PurchaseRow>(@"
            SELECT id AS Id, tenant_id AS TenantId, amount AS Amount, currency AS Currency,
                   recipient_email AS RecipientEmail, purchaser_email AS PurchaserEmail,
                   purchaser_user_id AS PurchaserUserId, note AS Note, status AS Status,
                   gift_card_id AS GiftCardId, stripe_session_id AS StripeSessionId,
                   stripe_payment_intent_id AS StripePaymentIntentId
            FROM gift_card_purchases
            WHERE stripe_session_id = @Sid",
            new { Sid = sessionId.Trim() });
        if (row == null) return null;
        return await FulfillAsync(row);
    }

    public async Task<GiftCardPurchaseResultResponse?> TryFulfillByPaymentIntentIdAsync(string paymentIntentId)
    {
        if (string.IsNullOrWhiteSpace(paymentIntentId)) return null;
        var row = await _db.QueryFirstOrDefaultAsync<PurchaseRow>(@"
            SELECT id AS Id, tenant_id AS TenantId, amount AS Amount, currency AS Currency,
                   recipient_email AS RecipientEmail, purchaser_email AS PurchaserEmail,
                   purchaser_user_id AS PurchaserUserId, note AS Note, status AS Status,
                   gift_card_id AS GiftCardId, stripe_session_id AS StripeSessionId,
                   stripe_payment_intent_id AS StripePaymentIntentId
            FROM gift_card_purchases
            WHERE stripe_payment_intent_id = @Pi",
            new { Pi = paymentIntentId.Trim() });
        if (row == null) return null;
        return await FulfillAsync(row);
    }

    private async Task<GiftCardPurchaseResultResponse> FulfillAsync(PurchaseRow row)
    {
        if (string.Equals(row.Status, "Fulfilled", StringComparison.OrdinalIgnoreCase)
            && row.GiftCardId.HasValue)
        {
            var existing = await _giftCards.GetAsync(row.TenantId, row.GiftCardId.Value);
            return ToResult(row, existing);
        }

        if (!string.Equals(row.Status, "Pending", StringComparison.OrdinalIgnoreCase))
        {
            return ToResult(row, null);
        }

        var issued = await _giftCards.IssueAsync(
            row.TenantId,
            new IssueGiftCardRequest
            {
                Amount = row.Amount,
                Currency = row.Currency,
                RecipientEmail = row.RecipientEmail,
                RecipientUserId = row.PurchaserUserId,
                Note = string.IsNullOrWhiteSpace(row.Note)
                    ? $"Purchased online ({row.Id:N})"
                    : row.Note
            },
            row.PurchaserUserId);

        await _db.ExecuteAsync(@"
            UPDATE gift_card_purchases
            SET status = 'Fulfilled', gift_card_id = @CardId, fulfilled_at = CURRENT_TIMESTAMP
            WHERE id = @Id AND tenant_id = @TenantId AND status = 'Pending'",
            new { CardId = issued.Id, Id = row.Id, TenantId = row.TenantId });

        var notify = row.RecipientEmail ?? row.PurchaserEmail;
        if (!string.IsNullOrWhiteSpace(notify))
        {
            try
            {
                var region = ECommerce.Utils.StoreCurrencyFx.RegionFromPaymentCode(issued.Currency);
                var balanceLabel = ECommerce.Utils.StoreCurrencyFx.Format(issued.Balance, region);
                var subject = $"Your gift card ({balanceLabel})";
                var body =
                    $"Your gift card code is {issued.Code}. Balance: {balanceLabel}. " +
                    "Use it at checkout.";
                var brand = EmailBrandOptions.FromConfiguration(_config);
                var html = EmailTemplates.Layout(
                    brand,
                    "Your gift card",
                    EmailTemplates.Card(
                        EmailTemplates.Paragraph(EmailTemplates.Encode(body)) +
                        EmailTemplates.DataTable(
                            EmailTemplates.DataRow("Code", EmailTemplates.Encode(issued.Code), true) +
                            EmailTemplates.DataRow(
                                "Balance",
                                EmailTemplates.Encode(balanceLabel)))));
                await _email.SendEmailAsync(notify!, subject, body, html);
            }
            catch
            {
                // Purchase still fulfilled; email is best-effort.
            }
        }

        row.Status = "Fulfilled";
        row.GiftCardId = issued.Id;
        return ToResult(row, issued);
    }

    private async Task<GiftCardPurchaseResultResponse?> GetResultBySessionAsync(Guid tenantId, string sessionId)
    {
        var row = await _db.QueryFirstOrDefaultAsync<PurchaseRow>(@"
            SELECT id AS Id, tenant_id AS TenantId, amount AS Amount, currency AS Currency,
                   recipient_email AS RecipientEmail, purchaser_email AS PurchaserEmail,
                   purchaser_user_id AS PurchaserUserId, note AS Note, status AS Status,
                   gift_card_id AS GiftCardId, stripe_session_id AS StripeSessionId,
                   stripe_payment_intent_id AS StripePaymentIntentId
            FROM gift_card_purchases
            WHERE stripe_session_id = @Sid AND tenant_id = @TenantId",
            new { Sid = sessionId, TenantId = tenantId });
        if (row == null) return null;
        GiftCardResponse? card = null;
        if (row.GiftCardId.HasValue)
            card = await _giftCards.GetAsync(tenantId, row.GiftCardId.Value);
        return ToResult(row, card);
    }

    private static GiftCardPurchaseResultResponse ToResult(PurchaseRow row, GiftCardResponse? card) =>
        new()
        {
            PurchaseId = row.Id,
            Status = row.Status,
            Amount = row.Amount,
            Currency = row.Currency,
            Code = card?.Code,
            Balance = card?.Balance,
            RecipientEmail = row.RecipientEmail
        };

    private sealed class PurchaseRow
    {
        public Guid Id { get; set; }
        public Guid TenantId { get; set; }
        public decimal Amount { get; set; }
        public string Currency { get; set; } = "USD";
        public string? RecipientEmail { get; set; }
        public string? PurchaserEmail { get; set; }
        public Guid? PurchaserUserId { get; set; }
        public string? Note { get; set; }
        public string Status { get; set; } = "Pending";
        public Guid? GiftCardId { get; set; }
        public string? StripeSessionId { get; set; }
        public string? StripePaymentIntentId { get; set; }
    }
}

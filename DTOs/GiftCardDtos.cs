using System.ComponentModel.DataAnnotations;

namespace ECommerce.DTOs;

public class GiftCardResponse
{
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public decimal InitialBalance { get; set; }
    public decimal Balance { get; set; }
    public string Currency { get; set; } = "USD";
    public string Status { get; set; } = "Active";
    public string? RecipientEmail { get; set; }
    public Guid? RecipientUserId { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class GiftCardLedgerEntryResponse
{
    public Guid Id { get; set; }
    public string EntryType { get; set; } = "";
    public decimal Amount { get; set; }
    public decimal BalanceAfter { get; set; }
    public Guid? OrderId { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class IssueGiftCardRequest
{
    [Range(0.01, 100000)]
    public decimal Amount { get; set; }

    [MaxLength(8)]
    public string Currency { get; set; } = "USD";

    [MaxLength(256), EmailAddress]
    public string? RecipientEmail { get; set; }

    public Guid? RecipientUserId { get; set; }

    public DateTime? ExpiresAt { get; set; }

    [MaxLength(500)]
    public string? Note { get; set; }

    /// <summary>Optional custom code; generated when empty.</summary>
    [MaxLength(40)]
    public string? Code { get; set; }
}

public class AdjustGiftCardRequest
{
    /// <summary>Positive credits the card; negative debits (cannot go below zero).</summary>
    [Range(-100000, 100000)]
    public decimal Amount { get; set; }

    [MaxLength(500)]
    public string? Note { get; set; }
}

public class PreviewGiftCardRequest
{
    [Required, MaxLength(40)]
    public string Code { get; set; } = "";

    [Range(0, 1000000)]
    public decimal OrderTotal { get; set; }
}

public class PreviewGiftCardResponse
{
    public string Code { get; set; } = "";
    public decimal Balance { get; set; }
    public decimal ApplicableAmount { get; set; }
    public string Currency { get; set; } = "USD";
    public string Status { get; set; } = "";
}

public class StoreCreditBalanceResponse
{
    public decimal Balance { get; set; }
    public string Currency { get; set; } = "USD";
}

public class LookupGiftCardRequest
{
    [Required, MaxLength(40)]
    public string Code { get; set; } = "";
}

public class LookupGiftCardResponse
{
    public string MaskedCode { get; set; } = "";
    public decimal Balance { get; set; }
    public string Currency { get; set; } = "USD";
    public string Status { get; set; } = "";
    public DateTime? ExpiresAt { get; set; }
}

public class PurchaseGiftCardCheckoutRequest
{
    [Range(5, 1000)]
    public decimal Amount { get; set; }

    [MaxLength(8)]
    public string Currency { get; set; } = "USD";

    [MaxLength(256), EmailAddress]
    public string? RecipientEmail { get; set; }

    [MaxLength(256), EmailAddress]
    public string? PurchaserEmail { get; set; }

    [MaxLength(500)]
    public string? Note { get; set; }

    [MaxLength(500)]
    public string? SuccessUrl { get; set; }

    [MaxLength(500)]
    public string? CancelUrl { get; set; }
}

public class PurchaseGiftCardCheckoutResponse
{
    public Guid PurchaseId { get; set; }
    public string SessionId { get; set; } = "";
    public string Url { get; set; } = "";
}

public class GiftCardPurchaseResultResponse
{
    public Guid PurchaseId { get; set; }
    public string Status { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "USD";
    public string? Code { get; set; }
    public decimal? Balance { get; set; }
    public string? RecipientEmail { get; set; }
}

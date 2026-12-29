using System.ComponentModel.DataAnnotations;

namespace ECommerce.DTOs;

public class OrderReturnItemResponse
{
    public Guid Id { get; set; }
    public Guid ReturnId { get; set; }
    public Guid OrderItemId { get; set; }
    public Guid ProductId { get; set; }
    public string ProductName { get; set; } = "";
    public string? Sku { get; set; }
    public string? Barcode { get; set; }
    public int Quantity { get; set; }
    public int ReceivedQuantity { get; set; }
    public decimal UnitPrice { get; set; }
    public string? SelectedColor { get; set; }
    public string? SelectedSize { get; set; }
    public bool Restock { get; set; } = true;
}

public class OrderReturnResponse
{
    public Guid Id { get; set; }
    public string? ReturnCode { get; set; }
    public Guid OrderId { get; set; }
    public string? OrderCode { get; set; }
    public Guid? UserId { get; set; }
    public string Reason { get; set; } = "";
    public string? Notes { get; set; }
    public string Status { get; set; } = "Requested";
    public string? AdminNote { get; set; }
    public decimal? RefundAmount { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public DateTime? RefundedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<OrderReturnItemResponse> Items { get; set; } = new();
}

public class CreateOrderReturnItemRequest
{
    public Guid OrderItemId { get; set; }
    public int Quantity { get; set; }
}

public class GuestOrderLookupRequest
{
    [Required, MaxLength(40)]
    public string OrderCode { get; set; } = "";

    [Required, EmailAddress, MaxLength(255)]
    public string Email { get; set; } = "";
}

public class GuestCreateOrderReturnRequest : CreateOrderReturnRequest
{
    [Required, EmailAddress, MaxLength(255)]
    public string Email { get; set; } = "";
}

public class GuestCancelReturnRequest
{
    [Required, EmailAddress, MaxLength(255)]
    public string Email { get; set; } = "";
}

public class CreateOrderReturnRequest
{
    [Required, MinLength(3), MaxLength(500)]
    public string Reason { get; set; } = "";

    [MaxLength(1000)]
    public string? Notes { get; set; }

    /// <summary>Lines to return. Empty means every remaining unit on the order.</summary>
    public List<CreateOrderReturnItemRequest>? Items { get; set; }
}

public class ReceiveOrderReturnItemRequest
{
    public Guid Id { get; set; }
    public int ReceivedQuantity { get; set; }
    public bool Restock { get; set; } = true;
}

public class UpdateOrderReturnStatusRequest
{
    [Required, MaxLength(20)]
    public string Status { get; set; } = "";

    [MaxLength(1000)]
    public string? AdminNote { get; set; }

    public List<ReceiveOrderReturnItemRequest>? Items { get; set; }
}

public class ReturnScanMatch
{
    public Guid ProductId { get; set; }
    public string ProductName { get; set; } = "";
    public string? Sku { get; set; }
    public string? Barcode { get; set; }
    public string? Color { get; set; }
    public string? Size { get; set; }
    public Guid? ReturnItemId { get; set; }
}

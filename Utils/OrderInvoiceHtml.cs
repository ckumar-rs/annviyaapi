using System.Net;
using ECommerce.Services;

namespace ECommerce.Utils;

public static class OrderInvoiceHtml
{
    public static string Build(AdminOrderDetailResponse order, string? storeBrandName = null, string? currencyRegion = null)
    {
        var region = StoreCurrencyFx.NormalizeRegion(currencyRegion);
        string Money(decimal amountUsd) => StoreCurrencyFx.Format(amountUsd, region);
        var brand = WebUtility.HtmlEncode(
            string.IsNullOrWhiteSpace(storeBrandName) ? "Store" : storeBrandName.Trim());
        var orderCode = WebUtility.HtmlEncode(
            order.OrderCode ?? order.Id.ToString()[..8].ToUpperInvariant());
        var customerName = WebUtility.HtmlEncode(order.UserName ?? order.GuestName ?? "Guest");
        var customerEmail = WebUtility.HtmlEncode(order.UserEmail ?? order.GuestEmail ?? "N/A");
        var orderDate = order.CreatedAt.ToString("MMMM dd, yyyy");
        var orderTime = order.CreatedAt.ToString("hh:mm tt");

        var itemsHtml = string.Join("", order.OrderItems.Select(item =>
        {
            var name = WebUtility.HtmlEncode(item.Product?.Name ?? "Product");
            var line = item.Price * item.Quantity;
            return $@"
            <tr>
                <td style='padding: 10px; border-bottom: 1px solid #eee;'>{name}</td>
                <td style='padding: 10px; border-bottom: 1px solid #eee; text-align: center;'>{item.Quantity}</td>
                <td style='padding: 10px; border-bottom: 1px solid #eee; text-align: right;'>{Money(item.Price)}</td>
                <td style='padding: 10px; border-bottom: 1px solid #eee; text-align: right;'>{Money(line)}</td>
            </tr>";
        }));

        var merchandise = order.OrderItems.Sum(i => i.Price * i.Quantity);
        var tax = order.TaxAmount;
        var shipping = order.ShippingAmount;
        var discount = order.DiscountAmount > 0
            ? order.DiscountAmount
            : Math.Max(0, merchandise + tax + shipping - order.TotalAmount);

        var breakdown = $@"
                <tr>
                    <td colspan='3' style='padding: 8px; text-align: right;'>Subtotal:</td>
                    <td style='padding: 8px; text-align: right;'>{Money(merchandise)}</td>
                </tr>";
        if (discount > 0)
        {
            breakdown += $@"
                <tr>
                    <td colspan='3' style='padding: 8px; text-align: right;'>Discount:</td>
                    <td style='padding: 8px; text-align: right;'>-{Money(discount)}</td>
                </tr>";
        }

        if (shipping > 0)
        {
            breakdown += $@"
                <tr>
                    <td colspan='3' style='padding: 8px; text-align: right;'>Shipping:</td>
                    <td style='padding: 8px; text-align: right;'>{Money(shipping)}</td>
                </tr>";
        }

        if (tax > 0)
        {
            breakdown += $@"
                <tr>
                    <td colspan='3' style='padding: 8px; text-align: right;'>Tax:</td>
                    <td style='padding: 8px; text-align: right;'>{Money(tax)}</td>
                </tr>";
        }

        return $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset='utf-8'>
    <title>Invoice - {orderCode}</title>
    <style>
        body {{ font-family: system-ui, sans-serif; margin: 0; padding: 20px; color: #222; }}
        .invoice-container {{ max-width: 800px; margin: 0 auto; background: white; padding: 30px; }}
        .header {{ display: flex; justify-content: space-between; margin-bottom: 30px; padding-bottom: 20px; border-bottom: 2px solid #333; }}
        table {{ width: 100%; border-collapse: collapse; margin-bottom: 20px; }}
        th {{ background: #f5f5f5; padding: 12px; text-align: left; border-bottom: 2px solid #333; }}
        .total-row {{ font-size: 18px; font-weight: bold; background: #f9f9f9; }}
        .footer {{ margin-top: 40px; padding-top: 20px; border-top: 1px solid #eee; text-align: center; color: #666; font-size: 12px; }}
    </style>
</head>
<body>
    <div class='invoice-container'>
        <div class='header'>
            <div>
                <h1 style='margin:0'>{brand}</h1>
                <p>Order invoice</p>
            </div>
            <div style='text-align:right'>
                <h2 style='margin:0;color:#666'>INVOICE</h2>
                <p><strong>Invoice #:</strong> {orderCode}</p>
                <p><strong>Date:</strong> {orderDate} {orderTime}</p>
            </div>
        </div>
        <div style='display:flex;justify-content:space-between;margin-bottom:24px'>
            <div>
                <h3>Bill To</h3>
                <p><strong>{customerName}</strong></p>
                <p>{customerEmail}</p>
            </div>
            <div>
                <h3>Order</h3>
                <p><strong>Status:</strong> {WebUtility.HtmlEncode(order.Status)}</p>
                <p><strong>Payment:</strong> {WebUtility.HtmlEncode(order.PaymentMethod ?? "—")}</p>
            </div>
        </div>
        <table>
            <thead>
                <tr>
                    <th>Item</th>
                    <th style='text-align:center'>Qty</th>
                    <th style='text-align:right'>Unit</th>
                    <th style='text-align:right'>Line</th>
                </tr>
            </thead>
            <tbody>
                {itemsHtml}
                {breakdown}
                <tr class='total-row'>
                    <td colspan='3' style='padding: 15px; text-align: right;'>Total:</td>
                    <td style='padding: 15px; text-align: right;'>{Money(order.TotalAmount)}</td>
                </tr>
            </tbody>
        </table>
        <div class='footer'>
            <p>Thank you for shopping with {brand}.</p>
        </div>
    </div>
</body>
</html>";
    }
}

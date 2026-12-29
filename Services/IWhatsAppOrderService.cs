using ECommerce.DTOs;

namespace ECommerce.Services;

public interface IWhatsAppOrderService
{
    Task<WhatsAppSettingsResponse> GetSettingsAsync();

    Task<WhatsAppSettingsResponse> UpdateSettingsAsync(UpdateWhatsAppSettingsRequest request);

    Task<MetaMessagingSettingsResponse> GetMetaSettingsAsync();

    Task<MetaMessagingSettingsResponse> UpdateMetaSettingsAsync(UpdateMetaMessagingSettingsRequest request);

    Task<ChatOrderChannelsResponse> GetPublicOrderChannelsAsync();

    Task<bool> VerifyWebhookAsync(string? mode, string? verifyToken);

    Task<bool> ValidateSignatureAsync(string rawBody, string? signatureHeader);

    Task<bool> VerifyMetaWebhookAsync(string? mode, string? verifyToken);

    Task<bool> ValidateMetaSignatureAsync(string rawBody, string? signatureHeader);

    Task HandleWebhookAsync(string rawBody);

    Task HandleMetaWebhookAsync(string rawBody);

    Task<WhatsAppSimulateResponse> HandleInboundAsync(
        string fromPhone,
        string text,
        string? profileName,
        string? messageId,
        bool sendReplies,
        string? channel = null);
}

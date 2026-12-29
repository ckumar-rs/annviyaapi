namespace ECommerce.DTOs;

public record WhatsAppSettingsResponse(
    bool Enabled,
    string Provider,
    string PhoneNumberId,
    string BusinessPhone,
    string DefaultCountry,
    bool VerifyTokenSet,
    bool AccessTokenSet,
    bool AppSecretSet,
    string WebhookPath);

public record UpdateWhatsAppSettingsRequest(
    bool Enabled,
    string? PhoneNumberId,
    string? BusinessPhone,
    string? DefaultCountry,
    string? VerifyToken,
    string? AccessToken,
    string? AppSecret);

public record WhatsAppSimulateRequest(
    string From,
    string Text,
    string? Name = null,
    string? MessageId = null);

public record WhatsAppSimulateResponse(
    string Phone,
    string State,
    IReadOnlyList<string> Replies);

public record ChatOrderChannelPublic(
    bool Enabled,
    string Label,
    string? Href);

public record ChatOrderChannelsResponse(
    string Greeting,
    ChatOrderChannelPublic WhatsApp,
    ChatOrderChannelPublic Facebook,
    ChatOrderChannelPublic Instagram);

public record ChatOrderMessageRequest(
    string Channel,
    string From,
    string Text,
    string? Name = null);

namespace ECommerce.DTOs;

public record MetaMessagingSettingsResponse(
    bool FacebookEnabled,
    bool InstagramEnabled,
    string PageId,
    string InstagramAccountId,
    bool PageAccessTokenSet,
    bool VerifyTokenSet,
    bool AppSecretSet,
    string WebhookPath,
    string PageUsername,
    string InstagramUsername);

public record UpdateMetaMessagingSettingsRequest(
    bool FacebookEnabled,
    bool InstagramEnabled,
    string? PageId,
    string? InstagramAccountId,
    string? PageAccessToken,
    string? VerifyToken,
    string? AppSecret,
    string? PageUsername = null,
    string? InstagramUsername = null);

public record MetaSimulateRequest(
    string Channel,
    string From,
    string Text,
    string? Name = null,
    string? MessageId = null);

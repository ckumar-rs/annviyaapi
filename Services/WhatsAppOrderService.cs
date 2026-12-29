using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using ECommerce.DTOs;
using ECommerce.Models;
using ECommerce.Utils;

namespace ECommerce.Services;

public class WhatsAppOrderService : IWhatsAppOrderService
{
    public const string EnabledKey = "whatsapp_enabled";
    public const string ProviderKey = "whatsapp_provider";
    public const string VerifyTokenKey = "whatsapp_verify_token";
    public const string AccessTokenKey = "whatsapp_access_token";
    public const string PhoneNumberIdKey = "whatsapp_phone_number_id";
    public const string AppSecretKey = "whatsapp_app_secret";
    public const string BusinessPhoneKey = "whatsapp_business_phone";
    public const string DefaultCountryKey = "whatsapp_default_country";
    public const string FacebookEnabledKey = "facebook_enabled";
    public const string InstagramEnabledKey = "instagram_enabled";
    public const string FacebookPageIdKey = "facebook_page_id";
    public const string FacebookPageUsernameKey = "facebook_page_username";
    public const string InstagramAccountIdKey = "instagram_account_id";
    public const string InstagramUsernameKey = "instagram_username";
    public const string FacebookPageAccessTokenKey = "facebook_page_access_token";
    public const string FacebookVerifyTokenKey = "facebook_verify_token";
    public const string FacebookAppSecretKey = "facebook_app_secret";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly IDbConnection _connection;
    private readonly ITenantContext _tenantContext;
    private readonly IProductService _products;
    private readonly IGuestService _guest;
    private readonly IStoreSettingsService _storeSettings;
    private readonly IPlatformSecretProtector _protector;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<WhatsAppOrderService> _logger;

    private Guid TenantId => TenantScope.TenantId(_tenantContext);

    public WhatsAppOrderService(
        IDbConnection connection,
        ITenantContext tenantContext,
        IProductService products,
        IGuestService guest,
        IStoreSettingsService storeSettings,
        IPlatformSecretProtector protector,
        IHttpClientFactory httpClientFactory,
        IHostEnvironment environment,
        ILogger<WhatsAppOrderService> logger)
    {
        _connection = connection;
        _tenantContext = tenantContext;
        _products = products;
        _guest = guest;
        _storeSettings = storeSettings;
        _protector = protector;
        _httpClientFactory = httpClientFactory;
        _environment = environment;
        _logger = logger;
    }

    public async Task<WhatsAppSettingsResponse> GetSettingsAsync()
    {
        var rows = await LoadSettingsAsync();
        return ToSettingsResponse(rows);
    }

    public async Task<WhatsAppSettingsResponse> UpdateSettingsAsync(UpdateWhatsAppSettingsRequest request)
    {
        var country = string.IsNullOrWhiteSpace(request.DefaultCountry)
            ? "IN"
            : request.DefaultCountry.Trim().ToUpperInvariant();
        if (country.Length != 2)
        {
            throw new ArgumentException("Default country must be a 2-letter ISO code.");
        }

        await UpsertAsync(EnabledKey, request.Enabled ? "true" : "false");
        await UpsertAsync(ProviderKey, "meta");
        await UpsertAsync(PhoneNumberIdKey, (request.PhoneNumberId ?? string.Empty).Trim());
        await UpsertAsync(BusinessPhoneKey, (request.BusinessPhone ?? string.Empty).Trim());
        await UpsertAsync(DefaultCountryKey, country);

        if (!string.IsNullOrWhiteSpace(request.VerifyToken))
        {
            await UpsertAsync(VerifyTokenKey, _protector.Protect(request.VerifyToken.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(request.AccessToken))
        {
            await UpsertAsync(AccessTokenKey, _protector.Protect(request.AccessToken.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(request.AppSecret))
        {
            await UpsertAsync(AppSecretKey, _protector.Protect(request.AppSecret.Trim()));
        }

        var rows = await LoadSettingsAsync();
        if (request.Enabled)
        {
            if (string.IsNullOrWhiteSpace(Read(rows, PhoneNumberIdKey))
                || string.IsNullOrWhiteSpace(Unprotect(Read(rows, AccessTokenKey)))
                || string.IsNullOrWhiteSpace(Unprotect(Read(rows, VerifyTokenKey))))
            {
                throw new ArgumentException(
                    "Phone number ID, access token, and verify token are required to enable WhatsApp ordering.");
            }
        }

        return ToSettingsResponse(rows);
    }

    public async Task<MetaMessagingSettingsResponse> GetMetaSettingsAsync()
    {
        var rows = await LoadSettingsAsync();
        return ToMetaSettingsResponse(rows);
    }

    public async Task<MetaMessagingSettingsResponse> UpdateMetaSettingsAsync(UpdateMetaMessagingSettingsRequest request)
    {
        await UpsertAsync(FacebookEnabledKey, request.FacebookEnabled ? "true" : "false");
        await UpsertAsync(InstagramEnabledKey, request.InstagramEnabled ? "true" : "false");
        await UpsertAsync(FacebookPageIdKey, (request.PageId ?? string.Empty).Trim());
        await UpsertAsync(FacebookPageUsernameKey, ChatOrderLinks.NormalizeHandle(request.PageUsername) ?? string.Empty);
        await UpsertAsync(InstagramAccountIdKey, (request.InstagramAccountId ?? string.Empty).Trim());
        await UpsertAsync(InstagramUsernameKey, ChatOrderLinks.NormalizeHandle(request.InstagramUsername) ?? string.Empty);

        if (!string.IsNullOrWhiteSpace(request.PageAccessToken))
        {
            await UpsertAsync(FacebookPageAccessTokenKey, _protector.Protect(request.PageAccessToken.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(request.VerifyToken))
        {
            await UpsertAsync(FacebookVerifyTokenKey, _protector.Protect(request.VerifyToken.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(request.AppSecret))
        {
            await UpsertAsync(FacebookAppSecretKey, _protector.Protect(request.AppSecret.Trim()));
        }

        var rows = await LoadSettingsAsync();
        if (request.FacebookEnabled || request.InstagramEnabled)
        {
            var pageToken = Unprotect(Read(rows, FacebookPageAccessTokenKey));
            var verify = FirstNonEmpty(
                Unprotect(Read(rows, FacebookVerifyTokenKey)),
                Unprotect(Read(rows, VerifyTokenKey)));
            if (string.IsNullOrWhiteSpace(Read(rows, FacebookPageIdKey))
                || string.IsNullOrWhiteSpace(pageToken)
                || string.IsNullOrWhiteSpace(verify))
            {
                throw new ArgumentException(
                    "Facebook Page ID, Page access token, and a verify token are required to enable Messenger or Instagram ordering.");
            }
        }

        return ToMetaSettingsResponse(rows);
    }

    public async Task<ChatOrderChannelsResponse> GetPublicOrderChannelsAsync()
    {
        var rows = await LoadSettingsAsync();
        var whatsappEnabled = IsTrue(Read(rows, EnabledKey));
        var facebookEnabled = IsTrue(Read(rows, FacebookEnabledKey));
        var instagramEnabled = IsTrue(Read(rows, InstagramEnabledKey));
        return new ChatOrderChannelsResponse(
            ChatOrderLinks.Greeting,
            new ChatOrderChannelPublic(
                whatsappEnabled,
                "WhatsApp",
                whatsappEnabled ? ChatOrderLinks.WhatsAppHref(Read(rows, BusinessPhoneKey)) : null),
            new ChatOrderChannelPublic(
                facebookEnabled,
                "Facebook",
                facebookEnabled
                    ? ChatOrderLinks.MessengerHref(
                        Read(rows, FacebookPageUsernameKey),
                        Read(rows, FacebookPageIdKey))
                    : null),
            new ChatOrderChannelPublic(
                instagramEnabled,
                "Instagram",
                instagramEnabled ? ChatOrderLinks.InstagramHref(Read(rows, InstagramUsernameKey)) : null));
    }

    public async Task<bool> VerifyWebhookAsync(string? mode, string? verifyToken)
    {
        if (!string.Equals(mode, "subscribe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var stored = Unprotect(await GetSettingAsync(VerifyTokenKey));
        return !string.IsNullOrWhiteSpace(stored)
            && string.Equals(stored, verifyToken, StringComparison.Ordinal);
    }

    public async Task<bool> ValidateSignatureAsync(string rawBody, string? signatureHeader)
    {
        var secret = Unprotect(await GetSettingAsync(AppSecretKey));
        if (string.IsNullOrWhiteSpace(secret))
        {
            return _environment.IsDevelopment();
        }

        if (string.IsNullOrWhiteSpace(signatureHeader)
            || !signatureHeader.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var provided = signatureHeader["sha256=".Length..].Trim();
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(rawBody ?? string.Empty));
        var expected = Convert.ToHexString(hash).ToLowerInvariant();
        var actual = provided.ToLowerInvariant();
        if (expected.Length != actual.Length)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected),
            Encoding.ASCII.GetBytes(actual));
    }

    public async Task<bool> VerifyMetaWebhookAsync(string? mode, string? verifyToken)
    {
        if (!string.Equals(mode, "subscribe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var stored = FirstNonEmpty(
            Unprotect(await GetSettingAsync(FacebookVerifyTokenKey)),
            Unprotect(await GetSettingAsync(VerifyTokenKey)));
        return !string.IsNullOrWhiteSpace(stored)
            && string.Equals(stored, verifyToken, StringComparison.Ordinal);
    }

    public async Task<bool> ValidateMetaSignatureAsync(string rawBody, string? signatureHeader)
    {
        var secret = FirstNonEmpty(
            Unprotect(await GetSettingAsync(FacebookAppSecretKey)),
            Unprotect(await GetSettingAsync(AppSecretKey)));
        if (string.IsNullOrWhiteSpace(secret))
        {
            return _environment.IsDevelopment();
        }

        return ValidateSignatureWithSecret(rawBody, signatureHeader, secret);
    }

    private static bool ValidateSignatureWithSecret(string rawBody, string? signatureHeader, string secret)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader)
            || !signatureHeader.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var provided = signatureHeader["sha256=".Length..].Trim();
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(rawBody ?? string.Empty));
        var expected = Convert.ToHexString(hash).ToLowerInvariant();
        var actual = provided.ToLowerInvariant();
        if (expected.Length != actual.Length)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected),
            Encoding.ASCII.GetBytes(actual));
    }

    public async Task HandleWebhookAsync(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return;
        }

        using var doc = JsonDocument.Parse(rawBody);
        var root = doc.RootElement;
        var metaObject = root.TryGetProperty("object", out var objectEl) ? objectEl.GetString() : null;
        if (string.Equals(metaObject, "page", StringComparison.OrdinalIgnoreCase)
            || string.Equals(metaObject, "instagram", StringComparison.OrdinalIgnoreCase))
        {
            await HandleMetaWebhookAsync(rawBody);
            return;
        }

        if (root.TryGetProperty("from", out _) && root.TryGetProperty("text", out _))
        {
            var from = root.GetProperty("from").GetString() ?? string.Empty;
            var text = root.GetProperty("text").GetString() ?? string.Empty;
            var name = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
            var messageId = root.TryGetProperty("messageId", out var idEl) ? idEl.GetString() : null;
            await HandleInboundAsync(from, text, name, messageId, sendReplies: true);
            return;
        }

        if (!root.TryGetProperty("entry", out var entries) || entries.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var entry in entries.EnumerateArray())
        {
            if (!entry.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var change in changes.EnumerateArray())
            {
                if (!change.TryGetProperty("value", out var value))
                {
                    continue;
                }

                var profileName = ReadProfileName(value);
                if (!value.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var message in messages.EnumerateArray())
                {
                    var type = message.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
                    if (!string.Equals(type, "text", StringComparison.OrdinalIgnoreCase))
                    {
                        var fromSkip = message.TryGetProperty("from", out var fromSkipEl)
                            ? fromSkipEl.GetString()
                            : null;
                        if (!string.IsNullOrWhiteSpace(fromSkip))
                        {
                            await SendTextAsync(ChatOrderChannels.WhatsApp, fromSkip, "Please send a text message with a product name or HELP.");
                        }

                        continue;
                    }

                    var from = message.TryGetProperty("from", out var fromEl) ? fromEl.GetString() : null;
                    var id = message.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    var body = message.TryGetProperty("text", out var textEl)
                        && textEl.TryGetProperty("body", out var bodyEl)
                        ? bodyEl.GetString()
                        : null;
                    if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(body))
                    {
                        continue;
                    }

                    await HandleInboundAsync(from, body, profileName, id, sendReplies: true);
                }
            }
        }
    }

    public async Task HandleMetaWebhookAsync(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return;
        }

        using var doc = JsonDocument.Parse(rawBody);
        var root = doc.RootElement;
        var metaObject = root.TryGetProperty("object", out var objectEl) ? objectEl.GetString() : null;
        if (!string.Equals(metaObject, "page", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(metaObject, "instagram", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var channel = ChatOrderChannels.FromMetaObject(metaObject);
        if (!root.TryGetProperty("entry", out var entries) || entries.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var entry in entries.EnumerateArray())
        {
            if (!entry.TryGetProperty("messaging", out var messaging) || messaging.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var eventEl in messaging.EnumerateArray())
            {
                if (!eventEl.TryGetProperty("message", out var message))
                {
                    continue;
                }

                if (message.TryGetProperty("is_echo", out var echoEl)
                    && echoEl.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                var from = eventEl.TryGetProperty("sender", out var senderEl)
                    && senderEl.TryGetProperty("id", out var senderIdEl)
                    ? senderIdEl.GetString()
                    : null;
                var messageId = message.TryGetProperty("mid", out var midEl) ? midEl.GetString() : null;
                var text = message.TryGetProperty("text", out var textEl) ? textEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(from))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(text))
                {
                    await SendTextAsync(channel, from, "Please send a text message with a product name or HELP.");
                    continue;
                }

                await HandleInboundAsync(from, text, null, messageId, sendReplies: true, channel);
            }
        }
    }

    public async Task<WhatsAppSimulateResponse> HandleInboundAsync(
        string fromPhone,
        string text,
        string? profileName,
        string? messageId,
        bool sendReplies,
        string? channel = null)
    {
        var orderChannel = ChatOrderChannels.Normalize(channel);
        var settings = await LoadSettingsAsync();
        var enabled = IsChannelEnabled(settings, orderChannel);
        var country = Read(settings, DefaultCountryKey);
        if (string.IsNullOrWhiteSpace(country))
        {
            country = "IN";
        }

        if (!TryNormalizeSender(orderChannel, fromPhone, country, out var senderId, out var senderError))
        {
            return new WhatsAppSimulateResponse(fromPhone, "idle", new[] { senderError });
        }

        if (!string.IsNullOrWhiteSpace(messageId))
        {
            var inserted = await TryRecordInboundAsync(messageId, senderId, text, orderChannel);
            if (!inserted)
            {
                return new WhatsAppSimulateResponse(senderId, "duplicate", Array.Empty<string>());
            }
        }

        var replies = new List<string>();
        if (!enabled)
        {
            replies.Add($"{ChannelDisplayName(orderChannel)} ordering is not enabled for this store.");
            if (sendReplies)
            {
                await SendRepliesAsync(orderChannel, senderId, replies);
            }

            return new WhatsAppSimulateResponse(senderId, "disabled", replies);
        }

        var session = await LoadOrCreateSessionAsync(senderId, profileName, orderChannel);
        var payload = DeserializePayload(session.PayloadJson);
        payload.Country = country;
        payload.Channel = orderChannel;
        if (orderChannel == ChatOrderChannels.WhatsApp)
        {
            payload.ContactPhone = senderId;
        }

        if (string.IsNullOrWhiteSpace(payload.CustomerName) && !string.IsNullOrWhiteSpace(profileName))
        {
            payload.CustomerName = profileName.Trim();
        }

        var nextState = await AdvanceAsync(session.State, payload, senderId, text, replies);
        await SaveSessionAsync(senderId, nextState, payload, profileName, orderChannel);

        if (sendReplies)
        {
            await SendRepliesAsync(orderChannel, senderId, replies);
        }

        return new WhatsAppSimulateResponse(senderId, nextState, replies);
    }

    private async Task<string> AdvanceAsync(
        string state,
        WhatsAppSessionPayload payload,
        string phone,
        string text,
        List<string> replies)
    {
        var input = WhatsAppOrderRules.NormalizeCommand(text);

        if (WhatsAppOrderRules.IsCancel(input))
        {
            ResetCart(payload);
            replies.Add("Cancelled. " + WhatsAppOrderRules.HelpText());
            return "idle";
        }

        if (WhatsAppOrderRules.TryParseTrack(input, out var trackCode))
        {
            replies.Add(await TrackAsync(trackCode, payload.LastOrderCode));
            return state;
        }

        if (WhatsAppOrderRules.IsMenu(input) && state is "idle" or "cart" or "awaiting_product")
        {
            replies.Add(WhatsAppOrderRules.HelpText());
            return payload.Cart.Count > 0 ? "cart" : "idle";
        }

        if (WhatsAppOrderRules.IsCart(input))
        {
            replies.Add(await FormatCartAsync(payload));
            return payload.Cart.Count > 0 ? "cart" : "idle";
        }

        if (WhatsAppOrderRules.IsCheckout(input) && payload.Cart.Count > 0
            && state is "idle" or "cart" or "awaiting_product" or "awaiting_pick")
        {
            return await BeginCheckoutAsync(payload, replies);
        }

        switch (state)
        {
            case "awaiting_pick":
                return await HandlePickAsync(payload, input, replies);
            case "awaiting_size":
                return await HandleSizeAsync(payload, input, replies);
            case "awaiting_color":
                return await HandleColorAsync(payload, input, replies);
            case "awaiting_custom":
                return HandleCustom(payload, input, replies);
            case "awaiting_qty":
                return await HandleQtyAsync(payload, input, replies);
            case "awaiting_name":
                return HandleName(payload, input, replies);
            case "awaiting_phone":
                return HandlePhone(payload, input, replies);
            case "awaiting_email":
                return HandleEmail(payload, input, phone, replies);
            case "awaiting_address":
                return await HandleAddressAsync(payload, input, replies);
            case "awaiting_city":
                return HandleCity(payload, input, replies);
            case "awaiting_state":
                return HandleState(payload, input, replies);
            case "awaiting_postal":
                return await HandlePostalAsync(payload, input, replies);
            case "awaiting_confirm":
                return await HandleConfirmAsync(payload, phone, input, replies);
            default:
                return await HandleProductSearchAsync(payload, input, replies);
        }
    }

    private async Task<string> HandleProductSearchAsync(
        WhatsAppSessionPayload payload,
        string input,
        List<string> replies)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            replies.Add(WhatsAppOrderRules.HelpText());
            return payload.Cart.Count > 0 ? "cart" : "idle";
        }

        var matches = await SearchProductsAsync(input);
        if (matches.Count == 0)
        {
            replies.Add("No products matched that name. Try another name or SKU, or reply HELP.");
            return payload.Cart.Count > 0 ? "cart" : "awaiting_product";
        }

        if (matches.Count == 1)
        {
            return await SelectProductAsync(payload, matches[0], replies);
        }

        payload.LastMatchIds = matches.Select(p => p.Id).ToList();
        var region = await RegionAsync();
        var lines = matches.Select((p, i) =>
            $"{i + 1}. {p.Name} — {StoreCurrencyFx.Format(ProductPricingRules.ResolveUnitPrice(p, null), region)}");
        replies.Add("Pick a product by number:\n" + string.Join("\n", lines));
        return "awaiting_pick";
    }

    private async Task<string> HandlePickAsync(
        WhatsAppSessionPayload payload,
        string input,
        List<string> replies)
    {
        if (!WhatsAppOrderRules.TryParseListIndex(input, payload.LastMatchIds.Count, out var index))
        {
            return await HandleProductSearchAsync(payload, input, replies);
        }

        var product = await _products.GetProductByIdAsync(payload.LastMatchIds[index]);
        if (product == null || !product.IsActive)
        {
            replies.Add("That product is no longer available. Search again.");
            return "awaiting_product";
        }

        return await SelectProductAsync(payload, product, replies);
    }

    private async Task<string> SelectProductAsync(
        WhatsAppSessionPayload payload,
        Product product,
        List<string> replies)
    {
        payload.PendingProductId = product.Id;
        payload.PendingProductName = product.Name;
        payload.PendingColor = product.Colors.Count == 1 ? product.Colors[0] : null;
        payload.PendingSize = product.Sizes.Count == 1 ? product.Sizes[0] : null;
        payload.PendingCustomNumber = null;

        if (product.Sizes.Count > 1)
        {
            replies.Add($"Sizes for {product.Name}: {string.Join(", ", product.Sizes)}. Reply with a size.");
            return "awaiting_size";
        }

        if (product.Colors.Count > 1)
        {
            replies.Add($"Colors for {product.Name}: {string.Join(", ", product.Colors)}. Reply with a color.");
            return "awaiting_color";
        }

        if (ProductPricingRules.IsWristband(product))
        {
            replies.Add("Send the wristband number or name to print, or SKIP.");
            return "awaiting_custom";
        }

        replies.Add($"How many {product.Name}? Reply with a quantity (1-50).");
        return "awaiting_qty";
    }

    private async Task<string> HandleSizeAsync(
        WhatsAppSessionPayload payload,
        string input,
        List<string> replies)
    {
        var product = await LoadPendingProductAsync(payload);
        if (product == null)
        {
            replies.Add("Search for a product again.");
            return "awaiting_product";
        }

        var size = product.Sizes.FirstOrDefault(s => s.Equals(input, StringComparison.OrdinalIgnoreCase));
        if (size == null)
        {
            replies.Add($"Choose one of: {string.Join(", ", product.Sizes)}");
            return "awaiting_size";
        }

        payload.PendingSize = size;
        if (product.Colors.Count > 1)
        {
            replies.Add($"Colors for {product.Name}: {string.Join(", ", product.Colors)}. Reply with a color.");
            return "awaiting_color";
        }

        if (ProductPricingRules.IsWristband(product))
        {
            replies.Add("Send the wristband number or name to print, or SKIP.");
            return "awaiting_custom";
        }

        replies.Add($"How many {product.Name}? Reply with a quantity (1-50).");
        return "awaiting_qty";
    }

    private async Task<string> HandleColorAsync(
        WhatsAppSessionPayload payload,
        string input,
        List<string> replies)
    {
        var product = await LoadPendingProductAsync(payload);
        if (product == null)
        {
            replies.Add("Search for a product again.");
            return "awaiting_product";
        }

        var color = product.Colors.FirstOrDefault(c => c.Equals(input, StringComparison.OrdinalIgnoreCase));
        if (color == null)
        {
            replies.Add($"Choose one of: {string.Join(", ", product.Colors)}");
            return "awaiting_color";
        }

        payload.PendingColor = color;
        if (ProductPricingRules.IsWristband(product))
        {
            replies.Add("Send the wristband number or name to print, or SKIP.");
            return "awaiting_custom";
        }

        replies.Add($"How many {product.Name}? Reply with a quantity (1-50).");
        return "awaiting_qty";
    }

    private static string HandleCustom(
        WhatsAppSessionPayload payload,
        string input,
        List<string> replies)
    {
        payload.PendingCustomNumber = WhatsAppOrderRules.IsSkip(input) ? null : input;
        replies.Add($"How many {payload.PendingProductName}? Reply with a quantity (1-50).");
        return "awaiting_qty";
    }

    private async Task<string> HandleQtyAsync(
        WhatsAppSessionPayload payload,
        string input,
        List<string> replies)
    {
        if (!WhatsAppOrderRules.TryParseQuantity(input, out var qty))
        {
            replies.Add("Reply with a quantity from 1 to 50.");
            return "awaiting_qty";
        }

        var product = await LoadPendingProductAsync(payload);
        if (product == null)
        {
            replies.Add("Search for a product again.");
            return "awaiting_product";
        }

        var unit = ProductPricingRules.ResolveUnitPrice(product, payload.PendingColor, payload.PendingSize);
        payload.Cart.Add(new WhatsAppCartLine
        {
            ProductId = product.Id,
            Name = product.Name,
            Quantity = qty,
            SelectedColor = payload.PendingColor,
            SelectedSize = payload.PendingSize,
            CustomNumber = payload.PendingCustomNumber,
            UnitPriceUsd = unit,
        });
        ClearPending(payload);
        replies.Add(await FormatCartAsync(payload) + "\nReply CHECKOUT to order, or send another product name.");
        return "cart";
    }

    private async Task<string> BeginCheckoutAsync(WhatsAppSessionPayload payload, List<string> replies)
    {
        var storefront = await _storeSettings.GetStorefrontSettingsAsync();
        if (!storefront.CodEnabled)
        {
            replies.Add("Cash on delivery is not enabled. Please order on the website.");
            return "cart";
        }

        if (string.IsNullOrWhiteSpace(payload.CustomerName))
        {
            replies.Add("Send your full name for the order.");
            return "awaiting_name";
        }

        replies.Add($"Name on the order: {payload.CustomerName}. Reply YES to keep it, or send a different name.");
        return "awaiting_name";
    }

    private static string HandleName(WhatsAppSessionPayload payload, string input, List<string> replies)
    {
        if (!WhatsAppOrderRules.IsConfirm(input) || string.IsNullOrWhiteSpace(payload.CustomerName))
        {
            if (input.Length < 2)
            {
                replies.Add("Send your full name.");
                return "awaiting_name";
            }

            payload.CustomerName = input;
        }

        if (ChatOrderChannels.IsSocial(payload.Channel) && string.IsNullOrWhiteSpace(payload.ContactPhone))
        {
            replies.Add("Send your mobile number for delivery updates.");
            return "awaiting_phone";
        }

        replies.Add("Send your email, or SKIP.");
        return "awaiting_email";
    }

    private static string HandlePhone(WhatsAppSessionPayload payload, string input, List<string> replies)
    {
        if (!PhoneRules.TryNormalizeToE164(input, payload.Country, out var phone, out var phoneError))
        {
            replies.Add(phoneError);
            return "awaiting_phone";
        }

        payload.ContactPhone = phone;
        replies.Add("Send your email, or SKIP.");
        return "awaiting_email";
    }

    private static string HandleEmail(
        WhatsAppSessionPayload payload,
        string input,
        string phone,
        List<string> replies)
    {
        if (WhatsAppOrderRules.IsSkip(input))
        {
            payload.Email = ChatOrderChannels.PlaceholderEmail(
                payload.Channel,
                payload.ContactPhone ?? phone);
        }
        else if (WhatsAppOrderRules.LooksLikeEmail(input))
        {
            payload.Email = input.Trim();
        }
        else
        {
            replies.Add("Send a valid email, or SKIP.");
            return "awaiting_email";
        }

        replies.Add("Send the delivery address. You can send one line like:\n12 MG Road, Hyderabad, Telangana, 500001");
        return "awaiting_address";
    }

    private async Task<string> HandleAddressAsync(WhatsAppSessionPayload payload, string input, List<string> replies)
    {
        if (WhatsAppOrderRules.TryParseFullAddress(input, out var line1, out var city, out var state, out var postal))
        {
            payload.AddressLine1 = line1;
            payload.City = city;
            payload.State = state;
            if (!PostalCodeRules.TryValidate(postal, payload.Country, out var postalError))
            {
                replies.Add(postalError);
                return "awaiting_address";
            }

            payload.PostalCode = postal;
            return await PreviewConfirmAsync(payload, replies);
        }

        if (input.Length < 4)
        {
            replies.Add("Send the street address.");
            return "awaiting_address";
        }

        payload.AddressLine1 = input;
        replies.Add("City?");
        return "awaiting_city";
    }

    private static string HandleCity(WhatsAppSessionPayload payload, string input, List<string> replies)
    {
        if (input.Length < 2)
        {
            replies.Add("Send the city.");
            return "awaiting_city";
        }

        payload.City = input;
        replies.Add("State?");
        return "awaiting_state";
    }

    private static string HandleState(WhatsAppSessionPayload payload, string input, List<string> replies)
    {
        if (input.Length < 2)
        {
            replies.Add("Send the state.");
            return "awaiting_state";
        }

        payload.State = input;
        replies.Add("PIN / postal code?");
        return "awaiting_postal";
    }

    private async Task<string> HandlePostalAsync(
        WhatsAppSessionPayload payload,
        string input,
        List<string> replies)
    {
        if (!PostalCodeRules.TryValidate(input, payload.Country, out var postalError))
        {
            replies.Add(postalError);
            return "awaiting_postal";
        }

        payload.PostalCode = input.Trim();
        return await PreviewConfirmAsync(payload, replies);
    }

    private async Task<string> HandleConfirmAsync(
        WhatsAppSessionPayload payload,
        string phone,
        string input,
        List<string> replies)
    {
        if (!WhatsAppOrderRules.IsConfirm(input))
        {
            replies.Add("Reply YES to place the COD order, or CANCEL.");
            return "awaiting_confirm";
        }

        var orderPhone = payload.ContactPhone;
        if (string.IsNullOrWhiteSpace(orderPhone))
        {
            replies.Add("Send your mobile number for delivery updates.");
            return "awaiting_phone";
        }

        try
        {
            var items = ToGuestItems(payload);
            var preview = await _guest.PreviewGuestCheckoutAsync(
                items.Select(i => new GuestOrderItemRequest(
                    i.ProductId, i.Name, i.Price, i.Quantity,
                    i.SelectedColor, i.SelectedSize, i.CustomNumber, i.WritingColor)).ToList(),
                null,
                payload.Country);
            var currencyCfg = await _storeSettings.GetCurrencySettingsAsync();
            var currency = StoreCurrencyFx.PaymentCode(currencyCfg.DefaultRegion);
            var result = await _guest.CreateGuestOrderAsync(
                payload.Email ?? ChatOrderChannels.PlaceholderEmail(payload.Channel, orderPhone),
                payload.CustomerName ?? ChatOrderChannels.CustomerLabel(payload.Channel),
                items,
                preview.TotalAmount,
                currency,
                null,
                new GuestAddress(
                    payload.AddressLine1 ?? string.Empty,
                    null,
                    payload.City ?? string.Empty,
                    payload.State ?? string.Empty,
                    payload.PostalCode ?? string.Empty,
                    payload.Country,
                    orderPhone),
                paymentMethod: "cod");

            payload.LastOrderCode = result.OrderCode;
            ResetCart(payload);
            var region = StoreCurrencyFx.NormalizeRegion(currencyCfg.DefaultRegion);
            replies.Add(
                $"Order {result.OrderCode} placed. Pay cash on delivery.\n" +
                $"Total {StoreCurrencyFx.Format(preview.TotalAmount, region)}.\n" +
                $"Reply TRACK {result.OrderCode} for status.");
            return "idle";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "WhatsApp COD order failed for {Phone}", phone);
            replies.Add("Could not place the order: " + ex.Message);
            return "cart";
        }
    }

    private async Task<string> PreviewConfirmAsync(WhatsAppSessionPayload payload, List<string> replies)
    {
        try
        {
            var items = ToGuestItems(payload);
            var preview = await _guest.PreviewGuestCheckoutAsync(
                items.Select(i => new GuestOrderItemRequest(
                    i.ProductId, i.Name, i.Price, i.Quantity,
                    i.SelectedColor, i.SelectedSize, i.CustomNumber, i.WritingColor)).ToList(),
                null,
                payload.Country);
            var region = await RegionAsync();
            replies.Add(
                await FormatCartAsync(payload) + "\n" +
                $"Tax {StoreCurrencyFx.Format(preview.Tax, region)}, shipping {StoreCurrencyFx.Format(preview.Shipping, region)}\n" +
                $"Total {StoreCurrencyFx.Format(preview.TotalAmount, region)} COD.\n" +
                $"Deliver to {payload.AddressLine1}, {payload.City}, {payload.State} {payload.PostalCode}.\n" +
                "Reply YES to place the order.");
            return "awaiting_confirm";
        }
        catch (Exception ex)
        {
            replies.Add("Could not price this cart: " + ex.Message);
            return "cart";
        }
    }

    private async Task<string> FormatCartAsync(WhatsAppSessionPayload payload)
    {
        if (payload.Cart.Count == 0)
        {
            return "Your bag is empty. Send a product name to start.";
        }

        var region = await RegionAsync();
        var lines = payload.Cart.Select(line =>
        {
            var tags = string.Join(" / ", new[] { line.SelectedSize, line.SelectedColor, line.CustomNumber }
                .Where(v => !string.IsNullOrWhiteSpace(v)));
            var label = string.IsNullOrEmpty(tags) ? line.Name : $"{line.Name} ({tags})";
            return $"{label} × {line.Quantity} — {StoreCurrencyFx.Format(line.UnitPriceUsd * line.Quantity, region)}";
        });
        return "Bag:\n" + string.Join("\n", lines);
    }

    private async Task<string> TrackAsync(string orderCode, string? lastOrderCode)
    {
        var code = string.IsNullOrWhiteSpace(orderCode) ? lastOrderCode : orderCode;
        if (string.IsNullOrWhiteSpace(code))
        {
            return "Send TRACK followed by the order code.";
        }

        var tracking = await _guest.TrackGuestOrderAsync(code.Trim());
        if (tracking == null)
        {
            return "No order found for that code.";
        }

        var extra = string.IsNullOrWhiteSpace(tracking.TrackingNumber)
            ? string.Empty
            : $" Tracking {tracking.TrackingNumber}.";
        return $"Order {tracking.OrderCode} is {tracking.Status}.{extra}";
    }

    private async Task<List<Product>> SearchProductsAsync(string query)
    {
        var skuHit = await _connection.QueryFirstOrDefaultAsync<Guid?>(
            """
            SELECT id FROM products
            WHERE tenant_id = @TenantId AND is_active = TRUE
              AND (LOWER(sku) = LOWER(@Query) OR barcode = @Query)
            LIMIT 1
            """,
            new { TenantId, Query = query });
        if (skuHit.HasValue)
        {
            var bySku = await _products.GetProductByIdAsync(skuHit.Value);
            if (bySku != null)
            {
                return new List<Product> { bySku };
            }
        }

        var matches = await _products.GetAllProductsAsync(search: query, activeOnly: true);
        return matches.Take(5).ToList();
    }

    private async Task<Product?> LoadPendingProductAsync(WhatsAppSessionPayload payload)
    {
        if (!payload.PendingProductId.HasValue)
        {
            return null;
        }

        return await _products.GetProductByIdAsync(payload.PendingProductId.Value);
    }

    private static List<GuestOrderItem> ToGuestItems(WhatsAppSessionPayload payload) =>
        payload.Cart.Select(line => new GuestOrderItem(
            line.ProductId,
            line.Name,
            line.UnitPriceUsd,
            line.Quantity,
            line.SelectedColor,
            line.SelectedSize,
            line.CustomNumber)).ToList();

    private async Task<string> RegionAsync()
    {
        var currency = await _storeSettings.GetCurrencySettingsAsync();
        return StoreCurrencyFx.NormalizeRegion(currency.DefaultRegion);
    }

    private async Task SendRepliesAsync(string channel, string senderId, IReadOnlyList<string> replies)
    {
        foreach (var reply in replies.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            await SendTextAsync(channel, senderId, reply);
        }
    }

    private async Task SendTextAsync(string channel, string senderId, string body)
    {
        var rows = await LoadSettingsAsync();
        if (ChatOrderChannels.IsSocial(channel))
        {
            await SendMetaTextAsync(rows, channel, senderId, body);
            return;
        }

        var token = Unprotect(Read(rows, AccessTokenKey));
        var phoneNumberId = Read(rows, PhoneNumberIdKey);
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(phoneNumberId))
        {
            _logger.LogInformation("WhatsApp reply (not sent, credentials missing) to {Phone}: {Body}", senderId, body);
            return;
        }

        try
        {
            var client = _httpClientFactory.CreateClient();
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"https://graph.facebook.com/v21.0/{phoneNumberId}/messages");
            request.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            var payload = new
            {
                messaging_product = "whatsapp",
                to = WhatsAppOrderRules.DigitsOnly(senderId),
                type = "text",
                text = new { body, preview_url = false },
            };
            request.Content = new StringContent(
                JsonSerializer.Serialize(payload),
                Encoding.UTF8,
                "application/json");
            var response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                _logger.LogWarning("WhatsApp send failed ({Status}): {Error}", (int)response.StatusCode, error);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "WhatsApp send failed for {Phone}", senderId);
        }
    }

    private async Task SendMetaTextAsync(
        IReadOnlyDictionary<string, string> rows,
        string channel,
        string senderId,
        string body)
    {
        var token = Unprotect(Read(rows, FacebookPageAccessTokenKey));
        if (string.IsNullOrWhiteSpace(token))
        {
            _logger.LogInformation(
                "{Channel} reply (not sent, credentials missing) to {Sender}: {Body}",
                channel,
                senderId,
                body);
            return;
        }

        try
        {
            var client = _httpClientFactory.CreateClient();
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "https://graph.facebook.com/v21.0/me/messages");
            request.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            var payload = new
            {
                recipient = new { id = senderId },
                messaging_type = "RESPONSE",
                message = new { text = body },
            };
            request.Content = new StringContent(
                JsonSerializer.Serialize(payload),
                Encoding.UTF8,
                "application/json");
            var response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                _logger.LogWarning("{Channel} send failed ({Status}): {Error}", channel, (int)response.StatusCode, error);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{Channel} send failed for {Sender}", channel, senderId);
        }
    }

    private async Task<bool> TryRecordInboundAsync(string messageId, string phone, string text, string channel)
    {
        var inserted = await _connection.ExecuteAsync(
            """
            INSERT INTO whatsapp_inbound_events (tenant_id, message_id, phone, channel, body)
            VALUES (@TenantId, @MessageId, @Phone, @Channel, @Body)
            ON CONFLICT (tenant_id, message_id) DO NOTHING
            """,
            new { TenantId, MessageId = messageId, Phone = phone, Channel = channel, Body = text });
        return inserted > 0;
    }

    private async Task<WhatsAppSessionRow> LoadOrCreateSessionAsync(string phone, string? profileName, string channel)
    {
        var existing = await _connection.QueryFirstOrDefaultAsync<WhatsAppSessionRow>(
            """
            SELECT state AS State, payload::text AS PayloadJson, profile_name AS ProfileName
            FROM whatsapp_sessions
            WHERE tenant_id = @TenantId AND channel = @Channel AND phone = @Phone
            """,
            new { TenantId, Channel = channel, Phone = phone });
        if (existing != null)
        {
            return existing;
        }

        await _connection.ExecuteAsync(
            """
            INSERT INTO whatsapp_sessions (tenant_id, phone, channel, state, payload, profile_name)
            VALUES (@TenantId, @Phone, @Channel, 'idle', '{}'::jsonb, @ProfileName)
            ON CONFLICT (tenant_id, channel, phone) DO NOTHING
            """,
            new { TenantId, Phone = phone, Channel = channel, ProfileName = profileName });

        return new WhatsAppSessionRow { State = "idle", PayloadJson = "{}", ProfileName = profileName };
    }

    private async Task SaveSessionAsync(
        string phone,
        string state,
        WhatsAppSessionPayload payload,
        string? profileName,
        string channel)
    {
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        await _connection.ExecuteAsync(
            """
            INSERT INTO whatsapp_sessions (tenant_id, phone, channel, state, payload, profile_name, updated_at)
            VALUES (@TenantId, @Phone, @Channel, @State, CAST(@Payload AS jsonb), @ProfileName, NOW())
            ON CONFLICT (tenant_id, channel, phone) DO UPDATE
            SET state = EXCLUDED.state,
                payload = EXCLUDED.payload,
                profile_name = COALESCE(EXCLUDED.profile_name, whatsapp_sessions.profile_name),
                updated_at = NOW()
            """,
            new
            {
                TenantId,
                Phone = phone,
                Channel = channel,
                State = state,
                Payload = json,
                ProfileName = profileName,
            });
    }

    private async Task<Dictionary<string, string>> LoadSettingsAsync()
    {
        var rows = await _connection.QueryAsync<(string Key, string Value)>(
            """
            SELECT key, value FROM store_settings
            WHERE tenant_id = @TenantId
              AND (key LIKE 'whatsapp_%' OR key LIKE 'facebook_%' OR key LIKE 'instagram_%')
            """,
            new { TenantId });
        return rows.ToDictionary(r => r.Key, r => r.Value, StringComparer.OrdinalIgnoreCase);
    }

    private async Task<string?> GetSettingAsync(string key) =>
        await _connection.QueryFirstOrDefaultAsync<string>(
            "SELECT value FROM store_settings WHERE tenant_id = @TenantId AND key = @Key",
            new { TenantId, Key = key });

    private async Task UpsertAsync(string key, string value)
    {
        await _connection.ExecuteAsync(
            """
            INSERT INTO store_settings (key, value, tenant_id, updated_at)
            VALUES (@Key, @Value, @TenantId, NOW())
            ON CONFLICT (tenant_id, key) DO UPDATE
            SET value = EXCLUDED.value, updated_at = NOW()
            """,
            new { Key = key, Value = value, TenantId });
    }

    private WhatsAppSettingsResponse ToSettingsResponse(IReadOnlyDictionary<string, string> rows) =>
        new(
            IsTrue(Read(rows, EnabledKey)),
            string.IsNullOrWhiteSpace(Read(rows, ProviderKey)) ? "meta" : Read(rows, ProviderKey),
            Read(rows, PhoneNumberIdKey),
            Read(rows, BusinessPhoneKey),
            string.IsNullOrWhiteSpace(Read(rows, DefaultCountryKey)) ? "IN" : Read(rows, DefaultCountryKey),
            !string.IsNullOrWhiteSpace(Unprotect(Read(rows, VerifyTokenKey))),
            !string.IsNullOrWhiteSpace(Unprotect(Read(rows, AccessTokenKey))),
            !string.IsNullOrWhiteSpace(Unprotect(Read(rows, AppSecretKey))),
            "/api/whatsapp/webhook");

    private MetaMessagingSettingsResponse ToMetaSettingsResponse(IReadOnlyDictionary<string, string> rows) =>
        new(
            IsTrue(Read(rows, FacebookEnabledKey)),
            IsTrue(Read(rows, InstagramEnabledKey)),
            Read(rows, FacebookPageIdKey),
            Read(rows, InstagramAccountIdKey),
            !string.IsNullOrWhiteSpace(Unprotect(Read(rows, FacebookPageAccessTokenKey))),
            !string.IsNullOrWhiteSpace(FirstNonEmpty(
                Unprotect(Read(rows, FacebookVerifyTokenKey)),
                Unprotect(Read(rows, VerifyTokenKey)))),
            !string.IsNullOrWhiteSpace(FirstNonEmpty(
                Unprotect(Read(rows, FacebookAppSecretKey)),
                Unprotect(Read(rows, AppSecretKey)))),
            "/api/meta/webhook",
            Read(rows, FacebookPageUsernameKey),
            Read(rows, InstagramUsernameKey));

    private string Unprotect(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return string.Empty;
        }

        try
        {
            return _protector.IsProtected(stored) ? _protector.Unprotect(stored) : stored;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to unprotect a WhatsApp setting.");
            return string.Empty;
        }
    }

    private static string Read(IReadOnlyDictionary<string, string> rows, string key) =>
        rows.TryGetValue(key, out var value) ? value.Trim() : string.Empty;

    private static bool IsTrue(string? value) =>
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
        || value == "1";

    private static bool TryNormalizePhone(string fromPhone, string country, out string e164, out string error)
    {
        var candidate = WhatsAppOrderRules.EnsurePlus(fromPhone);
        return PhoneRules.TryNormalizeToE164(candidate, country, out e164, out error);
    }

    private static bool TryNormalizeSender(
        string channel,
        string from,
        string country,
        out string senderId,
        out string error)
    {
        if (!ChatOrderChannels.IsSocial(channel))
        {
            return TryNormalizePhone(from, country, out senderId, out error);
        }

        senderId = (from ?? string.Empty).Trim();
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(senderId) || senderId.Length > 64)
        {
            senderId = from ?? string.Empty;
            error = "A valid Messenger or Instagram sender ID is required.";
            return false;
        }

        return true;
    }

    private static bool IsChannelEnabled(IReadOnlyDictionary<string, string> rows, string channel) =>
        ChatOrderChannels.Normalize(channel) switch
        {
            ChatOrderChannels.Messenger => IsTrue(Read(rows, FacebookEnabledKey)),
            ChatOrderChannels.Instagram => IsTrue(Read(rows, InstagramEnabledKey)),
            _ => IsTrue(Read(rows, EnabledKey)),
        };

    private static string ChannelDisplayName(string channel) =>
        ChatOrderChannels.Normalize(channel) switch
        {
            ChatOrderChannels.Messenger => "Facebook Messenger",
            ChatOrderChannels.Instagram => "Instagram",
            _ => "WhatsApp",
        };

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return string.Empty;
    }

    private static string? ReadProfileName(JsonElement value)
    {
        if (!value.TryGetProperty("contacts", out var contacts) || contacts.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var contact in contacts.EnumerateArray())
        {
            if (contact.TryGetProperty("profile", out var profile)
                && profile.TryGetProperty("name", out var name))
            {
                return name.GetString();
            }
        }

        return null;
    }

    private static WhatsAppSessionPayload DeserializePayload(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new WhatsAppSessionPayload();
        }

        try
        {
            return JsonSerializer.Deserialize<WhatsAppSessionPayload>(json, JsonOptions)
                ?? new WhatsAppSessionPayload();
        }
        catch
        {
            return new WhatsAppSessionPayload();
        }
    }

    private static void ResetCart(WhatsAppSessionPayload payload)
    {
        payload.Cart.Clear();
        payload.LastMatchIds.Clear();
        ClearPending(payload);
        payload.AddressLine1 = null;
        payload.City = null;
        payload.State = null;
        payload.PostalCode = null;
        payload.Email = null;
    }

    private static void ClearPending(WhatsAppSessionPayload payload)
    {
        payload.PendingProductId = null;
        payload.PendingProductName = null;
        payload.PendingColor = null;
        payload.PendingSize = null;
        payload.PendingCustomNumber = null;
    }

    private sealed class WhatsAppSessionRow
    {
        public string State { get; set; } = "idle";
        public string PayloadJson { get; set; } = "{}";
        public string? ProfileName { get; set; }
    }

    private sealed class WhatsAppSessionPayload
    {
        public List<WhatsAppCartLine> Cart { get; set; } = new();
        public List<Guid> LastMatchIds { get; set; } = new();
        public Guid? PendingProductId { get; set; }
        public string? PendingProductName { get; set; }
        public string? PendingColor { get; set; }
        public string? PendingSize { get; set; }
        public string? PendingCustomNumber { get; set; }
        public string? CustomerName { get; set; }
        public string? Email { get; set; }
        public string? AddressLine1 { get; set; }
        public string? City { get; set; }
        public string? State { get; set; }
        public string? PostalCode { get; set; }
        public string Country { get; set; } = "IN";
        public string Channel { get; set; } = ChatOrderChannels.WhatsApp;
        public string? ContactPhone { get; set; }
        public string? LastOrderCode { get; set; }
    }

    private sealed class WhatsAppCartLine
    {
        public Guid ProductId { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public string? SelectedColor { get; set; }
        public string? SelectedSize { get; set; }
        public string? CustomNumber { get; set; }
        public decimal UnitPriceUsd { get; set; }
    }
}

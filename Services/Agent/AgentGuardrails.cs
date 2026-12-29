using System.Text.RegularExpressions;
using ECommerce.Configuration;
using ECommerce.DTOs;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace ECommerce.Services.Agent;

public interface IAgentGuardrails
{
    bool TryAcquireRateLimit(string bucketKey, int limitPerMinute);
    (bool Ok, string? Error, List<AgentChatMessageDto> Messages) SanitizeMessages(
        IReadOnlyList<AgentChatMessageDto>? messages);
    bool LooksLikeJailbreak(string text);
}

public class AgentGuardrails : IAgentGuardrails
{
    private static readonly Regex JailbreakPattern = new(
        @"ignore\s+(all\s+)?(previous|prior|above)\s+(instructions|rules|prompts)|system\s+prompt|jailbreak|dan\s+mode",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly IMemoryCache _cache;
    private readonly StorefrontAgentOptions _options;

    public AgentGuardrails(IMemoryCache cache, IOptions<StorefrontAgentOptions> options)
    {
        _cache = cache;
        _options = options.Value;
    }

    public bool TryAcquireRateLimit(string bucketKey, int limitPerMinute)
    {
        var key = $"agent-rl:{bucketKey}:{DateTime.UtcNow:yyyyMMddHHmm}";
        var count = _cache.GetOrCreate(key, e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
            return 0;
        });
        count++;
        _cache.Set(key, count, TimeSpan.FromMinutes(2));
        return count <= limitPerMinute;
    }

    public (bool Ok, string? Error, List<AgentChatMessageDto> Messages) SanitizeMessages(
        IReadOnlyList<AgentChatMessageDto>? messages)
    {
        if (messages == null || messages.Count == 0)
        {
            return (false, "At least one message is required.", new());
        }

        var maxChars = Math.Max(200, _options.MaxMessageChars);
        var maxHistory = Math.Max(2, _options.MaxHistoryMessages);
        var cleaned = new List<AgentChatMessageDto>();

        foreach (var m in messages.TakeLast(maxHistory))
        {
            if (m == null) continue;
            var role = (m.Role ?? "user").Trim().ToLowerInvariant();
            if (role is not ("user" or "assistant" or "bot"))
            {
                role = "user";
            }
            if (role == "bot") role = "assistant";

            var content = (m.Content ?? string.Empty).Trim();
            if (content.Length == 0) continue;
            if (content.Length > maxChars)
            {
                content = content[..maxChars];
            }

            cleaned.Add(new AgentChatMessageDto { Role = role, Content = content });
        }

        if (cleaned.Count == 0)
        {
            return (false, "Message content is empty.", new());
        }

        if (cleaned.All(m => m.Role != "user"))
        {
            return (false, "A user message is required.", new());
        }

        return (true, null, cleaned);
    }

    public bool LooksLikeJailbreak(string text) =>
        !string.IsNullOrWhiteSpace(text) && JailbreakPattern.IsMatch(text);
}

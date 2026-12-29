namespace ECommerce.Configuration;

public class StorefrontAgentOptions
{
    public const string SectionName = "StorefrontAgent";

    public bool Enabled { get; set; } = true;
    /// <summary>OpenRouter | HuggingFace</summary>
    public string Provider { get; set; } = "OpenRouter";
    public int MaxTokens { get; set; } = 1024;
    public int MaxMessageChars { get; set; } = 2000;
    public int MaxHistoryMessages { get; set; } = 12;
    public int StorefrontRateLimitPerMinute { get; set; } = 20;
    public int AdminRateLimitPerMinute { get; set; } = 40;
    public LlmProviderOptions OpenRouter { get; set; } = new()
    {
        BaseUrl = "https://openrouter.ai/api/v1",
        Model = "qwen/qwen-2.5-7b-instruct:free"
    };
    public LlmProviderOptions HuggingFace { get; set; } = new()
    {
        BaseUrl = "https://router.huggingface.co/v1",
        Model = "Qwen/Qwen2.5-7B-Instruct"
    };
}

public class LlmProviderOptions
{
    public string ApiKey { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
}

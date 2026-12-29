using System.ClientModel;
using ECommerce.Configuration;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI;

namespace ECommerce.Services.Agent;

public interface IQwenAgentClientFactory
{
    bool IsConfigured { get; }
    Task<(AgentResponse? Response, string? Provider, string? Error)> RunAsync(
        string instructions,
        string agentName,
        IEnumerable<AITool> tools,
        IEnumerable<ChatMessage> messages,
        CancellationToken cancellationToken = default);
}

public class QwenAgentClientFactory : IQwenAgentClientFactory
{
    private readonly StorefrontAgentOptions _options;
    private readonly ILogger<QwenAgentClientFactory> _logger;

    public QwenAgentClientFactory(
        IOptions<StorefrontAgentOptions> options,
        ILogger<QwenAgentClientFactory> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public bool IsConfigured =>
        _options.Enabled &&
        (HasKey(_options.OpenRouter) || HasKey(_options.HuggingFace));

    public async Task<(AgentResponse? Response, string? Provider, string? Error)> RunAsync(
        string instructions,
        string agentName,
        IEnumerable<AITool> tools,
        IEnumerable<ChatMessage> messages,
        CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
        {
            return (null, null, "Assistant is disabled.");
        }

        var preferred = (_options.Provider ?? "OpenRouter").Trim();
        var order = string.Equals(preferred, "HuggingFace", StringComparison.OrdinalIgnoreCase)
            ? new[] { ("HuggingFace", _options.HuggingFace), ("OpenRouter", _options.OpenRouter) }
            : new[] { ("OpenRouter", _options.OpenRouter), ("HuggingFace", _options.HuggingFace) };

        Exception? lastError = null;
        foreach (var (name, cfg) in order)
        {
            if (!HasKey(cfg) || string.IsNullOrWhiteSpace(cfg.BaseUrl) || string.IsNullOrWhiteSpace(cfg.Model))
            {
                continue;
            }

            try
            {
                var response = await RunWithProviderAsync(name, cfg, instructions, agentName, tools, messages, cancellationToken);
                return (response, name, null);
            }
            catch (Exception ex) when (IsRetryable(ex))
            {
                lastError = ex;
                _logger.LogWarning(ex, "Storefront agent provider {Provider} failed; trying fallback", name);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Storefront agent provider {Provider} failed", name);
                return (null, name, "Assistant could not complete that request. Please try again or use Contact support.");
            }
        }

        if (lastError != null)
        {
            _logger.LogError(lastError, "All storefront agent providers failed");
        }

        return (null, null, IsConfigured
            ? "Assistant is temporarily unavailable. Please try again shortly or contact support."
            : "Assistant unavailable — add OpenRouter or Hugging Face API keys.");
    }

    private async Task<AgentResponse> RunWithProviderAsync(
        string providerName,
        LlmProviderOptions cfg,
        string instructions,
        string agentName,
        IEnumerable<AITool> tools,
        IEnumerable<ChatMessage> messages,
        CancellationToken cancellationToken)
    {
        var endpoint = cfg.BaseUrl.TrimEnd('/');
        if (!endpoint.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            // OpenAI client expects a base that already includes /v1 for many gateways
        }

        var clientOptions = new OpenAIClientOptions
        {
            Endpoint = new Uri(endpoint.EndsWith("/") ? endpoint : endpoint + "/")
        };

        // OpenRouter expects HTTP-Referer / X-Title optionally; key is enough for chat.
        var openAi = new OpenAIClient(new ApiKeyCredential(cfg.ApiKey.Trim()), clientOptions);
        IChatClient chatClient = openAi.GetChatClient(cfg.Model.Trim()).AsIChatClient();

        var toolList = tools?.ToList() ?? new List<AITool>();
        AIAgent agent = chatClient.AsAIAgent(
            instructions: instructions,
            name: agentName,
            description: $"{agentName} powered by {providerName}",
            tools: toolList.Count > 0 ? toolList : null);

        var session = await agent.CreateSessionAsync(cancellationToken: cancellationToken);
        var runOptions = new ChatClientAgentRunOptions
        {
            ChatOptions = new ChatOptions
            {
                MaxOutputTokens = Math.Clamp(_options.MaxTokens, 256, 4096),
                Temperature = 0.3f
            }
        };

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var response = await agent.RunAsync(messages, session, runOptions, cancellationToken);
        sw.Stop();
        _logger.LogInformation(
            "Agent {Agent} via {Provider} completed in {Ms}ms tools={ToolCount}",
            agentName, providerName, sw.ElapsedMilliseconds, toolList.Count);
        return response;
    }

    private static bool HasKey(LlmProviderOptions cfg) =>
        !string.IsNullOrWhiteSpace(cfg.ApiKey);

    private static bool IsRetryable(Exception ex)
    {
        var msg = ex.ToString();
        return msg.Contains("429", StringComparison.Ordinal)
               || msg.Contains("Rate", StringComparison.OrdinalIgnoreCase)
               || msg.Contains("503", StringComparison.Ordinal)
               || msg.Contains("502", StringComparison.Ordinal)
               || msg.Contains("timeout", StringComparison.OrdinalIgnoreCase);
    }
}

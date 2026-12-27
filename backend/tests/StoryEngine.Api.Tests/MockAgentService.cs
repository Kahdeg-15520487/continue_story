using System.Collections.Concurrent;
using StoryEngine.Api.Services;

namespace StoryEngine.Api.Tests;

public class MockAgentService : IAgentService
{
    public ConcurrentBag<string> SentPrompts { get; } = [];
    public ConcurrentBag<string> CreatedSessions { get; } = [];
    public ConcurrentBag<string> KilledSessions { get; } = [];
    public ConcurrentDictionary<string, SessionInfo> SessionInfos { get; } = [];

    public int MessageCount { get; set; } = 0;

    public Task<string> EnsureSessionAsync(string bookSlug, CancellationToken ct = default)
    {
        var sessionId = $"test-session-{bookSlug}";
        CreatedSessions.Add(sessionId);
        SessionInfos[sessionId] = new SessionInfo(sessionId, bookSlug, "read-write", MessageCount, 0, 200000);
        return Task.FromResult(sessionId);
    }

    public Task<string> CreateNewSessionAsync(string bookSlug, CancellationToken ct = default)
    {
        var sessionId = $"test-session-{bookSlug}-new-{Guid.NewGuid():N[..8]}";
        CreatedSessions.Add(sessionId);
        SessionInfos[sessionId] = new SessionInfo(sessionId, bookSlug, "read-write", 0, 0, 200000);
        return Task.FromResult(sessionId);
    }

    public Task<List<SessionSummary>> ListSessionsAsync(string bookSlug, CancellationToken ct = default)
    {
        var sessions = SessionInfos
            .Where(kvp => kvp.Value.BookSlug == bookSlug)
            .Select(kvp => new SessionSummary(kvp.Key, kvp.Value.BookSlug, "0s", "0s", 0))
            .ToList();
        return Task.FromResult(sessions);
    }

    public Task<string> SendPromptAsync(string sessionId, string message, CancellationToken ct = default)
    {
        SentPrompts.Add($"[{sessionId}] {message}");
        return Task.FromResult("Mock agent response");
    }

    public async IAsyncEnumerable<string> StreamPromptAsync(string sessionId, string message, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        SentPrompts.Add($"[{sessionId}] {message}");
        yield return "event: message_start\ndata: {}\n\n";
        yield return "event: content_block_delta\ndata: {\"type\":\"text_delta\",\"text\":\"Mock agent response\"}\n\n";
        yield return "event: message_end\ndata: {\"message\":{\"usage\":{\"output_tokens\":10}}}\n\n";
    }

    public async IAsyncEnumerable<string> WatchSessionAsync(string sessionId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.CompletedTask;
        yield break;
    }

    public Task KillSessionAsync(string sessionId, CancellationToken ct = default)
    {
        KilledSessions.Add(sessionId);
        return Task.CompletedTask;
    }

    public Task ResetSessionAsync(string sessionId, string? handoff = null, CancellationToken ct = default)
    {
        KilledSessions.Add(sessionId);
        return Task.CompletedTask;
    }

    public Task<SessionInfo> GetSessionInfoAsync(string sessionId, CancellationToken ct = default)
    {
        if (SessionInfos.TryGetValue(sessionId, out var info))
            return Task.FromResult(info);
        return Task.FromResult(new SessionInfo(sessionId, "unknown", "read-write", MessageCount, 0, 200000));
    }

    public Task CompactSessionAsync(string sessionId, string? customInstructions = null, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    public Task<string?> AbortSessionAsync(string sessionId, CancellationToken ct = default)
    {
        KilledSessions.Add(sessionId);
        return Task.FromResult<string?>(null);
    }

    public Task<string> GetEntriesAsync(string sessionId, int limit = 50, long? after = null, long? before = null, string? order = null, CancellationToken ct = default)
    {
        return Task.FromResult("{\"items\":[],\"next\":null}");
    }

    public Task<AgentResponse> GetConversationAsync(string sessionId, CancellationToken ct = default) =>
        Task.FromResult(new AgentResponse(200, "{\"agent\":{\"model\":{\"provider\":\"deepseek\",\"modelId\":\"deepseek-flash\"}}}"));

    public Task<AgentResponse> ConfigureConversationAsync(string sessionId, string json, CancellationToken ct = default) =>
        Task.FromResult(new AgentResponse(200, "{\"configured\":true}"));

    public Task<AgentResponse> DiscoverModelsAsync(string json, CancellationToken ct = default) =>
        Task.FromResult(new AgentResponse(200, "{\"models\":[]}"));

    public Task<AgentResponse> GetLlmSettingsAsync(CancellationToken ct = default) =>
        Task.FromResult(new AgentResponse(200, "{\"providers\":[],\"default\":{}}"));

    public Task<AgentResponse> SaveProviderAsync(string json, CancellationToken ct = default) =>
        Task.FromResult(new AgentResponse(200, "{}"));

    public Task<AgentResponse> DeleteProviderAsync(string providerId, CancellationToken ct = default) =>
        Task.FromResult(new AgentResponse(200, "{\"deleted\":true}"));

    public Task<AgentResponse> TestProviderAsync(string providerId, CancellationToken ct = default) =>
        Task.FromResult(new AgentResponse(200, "{\"ok\":true}"));

    public Task<AgentResponse> SetDefaultModelAsync(string json, CancellationToken ct = default) =>
        Task.FromResult(new AgentResponse(200, "{}"));

    public Task<string?> GetLastUserMessageAsync(string bookSlug, CancellationToken ct = default)
    {
        return Task.FromResult<string?>(null);
    }
}

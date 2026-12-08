using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace TBDVoice.Core.Cloud;

public sealed record ChatMessage(string Role, string Content);

public sealed class BailianClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly AppSettings _settings;
    public BailianClient(AppSettings settings, string key, HttpMessageHandler? handler = null)
    {
        settings.Validate(); _settings = settings;
        _http = handler is null ? new(new HttpClientHandler { AllowAutoRedirect = false }) : new(handler);
        _http.Timeout = TimeSpan.FromSeconds(90);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (settings.WorkspaceId.Length > 0) _http.DefaultRequestHeaders.Add("X-DashScope-WorkSpace", settings.WorkspaceId);
    }
    public async Task CheckConnectionAsync(CancellationToken ct)
    {
        using var response = await _http.GetAsync(_settings.Endpoints().Models, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
    }
    public async IAsyncEnumerable<string> ReplyAsync(IReadOnlyList<ChatMessage> messages, [EnumeratorCancellation] CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _settings.Endpoints().Chat)
        {
            Content = JsonContent.Create(new { model = _settings.ChatModel, messages = messages.Select(m => new { role = m.Role, content = m.Content }), stream = true,
                enable_thinking = false, temperature = .4, max_tokens = 768 })
        };
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false));
        var data = new List<string>();
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith("data:", StringComparison.Ordinal)) data.Add(line[5..].TrimStart());
            if (line.Length > 0 || data.Count == 0) continue;
            var value = string.Join("\n", data); data.Clear();
            if (value == "[DONE]") yield break;
            using var doc = JsonDocument.Parse(value);
            if (doc.RootElement.TryGetProperty("error", out _)) throw new HttpRequestException("百炼返回错误，请检查模型名称、业务空间权限或额度。");
            if (!doc.RootElement.TryGetProperty("choices", out var choices)) continue;
            foreach (var choice in choices.EnumerateArray())
                if (choice.TryGetProperty("delta", out var delta) && delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                    yield return content.GetString()!;
        }
        throw new IOException("对话连接提前结束，请重试。");
    }
    public async Task<string> CreateVoiceAsync(byte[] wav, string prefix, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync(_settings.Endpoints().Enrollment, new { model = "voice-enrollment", input = new { action = "create_voice", target_model = _settings.TtsModel,
            prefix, url = "data:audio/wav;base64," + Convert.ToBase64String(wav) } }, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return doc.RootElement.GetProperty("output").GetProperty("voice_id").GetString() ?? throw new IOException("百炼未返回音色 ID。");
    }
    public async Task<bool> VoiceReadyAsync(string voice, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync(_settings.Endpoints().Enrollment,
            new { model = "voice-enrollment", input = new { action = "query_voice", voice_id = voice } }, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var status = doc.RootElement.GetProperty("output").GetProperty("status").GetString();
        if (status is "UNDEPLOYED" or "FAILED") throw new IOException("音色部署失败，请检查参考音频或在百炼控制台重试。");
        return status is "OK";
    }
    private static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        // Do not echo response bodies: gateways may include submitted credentials.
        await response.Content.LoadIntoBufferAsync(ct).ConfigureAwait(false);
        throw new HttpRequestException($"百炼 HTTP {(int)response.StatusCode}：请检查接口地址、API Key、业务空间权限和模型额度。", null, response.StatusCode);
    }
    public void Dispose() => _http.Dispose();
}

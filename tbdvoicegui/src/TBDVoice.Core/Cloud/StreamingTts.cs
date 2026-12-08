using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

namespace TBDVoice.Core.Cloud;

public sealed class StreamingTts(AppSettings settings, string apiKey)
{
    public async Task SpeakAsync(ChannelReader<string> texts, string voice, Func<byte[], Task> onAudio, CancellationToken ct)
    {
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + apiKey);
        if (settings.WorkspaceId.Length > 0) socket.Options.SetRequestHeader("X-DashScope-WorkSpace", settings.WorkspaceId);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        await socket.ConnectAsync(settings.Endpoints().Inference, timeout.Token).ConfigureAwait(false);
        var id = Guid.NewGuid().ToString("N");
        async Task Send(string action, object payload) => await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { header = new { action, task_id = id, streaming = "duplex" }, payload }),
            WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        await Send("run-task", new { task_group = "audio", task = "tts", function = "SpeechSynthesizer", model = settings.TtsModel,
            parameters = new { text_type = "PlainText", voice, format = "pcm", sample_rate = 24000 }, input = new { } }).ConfigureAwait(false);
        var started = await Receive(socket, timeout.Token).ConfigureAwait(false);
        if (Event(started.Data, id) != "task-started") throw new IOException("语音服务未启动任务。");
        timeout.CancelAfter(Timeout.InfiniteTimeSpan);
        var sender = Task.Run(async () =>
        {
            await foreach (var text in texts.ReadAllAsync(timeout.Token).ConfigureAwait(false))
                if (text.Length > 0) await Send("continue-task", new { input = new { text } }).ConfigureAwait(false);
            await Send("finish-task", new { input = new { } }).ConfigureAwait(false);
        }, timeout.Token);
        try
        {
            while (true)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(40));
                var packet = await Receive(socket, timeout.Token).ConfigureAwait(false);
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                if (packet.Type == WebSocketMessageType.Binary) await onAudio(packet.Data).ConfigureAwait(false);
                else if (Event(packet.Data, id) == "task-finished") break;
            }
            await sender.ConfigureAwait(false);
        }
        finally
        {
            timeout.Cancel(); socket.Abort();
            try { await sender.ConfigureAwait(false); } catch (OperationCanceledException) { } catch (WebSocketException) { }
        }
    }
    private static string Event(byte[] bytes, string id)
    {
        using var doc = JsonDocument.Parse(bytes);
        var header = doc.RootElement.GetProperty("header");
        var name = header.GetProperty("event").GetString()!;
        if (name is "task-failed" or "error") throw new IOException("语音合成失败，请检查音色是否属于当前账号及所选模型。");
        if (header.GetProperty("task_id").GetString() != id) throw new IOException("语音服务返回了不匹配的任务。");
        return name;
    }
    private static async Task<(byte[] Data, WebSocketMessageType Type)> Receive(ClientWebSocket socket, CancellationToken ct)
    {
        using var stream = new MemoryStream();
        var buffer = new byte[16384];
        ValueWebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) throw new IOException("语音连接已关闭。");
            stream.Write(buffer, 0, result.Count);
            if (stream.Length > 8 * 1024 * 1024) throw new IOException("语音服务消息过大。");
        } while (!result.EndOfMessage);
        return (stream.ToArray(), result.MessageType);
    }
}

using System.Text.Json;
using TBDVoice.Core.Speech;

namespace TBDVoice.Core;

public sealed record AppSettings
{
    public string WorkspaceUrl { get; init; } = "";
    public string WorkspaceId { get; init; } = "";
    public string ChatModel { get; init; } = "qwen-plus";
    public string TtsModel { get; init; } = "cosyvoice-v3-flash";
    public string DefaultVoice { get; init; } = "longanyang";
    public string RoleId { get; init; } = "bronya";
    public string ModelDirectory { get; init; } = "";
    public AsrExecutionMode AsrExecution { get; init; } = AsrExecutionMode.Auto;
    public bool SpeakReplies { get; init; } = true;
    public int MicrophoneDevice { get; init; }
    public int SpeakerDevice { get; init; } = -1;

    public ServiceEndpoints Endpoints() => ServiceEndpoints.Parse(WorkspaceUrl);
    public void Validate()
    {
        _ = Endpoints();
        if (string.IsNullOrWhiteSpace(ChatModel) || string.IsNullOrWhiteSpace(TtsModel))
            throw new ArgumentException("请填写对话模型和语音模型。");
        if (WorkspaceId.Any(char.IsWhiteSpace)) throw new ArgumentException("业务空间 ID 不能包含空格。");
        if (!Enum.IsDefined(AsrExecution)) throw new ArgumentException("请选择有效的语音识别加速方式。");
    }
}

public sealed record ServiceEndpoints(Uri Origin, Uri Chat, Uri Models, Uri Inference, Uri Enrollment)
{
    public static ServiceEndpoints Parse(string value)
    {
        value = value.Trim().TrimEnd('/');
        if (!value.Contains("://", StringComparison.Ordinal)) value = "https://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("请输入 HTTPS 业务空间接口地址，例如 https://空间ID.cn-beijing.maas.aliyuncs.com。");
        var path = uri.AbsolutePath.TrimEnd('/');
        if (path is not ("" or "/" or "/api/v1" or "/compatible-mode/v1"))
            throw new ArgumentException("请填写百炼 API 接口地址，而非控制台网页地址。");
        var origin = new Uri(uri.GetLeftPart(UriPartial.Authority));
        return new(origin, new(origin, "/compatible-mode/v1/chat/completions"),
            new(origin, "/compatible-mode/v1/models"),
            new UriBuilder(origin) { Scheme = "wss", Port = uri.IsDefaultPort ? -1 : uri.Port, Path = "/api-ws/v1/inference" }.Uri,
            new(origin, "/api/v1/services/audio/tts/customization"));
    }
}

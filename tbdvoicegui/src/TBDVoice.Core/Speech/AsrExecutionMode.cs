using System.Text.Json.Serialization;

namespace TBDVoice.Core.Speech;

[JsonConverter(typeof(JsonStringEnumConverter<AsrExecutionMode>))]
public enum AsrExecutionMode { Auto, Cuda, Cpu }

public sealed record AsrBackendInfo(string Provider, string Model, string? FallbackReason = null);

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClashVerge.Core.Infrastructure;

/// <summary>
/// 兼容两种时间表示的 Unix 秒转换器。
/// <para>
/// mihomo 的 <c>history[].time</c> 在早期版本是 Unix 秒整数，
/// 新版本（v1.19+）改为 RFC3339 字符串（如 <c>2026-11-27T13:02:06.9465+08:00</c>）。
/// 直接映射到 <c>long</c> 会抛 <see cref="JsonException"/>，进而让整个
/// <c>/proxies</c> 响应解析失败、界面上表现为「没有任何节点」。
/// 这里统一折算为 Unix 秒，前端契约保持不变。
/// </para>
/// </summary>
public sealed class EpochSecondsConverter : JsonConverter<long>
{
    /// <inheritdoc />
    public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number:
                return reader.TryGetInt64(out var seconds) ? seconds : (long)reader.GetDouble();

            case JsonTokenType.String:
                var raw = reader.GetString();
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return 0;
                }

                if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var epoch))
                {
                    return epoch;
                }

                return DateTimeOffset.TryParse(
                    raw,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal,
                    out var timestamp)
                    ? timestamp.ToUnixTimeSeconds()
                    : 0;

            case JsonTokenType.Null:
                return 0;

            default:
                throw new JsonException($"无法将 {reader.TokenType} 解析为 Unix 秒");
        }
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options)
        => writer.WriteNumberValue(value);
}

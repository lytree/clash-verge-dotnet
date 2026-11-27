using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClashVerge.Core.Infrastructure;

/// <summary>
/// 轻量 JSON 持久化工具：统一序列化选项 + 原子写入（先写临时文件再替换），
/// 避免进程异常退出导致设置文件损坏。
/// </summary>
public static class JsonStore
{
    /// <summary>全局序列化选项：camelCase 输出（与前端绑定数据一致）、忽略 null、中文不转义。</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>
    /// 读取 JSON 文件；文件不存在或内容损坏时返回 <paramref name="fallback"/> 工厂产物。
    /// </summary>
    /// <typeparam name="T">目标类型。</typeparam>
    /// <param name="path">文件路径。</param>
    /// <param name="fallback">默认值工厂。</param>
    /// <returns>反序列化结果。</returns>
    public static T Load<T>(string path, Func<T> fallback)
    {
        try
        {
            if (!File.Exists(path))
            {
                return fallback();
            }

            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
            {
                return fallback();
            }

            return JsonSerializer.Deserialize<T>(json, Options) ?? fallback();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 配置损坏不应阻塞应用启动：回退默认值，调用方负责提示用户。
            return fallback();
        }
    }

    /// <summary>
    /// 原子写入 JSON 文件。
    /// </summary>
    /// <typeparam name="T">数据类型。</typeparam>
    /// <param name="path">目标路径。</param>
    /// <param name="value">待写入值。</param>
    public static void Save<T>(string path, T value)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(value, Options);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// 克隆对象（通过 JSON 往返，用于生成不可变快照）。
    /// </summary>
    /// <typeparam name="T">对象类型。</typeparam>
    /// <param name="value">源对象。</param>
    /// <returns>深拷贝。</returns>
    public static T Clone<T>(T value)
        => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Options), Options)!;
}

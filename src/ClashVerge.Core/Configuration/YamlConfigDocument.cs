using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ClashVerge.Core.Configuration;

/// <summary>
/// mihomo YAML 配置文档（基于 YamlDotNet 表示模型的轻量封装）。
/// <para>
/// 提供三件事：
/// <list type="number">
/// <item>解析：把配置文本读成节点树（保留标量类型与顺序）；</item>
/// <item>深度合并：映射递归合并、序列整体替换（对齐 clash-verge 的 Merge 语义）；</item>
/// <item>路径赋值：按 <c>dns.enable</c> 形式的点号路径读写/删除键。</item>
/// </list>
/// </para>
/// </summary>
public sealed class YamlConfigDocument
{
    private readonly YamlMappingNode _root;

    /// <summary>
    /// 构造空文档。
    /// </summary>
    public YamlConfigDocument()
    {
        _root = new YamlMappingNode();
    }

    /// <summary>
    /// 从 YAML 文本解析文档；空文本或仅注释时返回空文档。
    /// </summary>
    /// <param name="text">YAML 文本。</param>
    /// <exception cref="YamlException">文本不是合法的 YAML 映射文档。</exception>
    public static YamlConfigDocument Parse(string? text)
    {
        var document = new YamlConfigDocument();
        if (string.IsNullOrWhiteSpace(text))
        {
            return document;
        }

        var stream = new YamlStream();
        using var reader = new StringReader(text);
        stream.Load(reader);

        if (stream.Documents.Count == 0)
        {
            return document;
        }

        if (stream.Documents[0].RootNode is not YamlMappingNode mapping)
        {
            throw new YamlException("配置根节点必须是映射（key: value）结构");
        }

        document.ReplaceRoot(mapping);
        return document;
    }

    /// <summary>
    /// 尝试解析 YAML 文本，失败时返回 <c>false</c> 而不是抛异常。
    /// </summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="document">解析结果。</param>
    /// <returns>是否解析成功。</returns>
    public static bool TryParse(string? text, out YamlConfigDocument? document)
    {
        try
        {
            document = Parse(text);
            return true;
        }
        catch (Exception ex) when (ex is YamlException or IOException or ArgumentException)
        {
            document = null;
            return false;
        }
    }

    /// <summary>
    /// 深度合并另一份 YAML 文本（后者覆盖前者）。
    /// </summary>
    /// <param name="yaml">待合并的 YAML 文本；为空时不做任何事。</param>
    public void MergeWith(string? yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml))
        {
            return;
        }

        var other = Parse(yaml);
        MergeMapping(_root, other._root);
    }

    /// <summary>
    /// 用另一份 YAML 文本整体替换当前内容（不做合并）。
    /// </summary>
    /// <param name="yaml">YAML 文本。</param>
    public void LoadYaml(string yaml)
    {
        var other = Parse(yaml);
        ReplaceRoot(other._root);
    }

    /// <summary>
    /// 按点号路径设置值（自动创建中间映射）。
    /// </summary>
    /// <param name="path">路径，如 <c>tun.enable</c>。</param>
    /// <param name="value">值：string / bool / int / long / IEnumerable&lt;string&gt; / null。</param>
    public void Set(string path, object? value)
    {
        var segments = SplitPath(path);
        if (segments.Length == 0)
        {
            return;
        }

        var current = _root;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (current.Children.TryGetValue(new YamlScalarNode(segments[i]), out var child)
                && child is YamlMappingNode childMapping)
            {
                current = childMapping;
                continue;
            }

            var created = new YamlMappingNode();
            current.Children[new YamlScalarNode(segments[i])] = created;
            current = created;
        }

        var leaf = segments[^1];
        if (value is null)
        {
            current.Children.Remove(new YamlScalarNode(leaf));
            return;
        }

        current.Children[new YamlScalarNode(leaf)] = ToNode(value);
    }

    /// <summary>
    /// 按点号路径读取标量值；路径不存在或值不是标量时返回 <c>false</c>。
    /// </summary>
    /// <param name="path">路径。</param>
    /// <param name="value">标量文本值。</param>
    /// <returns>是否读取成功。</returns>
    public bool TryGetScalar(string path, out string? value)
    {
        value = null;
        if (TryResolve(path) is YamlScalarNode scalar)
        {
            value = scalar.Value;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 删除指定路径的键。
    /// </summary>
    /// <param name="path">路径。</param>
    /// <returns>是否实际删除。</returns>
    public bool Remove(string path)
    {
        var segments = SplitPath(path);
        if (segments.Length == 0)
        {
            return false;
        }

        var current = _root;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (current.Children.TryGetValue(new YamlScalarNode(segments[i]), out var child)
                && child is YamlMappingNode childMapping)
            {
                current = childMapping;
            }
            else
            {
                return false;
            }
        }

        return current.Children.Remove(new YamlScalarNode(segments[^1]));
    }

    /// <summary>
    /// 判断指定路径的键是否存在。
    /// </summary>
    /// <param name="path">路径。</param>
    /// <returns>存在返回 <c>true</c>。</returns>
    public bool HasKey(string path) => TryResolve(path) is not null;

    /// <summary>
    /// 统计指定键对应序列的元素数量（用于节点数量统计）。
    /// </summary>
    /// <param name="path">键路径。</param>
    /// <returns>元素数量；不存在时返回 0。</returns>
    public int CountSequence(string path)
        => TryResolve(path) is YamlSequenceNode sequence ? sequence.Children.Count : 0;

    /// <summary>
    /// 读取标量序列（如 <c>rules</c>）的文本项。
    /// </summary>
    /// <param name="path">键路径。</param>
    /// <returns>文本项列表；路径不存在或不是序列时返回空列表。</returns>
    public IReadOnlyList<string> ReadScalarSequence(string path)
        => TryResolve(path) is not YamlSequenceNode sequence
            ? []
            : sequence.Children.OfType<YamlScalarNode>()
                .Select(item => item.Value ?? string.Empty)
                .ToList();

    /// <summary>
    /// 读取映射序列中某个字段的标量值（如 <c>proxies</c> 的 <c>name</c>）。
    /// </summary>
    /// <param name="path">序列路径。</param>
    /// <param name="field">字段名。</param>
    /// <returns>字段值列表（跳过缺失项）；路径不存在时返回空列表。</returns>
    public IReadOnlyList<string> ReadMappingValues(string path, string field)
    {
        if (TryResolve(path) is not YamlSequenceNode sequence)
        {
            return [];
        }

        var key = new YamlScalarNode(field);
        return sequence.Children
            .OfType<YamlMappingNode>()
            .Select(item => item.Children.TryGetValue(key, out var value) ? (value as YamlScalarNode)?.Value : null)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToList();
    }

    /// <summary>
    /// 向序列追加一个映射项（用于 Enhanced 模式注入默认代理组）。
    /// </summary>
    /// <param name="path">序列路径。</param>
    /// <param name="fields">字段与值（字符串或字符串数组）。</param>
    public void AddMappingToSequence(string path, IReadOnlyDictionary<string, object?> fields)
    {
        var sequence = EnsureSequence(path);
        var mapping = new YamlMappingNode();
        foreach (var pair in fields)
        {
            mapping.Children[new YamlScalarNode(pair.Key)] = pair.Value is null
                ? new YamlScalarNode("null")
                : ToNode(pair.Value);
        }

        sequence.Add(mapping);
    }

    /// <summary>
    /// 在序列头部插入标量项（用于 Enhanced 模式前置内置规则）。
    /// </summary>
    /// <param name="path">序列路径。</param>
    /// <param name="items">要插入的文本项（保持给定顺序）。</param>
    public void PrependSequence(string path, IEnumerable<string> items)
    {
        var list = items.ToList();
        if (list.Count == 0)
        {
            return;
        }

        var sequence = EnsureSequence(path);
        for (var i = list.Count - 1; i >= 0; i--)
        {
            sequence.Children.Insert(0, new YamlScalarNode(list[i]));
        }
    }

    /// <summary>
    /// 替换序列中指定下标的标量值。
    /// </summary>
    /// <param name="path">序列路径。</param>
    /// <param name="index">下标。</param>
    /// <param name="value">新值。</param>
    /// <returns>是否替换成功。</returns>
    public bool ReplaceSequenceScalar(string path, int index, string value)
    {
        if (TryResolve(path) is not YamlSequenceNode sequence
            || index < 0
            || index >= sequence.Children.Count)
        {
            return false;
        }

        sequence.Children[index] = new YamlScalarNode(value);
        return true;
    }

    /// <summary>
    /// 序列化为 JSON（供订阅 Script 以 JS 对象形式读写配置）。
    /// <para>
    /// 标量类型按 YAML 引号风格判定：显式加引号的值一律按字符串输出，
    /// 避免 <c>secret: "123456"</c> 被脚本改写成数字后再回写为无引号标量。
    /// </para>
    /// </summary>
    /// <returns>单行 JSON 文本。</returns>
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
               {
                   Indented = false,
                   Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
               }))
        {
            WriteJson(writer, _root);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// 用 JSON 文本替换当前文档内容（Script 执行结果回写）。
    /// </summary>
    /// <param name="json">JSON 文本（根节点必须是对象）。</param>
    /// <exception cref="JsonException">JSON 非法或根节点不是对象。</exception>
    public void LoadJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("脚本返回值必须是配置对象");
        }

        var root = new YamlMappingNode();
        FillMapping(root, document.RootElement);
        ReplaceRoot(root);
    }

    /// <summary>
    /// 确保指定路径存在序列节点（不存在则创建）。
    /// </summary>
    /// <param name="path">键路径。</param>
    /// <returns>序列节点。</returns>
    private YamlSequenceNode EnsureSequence(string path)
    {
        if (TryResolve(path) is YamlSequenceNode existing)
        {
            return existing;
        }

        var segments = SplitPath(path);
        if (segments.Length == 0)
        {
            throw new ArgumentException("路径不能为空", nameof(path));
        }

        var current = _root;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            var key = new YamlScalarNode(segments[i]);
            if (current.Children.TryGetValue(key, out var child) && child is YamlMappingNode mapping)
            {
                current = mapping;
                continue;
            }

            var created = new YamlMappingNode();
            current.Children[key] = created;
            current = created;
        }

        var sequence = new YamlSequenceNode();
        current.Children[new YamlScalarNode(segments[^1])] = sequence;
        return sequence;
    }

    /// <summary>
    /// 递归写出 JSON。
    /// </summary>
    /// <param name="writer">JSON 写入器。</param>
    /// <param name="node">YAML 节点。</param>
    private static void WriteJson(Utf8JsonWriter writer, YamlNode node)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
                writer.WriteStartObject();
                foreach (var pair in mapping.Children)
                {
                    writer.WritePropertyName((pair.Key as YamlScalarNode)?.Value ?? pair.Key.ToString());
                    WriteJson(writer, pair.Value);
                }

                writer.WriteEndObject();
                break;

            case YamlSequenceNode sequence:
                writer.WriteStartArray();
                foreach (var child in sequence.Children)
                {
                    WriteJson(writer, child);
                }

                writer.WriteEndArray();
                break;

            case YamlScalarNode scalar:
                WriteScalar(writer, scalar);
                break;

            default:
                writer.WriteStringValue(node.ToString());
                break;
        }
    }

    /// <summary>
    /// 写出标量值（按引号风格判定字符串或原生类型）。
    /// </summary>
    /// <param name="writer">JSON 写入器。</param>
    /// <param name="scalar">标量节点。</param>
    private static void WriteScalar(Utf8JsonWriter writer, YamlScalarNode scalar)
    {
        var value = scalar.Value ?? string.Empty;
        var quoted = scalar.Style is ScalarStyle.SingleQuoted
            or ScalarStyle.DoubleQuoted
            or ScalarStyle.Literal
            or ScalarStyle.Folded;

        if (quoted)
        {
            writer.WriteStringValue(value);
            return;
        }

        if (value.Length == 0 || value is "null" or "~" or "Null" or "NULL")
        {
            writer.WriteNullValue();
            return;
        }

        if (bool.TryParse(value, out var boolean))
        {
            writer.WriteBooleanValue(boolean);
            return;
        }

        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
        {
            writer.WriteNumberValue(integer);
            return;
        }

        if (value.Contains('.', StringComparison.Ordinal)
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var real))
        {
            writer.WriteNumberValue(real);
            return;
        }

        writer.WriteStringValue(value);
    }

    /// <summary>
    /// 用 JSON 对象的属性填充映射节点。
    /// </summary>
    /// <param name="mapping">目标映射。</param>
    /// <param name="element">JSON 对象。</param>
    private static void FillMapping(YamlMappingNode mapping, JsonElement element)
    {
        foreach (var property in element.EnumerateObject())
        {
            mapping.Children[new YamlScalarNode(property.Name)] = FromJson(property.Value);
        }
    }

    /// <summary>
    /// 把 JSON 值转换为 YAML 节点。
    /// </summary>
    /// <param name="element">JSON 元素。</param>
    /// <returns>YAML 节点。</returns>
    private static YamlNode FromJson(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var mapping = new YamlMappingNode();
                FillMapping(mapping, element);
                return mapping;

            case JsonValueKind.Array:
                var sequence = new YamlSequenceNode();
                foreach (var item in element.EnumerateArray())
                {
                    sequence.Add(FromJson(item));
                }

                return sequence;

            case JsonValueKind.Number:
                return new YamlScalarNode(element.GetRawText());

            case JsonValueKind.True:
                return new YamlScalarNode("true");

            case JsonValueKind.False:
                return new YamlScalarNode("false");

            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return new YamlScalarNode("null");

            default:
                var text = element.GetString() ?? string.Empty;
                // 看起来像原生类型的字符串必须加引号，否则回写 YAML 后会被重新解析成数字/布尔。
                return new YamlScalarNode(text)
                {
                    Style = LooksLikeNonString(text) ? ScalarStyle.DoubleQuoted : ScalarStyle.Any,
                };
        }
    }

    /// <summary>
    /// 判断字符串是否会被 YAML 解析成非字符串类型。
    /// </summary>
    /// <param name="text">文本。</param>
    /// <returns>需要加引号时返回 <c>true</c>。</returns>
    private static bool LooksLikeNonString(string text)
        => text.Length == 0
           || text is "null" or "~" or "Null" or "NULL" or "true" or "false" or "True" or "False"
           || long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
           || (text.Contains('.', StringComparison.Ordinal)
               && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _));

    /// <summary>
    /// 序列化为 YAML 文本（根映射顶格输出，不含文档分隔符）。
    /// </summary>
    /// <returns>YAML 文本。</returns>
    public string ToYaml()
    {
        var stream = new YamlStream(new YamlDocument(_root));
        var builder = new StringBuilder();
        using var writer = new StringWriter(builder, CultureInfo.InvariantCulture);
        stream.Save(writer, assignAnchors: false);

        // YamlStream 会写出文档结束标记 "..." 并给根映射统一加缩进，
        // mihomo 虽能接受，但生成的配置需要人可读，这里统一清理。
        var cleaned = builder.ToString()
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Where(line => line.Trim() is not ("..." or "---"))
            .ToArray();

        return Dedent(string.Join('\n', cleaned)).TrimEnd() + "\n";
    }

    /// <summary>
    /// 去掉 YamlStream 给根映射统一加上的缩进，使配置首行顶格（便于人工阅读与比对）。
    /// </summary>
    /// <param name="yaml">原始文本。</param>
    /// <returns>处理后的文本。</returns>
    private static string Dedent(string yaml)
    {
        var lines = yaml.Replace("\r\n", "\n").Split('\n');
        var indent = int.MaxValue;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var leading = line.Length - line.TrimStart(' ').Length;
            indent = Math.Min(indent, leading);
        }

        if (indent is int.MaxValue or 0)
        {
            return yaml;
        }

        var builder = new StringBuilder();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            builder.Append(line.Length >= indent ? line[indent..] : line);
            if (i < lines.Length - 1)
            {
                builder.Append('\n');
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// 替换根映射（解析时使用）。
    /// </summary>
    /// <param name="mapping">新的根节点。</param>
    private void ReplaceRoot(YamlMappingNode mapping)
    {
        _root.Children.Clear();
        foreach (var pair in mapping.Children)
        {
            _root.Children[pair.Key] = pair.Value;
        }
    }

    /// <summary>
    /// 按点号路径定位节点。
    /// </summary>
    /// <param name="path">路径。</param>
    /// <returns>节点；不存在时返回 <c>null</c>。</returns>
    private YamlNode? TryResolve(string path)
    {
        YamlNode? current = _root;
        foreach (var segment in SplitPath(path))
        {
            if (current is not YamlMappingNode mapping
                || !mapping.Children.TryGetValue(new YamlScalarNode(segment), out var next))
            {
                return null;
            }

            current = next;
        }

        return current;
    }

    /// <summary>
    /// 递归合并映射；非映射节点由源覆盖目标。
    /// </summary>
    /// <param name="target">目标映射（被修改）。</param>
    /// <param name="source">源映射。</param>
    private static void MergeMapping(YamlMappingNode target, YamlMappingNode source)
    {
        foreach (var pair in source.Children)
        {
            if (target.Children.TryGetValue(pair.Key, out var existing))
            {
                if (existing is YamlMappingNode targetMapping && pair.Value is YamlMappingNode sourceMapping)
                {
                    MergeMapping(targetMapping, sourceMapping);
                    continue;
                }

                if (existing is YamlSequenceNode targetSequence
                    && pair.Value is YamlSequenceNode sourceSequence)
                {
                    // 序列语义与 mihomo / clash-verge 一致：整体替换而非追加。
                    targetSequence.Children.Clear();
                    foreach (var child in sourceSequence.Children)
                    {
                        targetSequence.Add(Clone(child));
                    }

                    continue;
                }
            }

            target.Children[pair.Key] = Clone(pair.Value);
        }
    }

    /// <summary>
    /// 深拷贝 YAML 节点（表示模型节点不能有多个父节点，合并时必须复制）。
    /// </summary>
    /// <param name="node">源节点。</param>
    /// <returns>副本。</returns>
    private static YamlNode Clone(YamlNode node) => node switch
    {
        YamlMappingNode mapping => CloneMapping(mapping),
        YamlSequenceNode sequence => CloneSequence(sequence),
        YamlScalarNode scalar => CloneScalar(scalar),
        _ => new YamlScalarNode(node.ToString()),
    };

    /// <summary>克隆映射节点。</summary>
    private static YamlMappingNode CloneMapping(YamlMappingNode mapping)
    {
        var clone = new YamlMappingNode();
        foreach (var pair in mapping.Children)
        {
            clone.Children[Clone(pair.Key)] = Clone(pair.Value);
        }

        clone.Style = mapping.Style;
        return clone;
    }

    /// <summary>克隆序列节点。</summary>
    private static YamlSequenceNode CloneSequence(YamlSequenceNode sequence)
    {
        var clone = new YamlSequenceNode();
        foreach (var child in sequence.Children)
        {
            clone.Add(Clone(child));
        }

        clone.Style = sequence.Style;
        return clone;
    }

    /// <summary>克隆标量节点（保留原始文本与引号风格）。</summary>
    private static YamlScalarNode CloneScalar(YamlScalarNode scalar)
    {
        var clone = new YamlScalarNode(scalar.Value) { Style = scalar.Style };
        if (scalar.Tag is { } tag)
        {
            clone.Tag = tag;
        }

        return clone;
    }

    /// <summary>
    /// 把 .NET 值转换为 YAML 节点。
    /// </summary>
    /// <param name="value">值。</param>
    /// <returns>节点。</returns>
    private static YamlNode ToNode(object value)
    {
        switch (value)
        {
            case bool b:
                return new YamlScalarNode(b ? "true" : "false");
            case int i:
                return new YamlScalarNode(i.ToString(CultureInfo.InvariantCulture));
            case long l:
                return new YamlScalarNode(l.ToString(CultureInfo.InvariantCulture));
            case double d:
                return new YamlScalarNode(d.ToString("0.######", CultureInfo.InvariantCulture));
            case string s:
                return new YamlScalarNode(s) { Style = ScalarStyle.Any };
            case IEnumerable<string> items:
                var sequence = new YamlSequenceNode();
                foreach (var item in items)
                {
                    sequence.Add(new YamlScalarNode(item));
                }

                return sequence;
            default:
                return new YamlScalarNode(value.ToString() ?? string.Empty);
        }
    }

    /// <summary>
    /// 拆分点号路径。
    /// </summary>
    /// <param name="path">路径。</param>
    /// <returns>路径片段。</returns>
    private static string[] SplitPath(string path)
        => path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

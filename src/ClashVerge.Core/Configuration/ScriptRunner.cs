using Jint;
using Jint.Runtime;

namespace ClashVerge.Core.Configuration;

/// <summary>
/// 订阅 Script 运行时（嵌入式 JS 引擎）。
/// <para>
/// 对齐 clash-verge-rev 的脚本约定：脚本导出 <c>main(config, profileName)</c>，
/// 直接修改传入的配置对象或返回一个新对象；返回 <c>undefined</c> 时使用被就地修改的对象。
/// 执行结果会回写成 mihomo 配置文本，随后再叠加应用设置中的强制覆盖项。
/// </para>
/// <example>
/// <code>
/// function main(config, profileName) {
///   config.proxies = config.proxies.filter(p => !p.name.includes("过期"));
///   config["proxy-groups"].forEach(g => g.type = "url-test");
///   console.log("剩余节点", config.proxies.length);
///   return config;
/// }
/// </code>
/// </example>
/// </summary>
public static class ScriptRunner
{
    /// <summary>脚本执行超时（秒）；避免死循环卡住配置生成。</summary>
    private const int TimeoutSeconds = 5;

    /// <summary>脚本最大执行语句数。</summary>
    private const int MaxStatements = 200_000;

    /// <summary>
    /// 仅做语法检查（不执行脚本）。
    /// </summary>
    /// <param name="script">脚本内容。</param>
    /// <param name="error">错误信息。</param>
    /// <returns>语法合法返回 <c>true</c>。</returns>
    public static bool CanCompile(string script, out string? error)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            error = "脚本内容为空";
            return false;
        }

        try
        {
            Engine.PrepareScript(script);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            // 解析器可能抛出 Jint 内部异常或 Acornima 的 ParserException，
            // 这里只关心「能否通过编译」，因此统一降级为文本错误信息。
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 执行脚本并返回改写后的 YAML。
    /// </summary>
    /// <param name="script">脚本内容。</param>
    /// <param name="yaml">当前配置（默认值 + 订阅 + Merge 的合成结果）。</param>
    /// <param name="profileName">订阅名称（作为第二个参数传入脚本）。</param>
    /// <param name="logs"><c>console.*</c> 输出。</param>
    /// <returns>改写后的 YAML 文本。</returns>
    /// <exception cref="InvalidOperationException">脚本没有 <c>main</c> 函数、执行出错或返回值非法。</exception>
    public static string Run(string script, string yaml, string? profileName, out IReadOnlyList<string> logs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(script);

        var collected = new List<string>();
        logs = collected;

        var document = YamlConfigDocument.Parse(yaml);
        var json = document.ToJson();

        var engine = new Engine(options =>
        {
            options.TimeoutInterval(TimeSpan.FromSeconds(TimeoutSeconds));
            options.MaxStatements(MaxStatements);
            options.Strict(false);
        });

        // 把 console 映射到托管回调，日志随脚本一起回传，便于界面展示排查。
        // console.log 的多个参数按空格拼接，与浏览器行为一致（一行一条日志）。
        engine.SetValue("__log", new Action<object?>(value => collected.Add(value?.ToString() ?? string.Empty)));
        engine.Execute(
            """
            function __emit() {
              var parts = [];
              for (var i = 0; i < arguments.length; i++) { parts.push(String(arguments[i])); }
              __log(parts.join(" "));
            }
            var console = { log: __emit, info: __emit, warn: __emit, error: __emit, debug: __emit };
            var print = __emit;
            """);

        try
        {
            engine.Execute(script);
        }
        catch (JavaScriptException ex)
        {
            throw new InvalidOperationException($"脚本语法或执行错误：{ex.Message}", ex);
        }
        catch (Exception ex) when (ex is TimeoutException or StatementsCountOverflowException or MemoryLimitExceededException)
        {
            throw new InvalidOperationException($"脚本执行超时或超出资源限制：{ex.Message}", ex);
        }

        if (!string.Equals(engine.Evaluate("typeof main").AsString(), "function", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("脚本必须导出 main(config, profileName) 函数");
        }

        engine.SetValue("__configJson", json);
        engine.SetValue("__profileName", profileName ?? string.Empty);

        try
        {
            engine.Execute(
                """
                var __config = JSON.parse(__configJson);
                var __result = main(__config, __profileName);
                if (__result === undefined || __result === null) { __result = __config; }
                if (typeof __result !== "object") { throw new Error("main 必须返回配置对象"); }
                """);
        }
        catch (JavaScriptException ex)
        {
            throw new InvalidOperationException($"脚本执行失败：{ex.Message}", ex);
        }
        catch (Exception ex) when (ex is TimeoutException or StatementsCountOverflowException or MemoryLimitExceededException)
        {
            throw new InvalidOperationException($"脚本执行超时或超出资源限制：{ex.Message}", ex);
        }

        var outputJson = engine.Evaluate("JSON.stringify(__result)").AsString();
        var output = new YamlConfigDocument();
        output.LoadJson(outputJson);
        return output.ToYaml();
    }
}

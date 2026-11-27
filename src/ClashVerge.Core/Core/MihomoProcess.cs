using System.Diagnostics;
using ClashVerge.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClashVerge.Core.Core;

/// <summary>
/// mihomo 内核进程封装：启动、停止、重启与日志采集。
/// <para>
/// 内核日志会同时写入 <c>logs/core.log</c> 并通过 <see cref="OutputReceived"/> 事件推送，
/// 供前端「日志」页面展示。
/// </para>
/// </summary>
public sealed class MihomoProcess : IAsyncDisposable
{
    private readonly AppPaths _paths;
    private readonly ILogger<MihomoProcess> _logger;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly object _logGate = new();
    private Process? _process;

    /// <summary>
    /// 构造进程封装。
    /// </summary>
    /// <param name="paths">目录布局。</param>
    /// <param name="logger">日志。</param>
    public MihomoProcess(AppPaths paths, ILogger<MihomoProcess> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    /// <summary>内核标准输出/错误输出事件（逐行）。</summary>
    public event Action<string>? OutputReceived;

    /// <summary>进程是否正在运行。</summary>
    public bool IsRunning
    {
        get
        {
            var process = _process;
            try
            {
                return process is { HasExited: false };
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    /// <summary>进程 ID；未运行时返回 0。</summary>
    public int ProcessId
    {
        get
        {
            var process = _process;
            try
            {
                return process is { HasExited: false } ? process.Id : 0;
            }
            catch (InvalidOperationException)
            {
                return 0;
            }
        }
    }

    /// <summary>
    /// 读取内核版本（执行 <c>mihomo -v</c>）。
    /// </summary>
    /// <param name="executable">内核路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>版本行；失败返回 <c>null</c>。</returns>
    public async Task<string?> ReadVersionAsync(string executable, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(executable))
        {
            return null;
        }

        try
        {
            var startInfo = new ProcessStartInfo(executable)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("-v");

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            var stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            var stderr = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            var text = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
            var firstLine = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();
            return string.IsNullOrWhiteSpace(firstLine) ? null : firstLine;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(ex, "读取内核版本失败");
            return null;
        }
    }

    /// <summary>
    /// 启动内核（若已在运行则先停止）。
    /// </summary>
    /// <param name="executable">内核可执行文件。</param>
    /// <param name="workingDirectory">工作目录（mihomo 的 <c>-d</c> 参数）。</param>
    /// <param name="configFile">配置文件路径（<c>-f</c> 参数）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否启动成功。</returns>
    public async Task<bool> StartAsync(
        string executable,
        string workingDirectory,
        string configFile,
        CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(executable))
            {
                _logger.LogWarning("内核不存在：{Path}", executable);
                return false;
            }

            await StopCoreAsync().ConfigureAwait(false);

            var startInfo = new ProcessStartInfo(executable)
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("-d");
            startInfo.ArgumentList.Add(workingDirectory);
            startInfo.ArgumentList.Add("-f");
            startInfo.ArgumentList.Add(configFile);

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => HandleOutput(e.Data);
            process.ErrorDataReceived += (_, e) => HandleOutput(e.Data);
            process.Exited += (_, _) =>
            {
                _logger.LogInformation("内核进程已退出（ExitCode={Code}）", SafeExitCode(process));
                OutputReceived?.Invoke($"[system] 内核进程已退出");
            };

            if (!process.Start())
            {
                _logger.LogError("内核进程启动失败");
                return false;
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _process = process;

            // 等待片刻确认未立即崩溃（配置错误会立刻退出）。
            await Task.Delay(400, cancellationToken).ConfigureAwait(false);
            if (process.HasExited)
            {
                _logger.LogError("内核启动后立即退出，退出码 {Code}", SafeExitCode(process));
                _process = null;
                return false;
            }

            _logger.LogInformation("内核已启动（PID={Pid}）", process.Id);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogError(ex, "启动内核失败");
            return false;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>
    /// 停止内核进程。
    /// </summary>
    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>
    /// 释放进程资源。
    /// </summary>
    /// <returns>异步任务。</returns>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _lifecycle.Dispose();
    }

    /// <summary>
    /// 实际终止进程（调用方需已持有生命周期锁）。
    /// </summary>
    private async Task StopCoreAsync()
    {
        var process = _process;
        _process = null;
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(ex, "终止内核进程时出现异常");
        }
        finally
        {
            process.Dispose();
        }
    }

    /// <summary>
    /// 处理一行内核输出：写文件 + 推送事件。
    /// </summary>
    /// <param name="line">输出行。</param>
    private void HandleOutput(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        try
        {
            lock (_logGate)
            {
                File.AppendAllText(_paths.CoreLogFile, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
        }
        catch (IOException)
        {
            // 日志写入失败不影响内核运行。
        }

        OutputReceived?.Invoke(line);
    }

    /// <summary>
    /// 安全读取退出码。
    /// </summary>
    /// <param name="process">进程。</param>
    /// <returns>退出码，读取失败返回 -1。</returns>
    private static int SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }
}

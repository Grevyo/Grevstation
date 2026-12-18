using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Threading;

namespace Grevstation.Presentation;

/// <summary>
/// Records every piece of UI-thread work that blocks the screen for longer than
/// <see cref="ThresholdMilliseconds"/>, with the method that ran, to
/// <c>Logs\grevstation-ui-stalls.log</c>. It is always on and costs a timestamp per dispatcher
/// operation; names are only looked up for the slow ones. A freeze a player reports can then be
/// traced to the code that caused it without a profiler.
/// </summary>
public static class UiStallLog
{
    public const int ThresholdMilliseconds = 250;
    private const long MaxLogBytes = 512 * 1024;
    private static readonly FieldInfo? MethodField =
        typeof(DispatcherOperation).GetField("_method", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly Dictionary<DispatcherOperation, long> Started = new();
    private static string? _path;
    private static Func<string>? _context;

    /// <summary>Starts recording on the current (UI) thread's dispatcher.</summary>
    public static void Start(string logsDirectory, Func<string>? context = null)
    {
        if (_path is not null) return;
        _path = Path.Combine(logsDirectory, "grevstation-ui-stalls.log");
        _context = context;
        var hooks = Dispatcher.CurrentDispatcher.Hooks;
        hooks.OperationStarted += (_, e) => Started[e.Operation] = Stopwatch.GetTimestamp();
        hooks.OperationCompleted += (_, e) => Finish(e.Operation);
        hooks.OperationAborted += (_, e) => Started.Remove(e.Operation);
    }

    private static void Finish(DispatcherOperation operation)
    {
        if (!Started.Remove(operation, out var began)) return;
        var elapsed = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
        if (elapsed < ThresholdMilliseconds) return;
        Write($"[{DateTimeOffset.Now:O}] {elapsed:0} ms {operation.Priority} {Describe(operation)} {SafeContext()}");
    }

    /// <summary>The method a dispatcher operation ran, e.g. <c>MainWindow+&lt;OpenGrevStoreAsync&gt;d__12.MoveNext</c>.</summary>
    internal static string Describe(DispatcherOperation operation)
    {
        try
        {
            if (MethodField?.GetValue(operation) is not Delegate method) return "(unknown)";
            var target = method.Target;
            // Async continuations arrive as a wrapper whose target holds the state machine.
            var stateMachine = target?.GetType().GetField("m_stateMachine", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target)
                ?? target?.GetType().GetField("StateMachine", BindingFlags.Instance | BindingFlags.Public)?.GetValue(target);
            if (stateMachine is not null) return stateMachine.GetType().FullName ?? "(async)";
            return $"{method.Method.DeclaringType?.FullName}.{method.Method.Name}";
        }
        catch (Exception ex) when (ex is FieldAccessException or TargetException or ArgumentException)
        {
            return "(unknown)";
        }
    }

    private static string SafeContext()
    {
        try { return _context?.Invoke() ?? string.Empty; }
        catch (Exception) { return string.Empty; }
    }

    private static void Write(string line)
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var info = new FileInfo(_path);
            if (info.Exists && info.Length > MaxLogBytes) File.Move(_path, _path + ".old", overwrite: true);
            File.AppendAllText(_path, line + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Diagnostics must never become the problem.
        }
    }
}

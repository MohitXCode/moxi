using System.Diagnostics;
using System.Windows.Threading;
using Xunit;

namespace Moxi.IntegrationTests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WpfStaTestSuite
{
    public const string Name = "WpfSta";
}

internal static class WpfTestSync
{
    internal static T AwaitOnDispatcher<T>(
        Task<T> task,
        TimeSpan? timeout = null,
        string? operationDescription = null)
    {
        AwaitOnDispatcher((Task)task, timeout, operationDescription);
        return task.GetAwaiter().GetResult();
    }

    internal static void AwaitOnDispatcher(
        Task task,
        TimeSpan? timeout = null,
        string? operationDescription = null)
    {
        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(5);
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            using var cts = new CancellationTokenSource(effectiveTimeout);
            using var reg = cts.Token.Register(() => frame.Continue = false);

            _ = task.ContinueWith(
                _ => frame.Continue = false,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            if (!task.IsCompleted)
            {
                Dispatcher.PushFrame(frame);
            }
        }

        if (!task.IsCompleted)
        {
            throw new TimeoutException(
                $"Timed out after {effectiveTimeout.TotalMilliseconds:0}ms waiting for " +
                $"{operationDescription ?? "dispatcher task"} (TaskStatus={task.Status}).");
        }

        task.GetAwaiter().GetResult();
    }

    internal static void WaitUntil(
        Func<bool> condition,
        TimeSpan? timeout = null,
        string? conditionDescription = null)
    {
        if (condition())
        {
            return;
        }

        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(5);
        var sw = Stopwatch.StartNew();
        var dispatcher = Dispatcher.CurrentDispatcher;
        while (!condition())
        {
            if (sw.Elapsed >= effectiveTimeout)
            {
                throw new TimeoutException(
                    $"Timed out after {effectiveTimeout.TotalMilliseconds:0}ms waiting for " +
                    $"{conditionDescription ?? "WPF condition"}.");
            }

            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(15),
                DispatcherPriority.Background,
                (_, _) => frame.Continue = false,
                dispatcher);
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
    }

    internal static void FlushDispatcher(
        Dispatcher dispatcher,
        DispatcherPriority priority = DispatcherPriority.ApplicationIdle) =>
        dispatcher.Invoke(() => { }, priority);
}

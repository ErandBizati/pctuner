using System.Diagnostics;
using PcTuner.Core;

namespace PcTuner.Tests;

/// <summary>A collector must not outlive its dashboard, and must not stop while the dashboard is there.</summary>
public class ParentWatchTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData("--parent 1234", 1234)]
    [InlineData("--other --parent 7", 7)]
    [InlineData("", null)]
    [InlineData("--parent", null)]
    [InlineData("--parent abc", null)]
    [InlineData("--parent 0", null)]
    [InlineData("--parent -5", null)]
    public void Reads_the_parent_from_the_command_line(string line, int? expected) =>
        Assert.Equal(expected, ParentWatch.PidFrom(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)));

    [Fact]
    public async Task Waits_while_the_parent_runs_and_completes_when_it_is_ended()
    {
        using var parent = StartWaiting();
        try
        {
            var watch = ParentWatch.ExitedAsync(parent.Id, DateTime.Now, CancellationToken.None);
            await Task.Delay(500);
            Assert.False(watch.IsCompleted);

            parent.Kill();
            await watch.WaitAsync(Soon);
        }
        finally
        {
            if (!parent.HasExited) parent.Kill();
        }
    }

    [Fact]
    public async Task A_parent_that_is_already_gone_completes_at_once()
    {
        using var parent = StartWaiting();
        int pid = parent.Id;
        parent.Kill();
        parent.WaitForExit();

        await ParentWatch.ExitedAsync(pid, DateTime.Now, CancellationToken.None).WaitAsync(Soon);
    }

    [Fact]
    public async Task A_process_younger_than_the_child_is_a_reused_id_not_the_parent()
    {
        using var impostor = StartWaiting();
        try
        {
            await ParentWatch.ExitedAsync(impostor.Id, DateTime.Now.AddMinutes(-5), CancellationToken.None).WaitAsync(Soon);
        }
        finally
        {
            impostor.Kill();
        }
    }

    /// <summary>Something harmless of our own that runs until it is ended.</summary>
    private static Process StartWaiting() => Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1")
    {
        CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
    })!;
}

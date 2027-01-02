// This file is part of the Prowl Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

using Prowl.Editor.Core.Tasks;

using Xunit;

namespace Prowl.Editor.Test;

/// <summary>Work run on threads that give way to the editor's.</summary>
public sealed class LowPrioritySchedulerTests
{
    private static ParallelOptions Options => new() { TaskScheduler = LowPriorityScheduler.Instance };

    /// <summary>Checks that a loop started from a low priority thread never runs on one of normal priority.</summary>
    [Fact]
    public void ALoop_OnlyUsesLowPriorityThreads()
    {
        var priorities = new ConcurrentBag<ThreadPriority>();
        using var done = new ManualResetEventSlim();
        LowPriorityScheduler.StartThread("Test", () =>
        {
            Parallel.For(0, 200, Options, _ =>
            {
                priorities.Add(Thread.CurrentThread.Priority);
                Thread.SpinWait(1000);
            });
            done.Set();
        });

        Assert.True(done.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.Equal(200, priorities.Count);
        Assert.All(priorities, priority => Assert.Equal(ThreadPriority.BelowNormal, priority));
    }

    /// <summary>Checks that an idle thread doesn't keep what it last ran alive, which would stop script assemblies unloading.</summary>
    [Fact]
    public void AnIdleThread_LetsGoOfItsLastTask()
    {
        WeakReference captured = RunTask();

        Assert.True(SpinWait.SpinUntil(() =>
        {
            GC.Collect();
            return !captured.IsAlive;
        }, TimeSpan.FromSeconds(30)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RunTask()
    {
        object captured = new();
        Task.Factory.StartNew(() => GC.KeepAlive(captured), CancellationToken.None, TaskCreationOptions.None, LowPriorityScheduler.Instance).Wait();
        return new WeakReference(captured);
    }
}

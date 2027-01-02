// This file is part of the Prowl Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Prowl.Editor.Core.Tasks;

/// <summary>
/// Runs tasks on threads that give way to the editor's own, for heavy work that can wait. The thread pool's threads
/// compete with the editor's as equals, so using every core there makes it stutter.
/// </summary>
internal sealed class LowPriorityScheduler : TaskScheduler
{
    private static readonly Lazy<LowPriorityScheduler> s_instance = new(() => new LowPriorityScheduler());

    [ThreadStatic] private static bool s_isLowPriority;

    private readonly BlockingCollection<Task> _tasks = [];

    /// <summary>The scheduler, whose threads start when it is first used.</summary>
    public static LowPriorityScheduler Instance => s_instance.Value;

    // Leaves a core free even though these threads give way, as with every core busy the editor still stalled at times
    // for over half a second. Linux and macOS ignore the priority of a thread, so there it leaves half of them.
    public override int MaximumConcurrencyLevel { get; } =
        Math.Max(1, OperatingSystem.IsWindows() ? Environment.ProcessorCount - 1 : Environment.ProcessorCount / 2);

    private LowPriorityScheduler()
    {
        for (int i = 0; i < MaximumConcurrencyLevel; i++)
            StartThread("Prowl Low Priority Worker", () =>
            {
                while (true) RunNext();
            });
    }

    /// <summary>Waits for a task and runs it.</summary>
    // A method of its own, so that waiting for the next task doesn't keep the last one, and what it captured, alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RunNext() => TryExecuteTask(_tasks.Take());

    /// <summary>Starts a thread of its own with the same low priority, which can also help run the tasks it waits for.</summary>
    /// <param name="name">The thread's name.</param>
    /// <param name="work">What the thread does.</param>
    /// <returns>The thread.</returns>
    public static Thread StartThread(string name, Action work)
    {
        var thread = new Thread(() =>
        {
            s_isLowPriority = true;
            work();
        })
        { IsBackground = true, Name = name, Priority = ThreadPriority.BelowNormal };
        // Without the caller's execution context, so the thread never holds on to the world active where it started.
        thread.UnsafeStart();
        return thread;
    }

    protected override void QueueTask(Task task) => _tasks.Add(task);

    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => s_isLowPriority && TryExecuteTask(task);

    protected override IEnumerable<Task> GetScheduledTasks() => _tasks.ToArray();
}

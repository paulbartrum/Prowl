// This file is part of the Prowl Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

using Prowl.Editor.Core.Tasks;
using Prowl.Editor.Theming;
using Prowl.Rosetta;
using Prowl.Runtime;

namespace Prowl.Editor;

/// <summary>
/// The imports waiting to run in the background, which run one at a time on a thread of their own. Main thread only,
/// apart from <see cref="IsPending"/>. The main thread never waits for an import that is running: one that is no
/// longer wanted is cancelled, and whatever it produces is thrown away.
/// </summary>
internal sealed class ImportQueue : IDisposable
{
    /// <summary>The stages of an import, and what the queue asks about one.</summary>
    internal interface IImports
    {
        /// <summary>Whether the entry is still one of the project's assets.</summary>
        bool IsTracked(AssetEntry entry);

        /// <summary>Whether importing the entry again now would give the same result as this import.</summary>
        bool IsCurrent(ImportJob job);

        /// <summary>Prepares an import, or returns null when there is nothing to import.</summary>
        ImportJob? Prepare(AssetEntry entry);

        /// <summary>Runs the importer. Called on the background thread.</summary>
        void Execute(ImportJob job);

        /// <summary>Puts a finished import in place, or reports that it failed.</summary>
        void Commit(ImportJob job);
    }

    // Enough that the background thread has work until the next frame, without reading every file's settings at once.
    private const int MaxPrepared = 8;

    private readonly IImports _imports;

    // Every entry waiting to be imported, with its import once that is prepared. Read by the asset loader's thread.
    private readonly ConcurrentDictionary<AssetEntry, ImportJob?> _pending = new();

    // The entries to prepare next, in order. One that is no longer pending, or is already prepared, is skipped.
    private readonly Queue<AssetEntry> _waiting = new();

    private readonly BlockingCollection<ImportJob> _ready = [];
    private readonly ConcurrentQueue<ImportJob> _finished = new();
    private volatile ImportJob? _running;
    private int _prepared; // the jobs given to the thread and not seen to be finished yet
    private Thread? _thread;
    private ImportTask? _task;
    private bool _disposed;

    public ImportQueue(IImports imports) => _imports = imports;

    /// <summary>Whether an entry is waiting to be imported or being imported. Any thread.</summary>
    public bool IsPending(AssetEntry entry) => _pending.ContainsKey(entry);

    /// <summary>Whether nothing is waiting to be imported or being imported.</summary>
    public bool IsEmpty => _pending.IsEmpty;

    /// <summary>Queues an entry to be imported as it is now, replacing an import of it that is already out of date.</summary>
    public void Enqueue(AssetEntry entry)
    {
        if (_disposed) return;
        bool known = _pending.TryGetValue(entry, out ImportJob? job);
        if (known)
        {
            if (job == null || _imports.IsCurrent(job)) return;
            job.Cancel();
        }

        _pending[entry] = null;
        _waiting.Enqueue(entry);

        if (_task == null) BackgroundTasks.Add(_task = new ImportTask());
        if (!known) _task.Total++;
    }

    /// <summary>Drops an entry's import, as when it is about to be imported some other way.</summary>
    public void Cancel(AssetEntry entry)
    {
        if (_pending.TryRemove(entry, out ImportJob? job)) job?.Cancel();
    }

    /// <summary>
    /// Starts every prepared import again from the beginning, and lets go of their importers. For before a script
    /// reload, which may replace those.
    /// </summary>
    public void Restart()
    {
        foreach ((AssetEntry entry, ImportJob? job) in _pending)
        {
            if (job == null) continue;
            job.Cancel();
            _pending[entry] = null;
            _waiting.Enqueue(entry);
        }

        while (_ready.TryTake(out _)) _prepared--;
        while (_finished.TryDequeue(out ImportJob? job))
        {
            _prepared--;
            job.DeleteTempFiles();
        }
    }

    /// <summary>Commits the imports that have finished and starts more. Returns whether the queue emptied. Call once a frame.</summary>
    public bool Pump()
    {
        if (_task == null && _prepared == 0) return false;

        while (_finished.TryDequeue(out ImportJob? job))
        {
            _prepared--;
            try { Finish(job); }
            finally { job.DeleteTempFiles(); }
        }

        // Its asset may be gone, and a large import is worth stopping.
        if (_running is { } running && !_imports.IsTracked(running.Entry)) running.Cancel();

        while (_prepared < MaxPrepared && _waiting.TryDequeue(out AssetEntry? entry))
            if (_pending.TryGetValue(entry, out ImportJob? job) && job == null)
                Start(entry);

        if (_task == null) return false;
        if (!_pending.IsEmpty)
        {
            _task.Update(_task.Total - _pending.Count, _running);
            return false;
        }
        _task.Finish();
        _task = null;
        return true;
    }

    /// <summary>Commits an import that has run, unless what it read has changed since, when it is queued again.</summary>
    private void Finish(ImportJob job)
    {
        if (!_pending.TryGetValue(job.Entry, out ImportJob? latest) || latest != job) return;

        if (_imports.IsTracked(job.Entry) && !_imports.IsCurrent(job))
        {
            _pending[job.Entry] = null;
            _waiting.Enqueue(job.Entry);
            return;
        }

        // No longer pending before it is committed, which reads the new content into whatever is loaded.
        _pending.TryRemove(job.Entry, out _);
        if (_imports.IsTracked(job.Entry)) _imports.Commit(job);
    }

    /// <summary>Prepares an entry's import and gives it to the background thread.</summary>
    private void Start(AssetEntry entry)
    {
        ImportJob? job = null;
        try
        {
            if (_imports.IsTracked(entry)) job = _imports.Prepare(entry);
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogException($"Import failed for '{entry.Path}'", ex);
        }

        if (job == null)
        {
            _pending.TryRemove(entry, out _);
            return;
        }

        _pending[entry] = job;
        _prepared++;

        // New code may have registered an importer that only runs on the main thread in its place.
        if (!job.Importer.SupportsBackgroundImport)
        {
            Run(job);
            return;
        }

        _ready.Add(job);
        _thread ??= LowPriorityScheduler.StartThread("Prowl Asset Importer", Loop);
    }

    /// <summary>Runs imports until the queue is disposed.</summary>
    private void Loop()
    {
        // The main thread publishes what other threads load, so an importer that waited for a load could hang.
        AssetLoader.ForbidLoadsOnThisThread();
        while (RunNext()) { }
    }

    /// <summary>Waits for an import and runs it. Returns false once the queue is disposed.</summary>
    // A method of its own, so that waiting for the next import doesn't keep the last one, with its texture, alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool RunNext()
    {
        if (!_ready.TryTake(out ImportJob? job, Timeout.Infinite)) return false;
        _running = job;
        Run(job);
        _running = null;
        return true;
    }

    /// <summary>Runs one import, leaving any error for the main thread to report.</summary>
    private void Run(ImportJob job)
    {
        try
        {
            if (!job.IsCancelled) _imports.Execute(job);
        }
        catch (Exception ex)
        {
            job.Failure = ex;
        }
        if (job.IsCancelled) job.DeleteTempFiles();
        _finished.Enqueue(job);
    }

    /// <summary>Drops every import. One that is running ends on its own, and its result is thrown away.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (ImportJob? job in _pending.Values) job?.Cancel();
        _pending.Clear();
        _waiting.Clear();
        _ready.CompleteAdding();
        while (_finished.TryDequeue(out ImportJob? job)) job.DeleteTempFiles();
        _task?.Finish();
        _task = null;
    }

    /// <summary>Drops every import, and waits for one that is running to end.</summary>
    /// <param name="timeout">How long to wait at most.</param>
    public void Stop(TimeSpan timeout)
    {
        Dispose();
        _thread?.Join(timeout);
    }

    /// <summary>A batch of imports as the status bar shows it, from the first one queued until none are left.</summary>
    private sealed class ImportTask : IBackgroundTask
    {
        private volatile string _status = "";
        private volatile float _progress = -1f;
        private volatile bool _done;
        private (int Done, int Total, string? Path) _shown;

        /// <summary>How many imports the batch has had so far. Main thread only.</summary>
        public int Total;

        public string Title { get; } = Loc.Get("editor.task_importing");
        public string Status => _status;
        public float Progress => _progress;
        public string Icon => EditorIcons.FileImport;
        public bool IsRunning => !_done;
        public bool IsDone => _done;

        /// <summary>Shows how far the batch is.</summary>
        /// <param name="done">How many of its imports are over.</param>
        /// <param name="running">The import running now. Null between two, which keeps showing the last one.</param>
        public void Update(int done, ImportJob? running)
        {
            string? path = running?.AssetPath ?? _shown.Path;
            if (path == null || _shown == (done, Total, path)) return;
            _shown = (done, Total, path);

            string name = Path.GetFileName(path);
            _status = Total > 1
                ? Loc.Get("editor.task_importing_many", new { name, number = Math.Min(done + 1, Total), total = Total })
                : Loc.Get("editor.task_importing_one", new { name });
            _progress = Total > 1 ? (float)done / Total : -1f;
        }

        /// <summary>Marks the batch as over.</summary>
        public void Finish() => _done = true;
    }
}

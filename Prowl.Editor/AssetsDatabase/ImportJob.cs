// This file is part of the Prowl Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

using Prowl.Editor.Importers;
using Prowl.Runtime;

namespace Prowl.Editor;

/// <summary>
/// One import on its way from being prepared, through running its importer, to being committed. It carries everything
/// running the importer needs, so that stage never reads the entry, which belongs to the main thread.
/// </summary>
internal sealed class ImportJob
{
    private readonly CancellationTokenSource _cancel;

    public readonly AssetEntry Entry;
    public readonly AssetImporter Importer;
    public readonly int ImporterVersion;
    public readonly ImportContext Context;

    /// <summary>The asset's path when the import was prepared.</summary>
    public readonly string AssetPath;

    /// <summary>The name of the importer the entry had when the import was prepared.</summary>
    public readonly string ImporterType;

    /// <summary>The source's write time from before it was read, so a change made while the import runs still reads as newer.</summary>
    public required long SourceTicks;

    /// <summary>The write time of the file's .meta from before it was read.</summary>
    public required long MetaTicks;

    /// <summary>What a temp file's name has after the name of the cache file it will replace.</summary>
    public string TempSuffix = ".tmp";

    /// <summary>Whether the importer reported success, which it may do without producing an object.</summary>
    public bool Succeeded;

    /// <summary>Whether everything the importer produced was written out, ready to be moved into the cache.</summary>
    public bool Written;

    /// <summary>What stopped the import while it ran in the background, or null.</summary>
    public Exception? Failure;

    public WrittenAsset? Main;
    public readonly List<WrittenAsset> Subs = [];

    /// <summary>Prepares an import of an entry as it is now.</summary>
    /// <param name="entry">The entry to import.</param>
    /// <param name="importer">The importer to run.</param>
    /// <param name="absolutePath">Where the entry's source file is.</param>
    /// <param name="settings">The settings to import with.</param>
    public ImportJob(AssetEntry entry, AssetImporter importer, string absolutePath, Echo.EchoObject? settings)
    {
        _cancel = new CancellationTokenSource();
        Entry = entry;
        Importer = importer;
        ImporterVersion = importer.Version;
        ImporterType = entry.ImporterType;
        AssetPath = entry.Path;
        // Created with the entry's GUID so sub-assets get correct deterministic IDs
        Context = new ImportContext(entry.Guid, absolutePath, settings) { Cancellation = _cancel.Token };
    }

    /// <summary>Whether nothing wants the result any more.</summary>
    public bool IsCancelled => _cancel.IsCancellationRequested;

    /// <summary>Asks the importer to stop, as nothing wants the result any more. Any thread.</summary>
    public void Cancel() => _cancel.Cancel();

    /// <summary>Deletes what the import wrote but never moved into the cache.</summary>
    public void DeleteTempFiles()
    {
        foreach (WrittenAsset written in Subs) Delete(written);
        if (Main != null) Delete(Main);

        static void Delete(WrittenAsset written)
        {
            try { File.Delete(written.TempPath); } catch { }
        }
    }
}

/// <summary>An imported object written to a temp file beside the cache file it will replace.</summary>
internal sealed record WrittenAsset(Guid Guid, Asset Asset, string TempPath, DependencySerializationContext References);

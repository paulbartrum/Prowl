// This file is part of the Prowl Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Concurrent;

using Prowl.Editor.Core.Tasks;
using Prowl.Editor.Importers;
using Prowl.Runtime;
using Prowl.Runtime.Resources;

using Xunit;

namespace Prowl.Editor.Test;

/// <summary>
/// An importer that runs in the background. Its file names one sub-asset to make, or says "fail" or "load" to fail the
/// import or try to load <see cref="LoadDuringImport"/>.
/// </summary>
[ImporterFor(".bgtest")]
public sealed class BackgroundTestImporter : AssetImporter
{
    /// <summary>Imports off the main thread wait for this, so a test can act while one runs.</summary>
    public static readonly ManualResetEventSlim Gate = new(true);

    /// <summary>The contents imported so far, and whether each was on a background thread.</summary>
    public static readonly ConcurrentQueue<(string Text, bool Background)> Runs = new();

    /// <summary>The asset to load during an import.</summary>
    public static Asset? LoadDuringImport;

    /// <inheritdoc/>
    public override int Version => 1;

    /// <inheritdoc/>
    public override bool SupportsBackgroundImport => true;

    /// <inheritdoc/>
    public override Type? MainAssetType => typeof(Material);

    /// <inheritdoc/>
    public override bool Import(ImportContext ctx)
    {
        string text = File.ReadAllText(ctx.AbsolutePath);
        bool background = !AssetLoader.IsMainThread;
        Runs.Enqueue((text, background));
        if (background) Assert.True(Gate.Wait(TimeSpan.FromSeconds(30)));

        if (text == "fail") return false;
        if (text == "load") LoadDuringImport!.Load();
        ctx.AddSubAsset(text, new Material(), SubAssetIdentity.Key(text));
        ctx.SetMainAsset(new Material { Name = ctx.FileName });
        return true;
    }
}

/// <summary>Imports that run in the background: when they are put in place, and when they are thrown away.</summary>
public sealed class BackgroundImportTests : EditorTestHarness
{
    private readonly List<string> _reported = [];

    public BackgroundImportTests()
    {
        BackgroundTestImporter.Gate.Set();
        BackgroundTestImporter.Runs.Clear();
        Assets.OnAssetsImported += _reported.AddRange;
    }

    public override void Dispose()
    {
        BackgroundTestImporter.Gate.Set();
        base.Dispose();
    }

    /// <summary>Checks that an import runs on another thread, and that the previous one is used until it is done.</summary>
    [Fact]
    public void AnImport_KeepsThePreviousOneUntilItIsDone()
    {
        Guid guid = ImportNow("A.bgtest", "old");
        BackgroundTestImporter.Gate.Reset();
        Change("A.bgtest", "new");
        WaitForRuns(1);

        Assert.Equal("old", Content(guid));
        Assert.Empty(_reported);
        Assert.Single(Tasks());

        Finish();
        Assert.Equal("new", Content(guid));
        Assert.Equal([("new", true)], BackgroundTestImporter.Runs);
        Assert.Equal(["A.bgtest"], _reported);
        Assert.Empty(Tasks());
        Assert.Empty(Directory.GetFiles(Project.CachePath, "*.tmp"));
    }

    /// <summary>Checks that a file whose importer hasn't opted in is still imported straight away.</summary>
    [Fact]
    public void AnImporterThatHasNotOptedIn_RunsStraightAway()
    {
        Change("A.subtest", "one");

        Assert.False(Assets.IsImportingInBackground);
        Assert.Equal("one", Content(Assets.PathToGuid("A.subtest")));
    }

    /// <summary>Checks that an import of a file that changes meanwhile is thrown away, and the file is imported again.</summary>
    [Fact]
    public void AFileThatChangesDuringItsImport_IsImportedAgain()
    {
        BackgroundTestImporter.Gate.Reset();
        Change("A.bgtest", "first");
        WaitForRuns(1);
        // Without telling the database, as the watcher only notices a while later.
        Write("A.bgtest", "second");
        Finish();

        Assert.Equal("second", Content(Assets.PathToGuid("A.bgtest")));
        Assert.Equal(["A.bgtest"], _reported);
    }

    /// <summary>Checks that the import of a file that is deleted meanwhile leaves nothing behind.</summary>
    [Fact]
    public void AFileDeletedDuringItsImport_LeavesNothing()
    {
        BackgroundTestImporter.Gate.Reset();
        Change("A.bgtest", "one");
        WaitForRuns(1);
        Guid guid = Assets.PathToGuid("A.bgtest");
        Assets.DeleteAsset("A.bgtest");
        Finish();

        Assert.Null(Assets.GetEntry(guid));
        Assert.Empty(_reported);
        Assert.Empty(Directory.GetFiles(Project.CachePath, $"*{guid}*"));
    }

    /// <summary>Checks that an asset that is moved during its import ends up imported under its new name.</summary>
    [Fact]
    public void AnAssetMovedDuringItsImport_IsImportedAtItsNewPath()
    {
        BackgroundTestImporter.Gate.Reset();
        Change("A.bgtest", "one");
        WaitForRuns(1);
        Guid guid = Assets.PathToGuid("A.bgtest");
        Assets.MoveAsset("A.bgtest", "B.bgtest");
        Finish();

        Assert.Equal(["B.bgtest"], _reported);
        Assert.Equal("B", Load<Material>(guid)!.Name);
    }

    /// <summary>Checks that loading an asset that has never been imported doesn't wait for its background import.</summary>
    [Fact]
    public void ABlockingLoad_ImportsTheAssetItself()
    {
        BackgroundTestImporter.Gate.Reset();
        Change("A.bgtest", "one");
        WaitForRuns(1);
        Guid guid = Assets.PathToGuid("A.bgtest");

        Assert.True(Load<Material>(guid)!.IsLoaded);
        Assert.False(Assets.IsImportingInBackground);
        Assert.Equal([("one", true), ("one", false)], BackgroundTestImporter.Runs);
        Finish();
        Assert.Equal("one", Content(guid));
    }

    /// <summary>Checks that a background load waits for the background import instead of importing on the main thread.</summary>
    [Fact]
    public void ABackgroundLoad_WaitsForTheImport()
    {
        BackgroundTestImporter.Gate.Reset();
        Change("A.bgtest", "one");
        WaitForRuns(1);
        Material material = AssetDatabase.Get<Material>(Assets.PathToGuid("A.bgtest"))!;
        Task load = material.LoadAsync(TestContext.Current.CancellationToken);

        long until = Environment.TickCount64 + 200;
        while (Environment.TickCount64 < until) AssetDatabase.Pump();
        Assert.False(load.IsCompleted);

        Finish();
        PumpUntil(() => load.IsCompleted);
        Assert.True(material.IsLoaded);
        Assert.Equal([("one", true)], BackgroundTestImporter.Runs);
    }

    /// <summary>Checks that a failed import keeps the previous one, and isn't tried again each time the asset loads.</summary>
    [Fact]
    public void AnImportThatFails_KeepsThePreviousOne()
    {
        Guid guid = ImportNow("A.bgtest", "old");
        Change("A.bgtest", "fail");
        Finish();

        Assert.Equal("old", Content(guid));
        Assert.Empty(_reported);
        Assert.False(Assets.NeedsMainThread(guid));
    }

    /// <summary>Checks that an importer that loads an asset, which it must not do, doesn't hang.</summary>
    [Fact]
    public void AnImporterThatLoadsAnAsset_DoesNotHang()
    {
        Guid other = ImportNow("Other.bgtest", "other");
        BackgroundTestImporter.LoadDuringImport = AssetDatabase.Get<Material>(other);
        Change("A.bgtest", "load");
        Finish();

        Assert.False(BackgroundTestImporter.LoadDuringImport!.IsLoaded);
    }

    /// <summary>Checks that an import caught by a script reload starts again, and finishes.</summary>
    [Fact]
    public void AScriptReload_StartsImportsAgain()
    {
        BackgroundTestImporter.Gate.Reset();
        Change("A.bgtest", "one");
        WaitForRuns(1);
        Assets.RestartBackgroundImports();
        Finish();

        Assert.Equal(2, BackgroundTestImporter.Runs.Count);
        Assert.Equal("one", Content(Assets.PathToGuid("A.bgtest")));
    }

    /// <summary>Checks that an import the editor is closed during is done when the project next opens.</summary>
    [Fact]
    public void AnUnfinishedImport_IsDoneWhenTheProjectReopens()
    {
        Guid guid = ImportNow("A.bgtest", "one");
        BackgroundTestImporter.Gate.Reset();
        BackgroundTestImporter.Runs.Clear();
        // With no change to the file, as when its import settings are applied.
        Assets.ReimportInBackground(guid);
        ReopenDatabase();

        Assert.False(Assets.GetEntry(guid)!.NeedsReimport);
        Assert.Contains(("one", false), BackgroundTestImporter.Runs);
    }

    /// <summary>Checks that a texture imports in the background.</summary>
    [Fact]
    public void ATexture_ImportsInTheBackground()
    {
        // A 1x1 red PNG
        File.WriteAllBytes(AssetAbsolutePath("Red.png"), Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg=="));
        Report("Red.png");
        Assert.True(Assets.IsImportingInBackground);
        Finish();

        Assert.Equal(["Red.png"], _reported);
        Assert.Equal(1u, Load<Texture2D>(Assets.PathToGuid("Red.png"))!.Width);
    }

    private int _writes;

    /// <summary>Writes an asset file, with a write time no earlier version of it had.</summary>
    private void Write(string path, string text)
    {
        File.WriteAllText(AssetAbsolutePath(path), text);
        File.SetLastWriteTimeUtc(AssetAbsolutePath(path), DateTime.UtcNow.AddSeconds(++_writes));
    }

    /// <summary>Writes an asset file and imports it on this thread.</summary>
    private Guid ImportNow(string path, string text)
    {
        Write(path, text);
        Guid guid = Assets.ImportFile(path);
        BackgroundTestImporter.Runs.Clear();
        return guid;
    }

    /// <summary>Writes an asset file and handles the change as the editor does each frame.</summary>
    private void Change(string path, string text)
    {
        Write(path, text);
        Report(path);
    }

    /// <summary>Handles a change to a file as the editor does each frame.</summary>
    private void Report(string path)
    {
        var toImport = new List<AssetEntry>();
        var deleted = new List<string>();
        Assets.ProcessFileEvent(new FileEvent { Type = FileEventType.Modified, Path = AssetAbsolutePath(path) }, toImport, deleted);
        Assets.ImportRegistered(toImport, deleted, inBackground: true);
        Assets.UpdateBackgroundImports();
    }

    private string Content(Guid guid) => Assert.Single(Assets.GetEntry(guid)!.SubAssets).Name;

    private static List<IBackgroundTask> Tasks()
    {
        var tasks = new List<IBackgroundTask>();
        BackgroundTasks.CopyTo(tasks);
        return tasks;
    }

    private void WaitForRuns(int count) => PumpUntil(() => BackgroundTestImporter.Runs.Count >= count);

    /// <summary>Lets imports run, until none are left.</summary>
    private void Finish()
    {
        BackgroundTestImporter.Gate.Set();
        PumpUntil(() => !Assets.IsImportingInBackground);
    }

    private void PumpUntil(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(() =>
    {
        AssetDatabase.Pump();
        Assets.UpdateBackgroundImports();
        return condition();
    }, TimeSpan.FromSeconds(30)));
}

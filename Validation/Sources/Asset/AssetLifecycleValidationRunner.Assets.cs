using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using LiteQuark.Editor.LoadProfiler;
using LiteQuark.Runtime;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using static LiteQuark.Editor.BundleFixtures;

namespace LiteQuark.Editor
{
    internal sealed partial class AssetLifecycleValidationRunner : BundleValidation
    {
        private static async UniTask PreloadErrorProtocol()
        {
            var h = New();
            var invalid = false;
            try { using var batch = h.Assets.PreloadAssetHandle<TextAsset>(new[] { TextPath, "../invalid.txt" }); }
            catch (ArgumentException) { invalid = true; }
            Check(invalid && h.Locater.Calls.Count == 0 && !h.Has("text.ab"), "Invalid input rejects the whole batch before submission.");
            var missing = "assets/__session_validation/unlisted?.txt";
            Check(h.Assets.HasAsset(TextPath) && !h.Assets.HasAsset(missing) && !h.Assets.HasAsset("./" + TextPath),
                "Lookup finds the collected key and misses unlisted spellings.");
            var absentAsset = "assets/__session_validation/missing.txt";
            var preload = h.Assets.PreloadAssetHandle<TextAsset>(new[] { TextPath, TextPath.ToUpperInvariant(), missing, absentAsset });
            h.Handles.Add(preload);
            await DriveAssetsUntil(() => preload.IsDone, "Preload error details");
            await preload;
            Check(preload.State == AssetHandleState.Failed && !preload.Result && preload.TotalCount == 3 && preload.LoadedCount == 1 &&
                preload.FailedCount == 2 && preload.Errors.Count == 2 && ReferenceEquals(preload.Error, preload.Errors[0]) &&
                preload.Errors.Select(error => error.ResourceKey).SequenceEqual(preload.FailedPaths),
                "Failed preload preserves one error per failed path and exposes the first failure as Error.");
            Check(preload.Errors[0].ResourceKey == missing && preload.Errors[0].Exception == null &&
                preload.Errors[1].ResourceKey == absentAsset &&
                preload.Errors[1].Exception != null && h.AssetRefs("text.ab", TextPath) == 1,
                "Mixed batch preserves distinct causes and retains successful resources until Dispose.");
            var firstError = preload.Error;
            preload.Dispose();
            Check(preload.IsDisposed && preload.State == AssetHandleState.Failed && ReferenceEquals(preload.Error, firstError) &&
                preload.Errors.Count == 2 && h.Refs("text.ab") == 0, "Preload release does not erase errors or retain successful leases.");

            using var cts = new CancellationTokenSource();
            var cancelled = h.Assets.PreloadAssetHandle<TextAsset>(new[] { SecondTextPath }, ct: cts.Token);
            h.Handles.Add(cancelled);
            var pending = h.Assets.PreloadAssetHandle<TextAsset>(new[] { TextPath, SecondTextPath });
            h.Handles.Add(pending);
            Check(!pending.IsDone && pending.LoadedCount == 1 && h.AssetRefs("text.ab", TextPath) == 1,
                "The pending preload owns a cached asset while waiting on the shared read.");
            pending.Dispose();
            var disposeCancelled = false;
            try { await pending; } catch (OperationCanceledException) { disposeCancelled = true; }
            Check(disposeCancelled && pending.IsDisposed && pending.State == AssetHandleState.Cancelled &&
                pending.TotalCount == 2 && h.AssetRefs("text.ab", TextPath) == 0 && !cancelled.IsDone,
                "Disposing a pending preload cancels its wait, releases its cached asset and preserves the other consumer.");
            cts.Cancel();
            Check(cancelled.GetAwaiter().IsCompleted, "Main-thread cancellation completes the preload wait before Cancel returns.");
            var didCancel = false;
            try { await cancelled; } catch (OperationCanceledException ex) when (ex.CancellationToken == cts.Token) { didCancel = true; }
            Check(didCancel && cancelled.State == AssetHandleState.Cancelled && cancelled.Error == null && !cancelled.IsDisposed,
                "Preload cancellation ends waiting without masquerading as explicit disposal or a loading error.");
            await DriveAssetsUntil(() => h.AssetRefs("text.ab", SecondTextPath) == 0, "Cancelled preload lease cleanup");
            Check(cancelled.State == AssetHandleState.Cancelled && cancelled.Errors.Count == 0 && cancelled.LoadedCount == 0 &&
                pending.LoadedCount == 1 && pending.Errors.Count == 0,
                "Late child completion does not change cancelled preload statistics or errors.");
            cancelled.Dispose();

            using var empty = h.Assets.PreloadAssetHandle<TextAsset>(Array.Empty<string>());
            await empty;
            empty.Dispose();
            Check(empty.State == AssetHandleState.Succeeded && empty.Result && empty.IsDisposed && empty.Error == null,
                "An empty successful preload retains its bool result after Dispose.");
        }

        private static async UniTask HandleProgress()
        {
            foreach (var retain in new[] { false, true })
            {
                LiteRuntime.Setting.Asset.EnableRetain = retain;
                var h = New(true);
                var failed = h.Asset<AnimationClip>(SpawnPath);
                h.Provider.Tick(0);
                var material = h.Finish("b.ab", true);
                var initial = failed.Progress;
                Check(initial == 0.125f, "One shared material contributes once across four Bundle files.");
                foreach (var path in new[] { "a.ab", "c.ab" })
                {
                    h.Locater.Manual[path].Fail(new InvalidOperationException("Prefab read failed"));
                    h.Provider.Tick(0);
                }
                var last = failed.Progress;
                Check(!failed.IsDone && (material != null) == retain && last >= initial && last < 1f,
                    $"Pending progress stays monotonic when both parents release the material (retain={retain}).");
                h.Finish("spawn.ab", true);
                Check(failed.State == AssetHandleState.Failed && failed.Progress == last,
                    "The failed handle keeps its last observed progress.");

                // The retry, scene and prefab consumers all share the same material.
                var retry = h.Asset<AnimationClip>(SpawnPath);
                var prefab = h.Asset<GameObject>(PrefabPath);
                var scene = h.Scene();
                var instance = h.Assets.InstantiateHandle(PrefabPath, null);
                var batch = h.Assets.PreloadAssetHandle<GameObject>(new[] { PrefabPath });
                h.Handles.Add(instance);
                h.Handles.Add(batch);
                using var ct = new CancellationTokenSource();
                var canceled = h.Asset<GameObject>(PrefabPath, ct.Token);
                if (!retain)
                {
                    Check(prefab.Progress == 0f && instance.Progress == 0f && scene.Progress == 0f && batch.Progress == 0f,
                        "Queued handles with no cached Bundle start at zero.");
                }

                h.Provider.Tick(0);
                if (!retain) h.Finish("b.ab", true);
                var partial = canceled.Progress;
                Check(!retry.IsDone && retry.Progress == initial && !prefab.IsDone && partial == 0.25f &&
                    prefab.Progress == partial && instance.Progress == partial && batch.Progress == partial && scene.Progress == partial,
                    $"The retry counts four files and the other handles each count two (retain={retain}).");
                ct.Cancel();
                foreach (var path in new[] { "a.ab", "c.ab", "spawn.ab", "scene.ab" }) h.Finish(path, true);
                await DriveAssetsUntil(() => retry.IsDone && prefab.IsDone && instance.IsDone && batch.IsDone && scene.IsDone, "Progress after retry");
                Check(retry.Result != null && prefab.Result != null && instance.Result != null && batch.Result && scene.Result.HasValue &&
                    retry.Progress == 1f && prefab.Progress == 1f && instance.Progress == 1f && batch.Progress == 1f && scene.Progress == 1f,
                    "Every successful handle reaches one after delivery.");
                Check(canceled.State == AssetHandleState.Cancelled && canceled.Progress == partial && failed.Progress == last,
                    "Finishing the shared reads preserves the cancelled and failed handles' last progress.");
                await Cleanup();
            }
        }

        private static async UniTask DependencyGraph(ProfilerCore profiler)
        {
            // Both prefab loads already own the shared material when the animation joins them.
            var h = New(true);
            var a = PriorityAsset<GameObject>(h, PrefabPath, AssetLoadPriority.Low);
            var c = PriorityAsset<GameObject>(h, SecondPrefabPath, AssetLoadPriority.Low);
            var spawn = PriorityAsset<AnimationClip>(h, SpawnPath, AssetLoadPriority.High);
            var session = LatestSession;
            Check(CachePriority(h, "b.ab") == AssetLoadPriority.High && h.Refs("b.ab") == 2,
                "The root promotes the shared leaf through both parents without acquiring another lease on it.");
            h.Provider.Tick(0);
            Check(h.Locater.Calls.Count == 4 && h.Locater.Calls.Values.All(count => count == 1),
                "All four files start in the same tick, including one shared material read.");
            var root = h.Finish("spawn.ab", true);
            var first = h.Finish("a.ab", true);
            var second = h.Finish("c.ab", true);
            Check(!spawn.IsDone && spawn.Progress == 0.375f && a.Progress == 0.25f && c.Progress == 0.25f,
                "Three of four distinct Bundle reads contribute to the root's first half of progress.");
            var direct = h.Asset<Material>(MaterialPath);
            var leafSession = LatestSession;
            var leaf = h.Finish("b.ab", true);
            await DriveAssetsUntil(() => spawn.IsDone && a.IsDone && c.IsDone && direct.IsDone, "Shared nested dependency delivery");
            var prefabs = spawn.Result.events.Select(e => e.objectReferenceParameter).ToArray();
            Check(spawn.Progress == 1f && prefabs.Contains(a.Result) && prefabs.Contains(c.Result) && direct.Result != null &&
                a.Result.GetComponent<Renderer>().sharedMaterial == direct.Result && c.Result.GetComponent<Renderer>().sharedMaterial == direct.Result,
                "Both animation event targets resolve with the same native material.");
            var shared = session.Records.Single(r => r.Type == AssetLoadEventType.Bundle && r.BundlePath == "b.ab");
            var edges = session.DependencyTree.Children.Single().Children.SelectMany(parent => parent.Children).ToArray();
            Check(session.BundleCount == 4 && leafSession.BundleCount == 1 && leafSession.Records.Contains(shared) &&
                profiler.GetStatistics().BundleCount == 4 && profiler.GetStatistics().TotalSize == session.TotalSize &&
                edges.Length == 2 && edges.All(edge => edge.Record == shared) && edges.Count(edge => edge.IsShared) == 1,
                "Both diamond edges and the direct material session share one read, expanded once.");
            var tree = new ProfilerTreeView(new TreeViewState());
            tree.Refresh();
            tree.ExpandAll();
            var alias = tree.GetRows().Cast<ProfilerTreeItem>().Single(i => i.Session == session && i.Record == shared && i.Key.SharedParent != 0);
            tree.SetSelection(new[] { alias.id });
            tree.multiColumnHeader.SetSorting(3, true);
            Check(tree.GetRows().Cast<ProfilerTreeItem>().Single(i => i.id == tree.GetSelection().Single()).Key == alias.Key,
                "Sorting preserves the selected shared branch and its expanded ancestors.");

            a.Dispose();
            c.Dispose();
            direct.Dispose();
            spawn.Dispose();
            h.Assets.UnloadUnusedAssets(1);
            Check(root == null && first != null && second != null && leaf != null, "The first pass releases only the animation.");
            h.Assets.UnloadUnusedAssets(1);
            Check(first == null && second == null && leaf != null, "The second pass releases both prefab owners.");

            // Only b.ab is warm. Exercise two parents and both orders of a direct + indirect reference.
            await Reload(SpawnPath, "a.ab", "c.ab", "spawn.ab");
            await Reload(PrefabFirstPath, "a.ab", "prefab-first.ab");
            await Reload(MaterialFirstPath, "c.ab", "material-first.ab");
            h.Assets.UnloadUnusedAssets(1);
            Check(leaf == null, "The material unloads after all owners release it.");

            async UniTask Reload(string path, params string[] reads)
            {
                profiler.Clear();
                var clip = h.Asset<AnimationClip>(path);
                var recorded = LatestSession;
                h.Provider.Tick(0);
                foreach (var file in reads) h.Finish(file, true);
                await DriveAssetsUntil(() => clip.IsDone, "Cached material in " + path);
                Check(clip.Result != null && h.Refs("b.ab") == 2 && h.Locater.Calls["b.ab"] == 1,
                    $"Both references in {path} reuse the same material read.");

                var hits = recorded.Records.Where(r => r.Type == AssetLoadEventType.Bundle && r.BundlePath == "b.ab").ToArray();
                var stats = profiler.GetStatistics();
                Check(hits.Length == 2 && hits[0].RecordId != hits[1].RecordId &&
                    hits.All(r => r.IsSuccess && r.Source == AssetLoadEventSource.Cached) &&
                    stats.BundleCount == reads.Length + 2 && stats.CachedBundleCount == 2,
                    $"The session and global statistics preserve both cache hits for {path}.");
                var size = reads.Append("b.ab").Sum(file => new FileInfo(Path.Combine(BundleFolder, file)).Length);
                Check(recorded.BundleCount == reads.Length + 1 && recorded.TotalSize == size && stats.TotalSize == size - hits[0].Size,
                    $"The session counts each file once for {path}, while global loaded size excludes both hits.");
                clip.Dispose();
                h.Assets.UnloadUnusedAssets(2);
            }
        }

        private static async UniTask<bool> ObserveCancellation(AssetHandle<TextAsset> handle, CancellationToken expected)
        {
            try { await handle; }
            catch (OperationCanceledException ex) { return ex.CancellationToken == expected; }
            return false;
        }

        private static async UniTask SharedCancellationFailureRetry(ProfilerCore profiler)
        {
            var h = New(true, 1);
            var b = PriorityAsset<TextAsset>(h, TextPath, AssetLoadPriority.High);
            using var cts = new CancellationTokenSource();
            var a = h.Asset<TextAsset>(TextPath, cts.Token);
            var interrupted = profiler.GetAllSessions();
            cts.Cancel();
            Check(a.GetAwaiter().IsCompleted && await ObserveCancellation(a, cts.Token) && await ObserveCancellation(a, cts.Token),
                "Cancellation before the first await preserves the original token on repeated waits.");
            var preCancelled = h.Asset<TextAsset>(TextPath, cts.Token);
            Check(preCancelled.State == AssetHandleState.Cancelled && await ObserveCancellation(preCancelled, cts.Token) &&
                profiler.GetAllSessions().Count == interrupted.Count, "A pre-cancelled Handle preserves its token without starting a request.");
            var original = new InvalidOperationException("Injected shared bundle failure");
            AssetHandle<TextAsset> b2 = null;
            AssetError oldError = null;
            async UniTask RetryB()
            {
                await b;
                oldError = b.Error;
                await b;
                Check(b.State == AssetHandleState.Failed && b.Result == null && b.Error == oldError && oldError.ResourceKey == "text.ab" &&
                    oldError.Message == original.Message && ReferenceEquals(oldError.Exception, original),
                    "Failure publishes the actual failed Bundle and original exception before retry.");
                b.Dispose();
                b2 = PriorityAsset<TextAsset>(h, TextPath, AssetLoadPriority.Low);
                Check(h.AssetRefs("text.ab", TextPath) == 2 && b2.State == AssetHandleState.Pending,
                    "New retry and old cancelled request each retain their own Lease during failure dispatch.");
            }
            var continuation = RetryB();
            h.Provider.Tick(0);
            h.Locater.Manual["text.ab"].Fail(original);
            h.Provider.Tick(0);
            await continuation;
            Check(a.State == AssetHandleState.Cancelled && a.Error == null && b2.Error == null &&
                h.AssetRefs("text.ab", TextPath) == 1 && h.Refs("text.ab") == 1,
                "Old failure releases only A's Lease and leaves B2's ownership and state intact.");
            Check(CachePriority(h, "text.ab") == AssetLoadPriority.Low, "Failed round does not retain its high priority on retry.");
            var retry = LatestSession;
            Check(interrupted.Count == 2 && interrupted.All(s => s.State == ProfilerSessionState.Failed) &&
                interrupted[0].Records.Single() == interrupted[1].Records.Single() &&
                retry.State == ProfilerSessionState.Pending && profiler.GetStatistics().TotalSize == 0,
                "Both original sessions share the failed read. The second End leaves the retry pending.");

            h.Finish("text.ab", true);
            var duplicate = h.Asset<TextAsset>(TextPath);
            var joined = LatestSession;
            await DriveAssetsUntil(() => b2.IsDone && duplicate.IsDone, "Immediate shared retry success");
            var extracted = retry.Records.Single(r => r.Type == AssetLoadEventType.Asset);
            var hit = joined.Records.Single(r => r.Type == AssetLoadEventType.Bundle);
            var stats = profiler.GetStatistics();
            Check(duplicate.Result == b2.Result && retry.State == ProfilerSessionState.Succeeded &&
                joined.State == ProfilerSessionState.Succeeded && joined.SessionId != retry.SessionId &&
                hit.Source == AssetLoadEventSource.Cached && hit.RecordId == joined.MainBundleRecordId &&
                joined.Records.Contains(extracted) && retry.DependencyTree.Children.Single().Children.Single().Record == extracted &&
                joined.DependencyTree.Children.Single().Children.Single().Record == extracted,
                "During extraction a duplicate request owns its Bundle hit and shares the Asset record with the retry.");
            Check(stats.BundleCount == 3 && stats.CachedBundleCount == 1 && stats.AssetCount == 1 && stats.TotalSize == hit.Size &&
                retry.TotalSize == hit.Size && joined.TotalSize == hit.Size,
                "Only the successful cold read adds global bytes, and each request counts its own Bundle.");
            Check(b2.State == AssetHandleState.Succeeded && b2.Result != null && b2.Error == null &&
                b.State == AssetHandleState.Failed && b.IsDisposed && ReferenceEquals(b.Error, oldError),
                "Successful retry neither replaces the old error nor revives the failed Handle.");
        }

        private static async UniTask DependencyRetention()
        {
            var h = New();
            var handle = h.Asset<GameObject>(PrefabPath);
            await DriveAssetsUntil(() => handle.IsDone, "Dependency retention prefab");
            var prefab = handle.Result;
            var material = prefab.GetComponent<Renderer>().sharedMaterial;
            var peer = h.Assets.InstantiateHandle(PrefabPath, null);
            h.Handles.Add(peer);
            await DriveAssetsUntil(() => peer.IsDone, "Second prefab owner");
            handle.Dispose();
            Check(peer.Result.GetComponent<Renderer>().sharedMaterial == material, "Releasing one owner preserves the shared dependency.");
            peer.Dispose();
            Check(h.Refs("a.ab") == 0 && h.Refs("b.ab") == 1,
                "Idle parent starts retention but continues to own its dependency.");
            h.Provider.Tick(299);
            Check(prefab != null && material != null && h.Refs("b.ab") == 1,
                "Retained parent and its material remain intact before parent expiry.");
            var again = h.Asset<GameObject>(PrefabPath);
            Check(again.IsDone && again.Result == prefab && again.Result.GetComponent<Renderer>().sharedMaterial == material,
                "Cached prefab reuses its protected dependency without broken material references.");
            again.Dispose();
            h.Provider.Tick(301);
            Check(!h.Has("a.ab") && h.Has("b.ab") && h.Refs("b.ab") == 0 &&
                h.Cache("b.ab").IsLoaded && h.Cache("b.ab").IsRetained && material != null,
                "Actual parent unload releases dependency and starts its separate retention period.");
            h.Provider.Tick(299);
            Check(h.Has("b.ab") && material != null, "Dependency retains its full 300-second window after parent unload.");
            h.Provider.Tick(2);
            Check(!h.Has("b.ab") && material == null, "Dependency is destroyed after its own retention expires.");
        }

        private static async UniTask DependencyFailure(ProfilerCore profiler)
        {
            foreach (var (startLate, clear) in new[] { (false, false), (true, false), (false, true) })
            {
                profiler.SetEnabled(!startLate);
                var h = New(true);
                var material = h.Asset<Material>(MaterialPath);
                h.Provider.Tick(0);
                if (clear) profiler.Clear();
                profiler.SetEnabled(true);

                var previousReads = profiler.GetRecordsByPath("b.ab").Count;
                var spawn = h.Asset<AnimationClip>(SpawnPath);
                var rootSession = LatestSession;
                using var preload = h.Assets.PreloadAssetHandle<GameObject>(new[] { PrefabPath });
                var originalSession = LatestSession;
                h.Provider.Tick(0);
                var root = h.Finish("spawn.ab", true);
                var original = new InvalidOperationException("Injected dependency failure");
                h.Locater.Manual["b.ab"].Fail(original);
                h.Provider.Tick(0);
                h.Assets.UnloadUnusedAssets();
                h.Provider.Tick(1000);
                Check(material.State == AssetHandleState.Failed && h.Cache("b.ab").Stage == AssetCacheStage.Idle && h.Refs("b.ab") == 2,
                    "Both pending prefabs still hold the failed material cache.");
                Check(profiler.GetRecordsByPath("b.ab").Count == previousReads + (startLate || clear ? 0 : 1),
                    $"Joining twice records one material read only when Begin was observed (late={startLate}, clear={clear}).");

                // Join one parent before the independent retry and the other while it is running.
                var a = h.Asset<UnityEngine.Object>(PrefabPath);
                var first = LatestSession;
                var retry = h.Asset<Material>(MaterialPath);
                var retrySession = LatestSession;
                h.Provider.Tick(0);
                var c = h.Asset<GameObject>(SecondPrefabPath);
                var second = LatestSession;
                h.Finish("b.ab", true);
                await DriveAssetsUntil(() => retry.IsDone, "Independent material retry");
                Check(retry.Result != null && !a.IsDone && !c.IsDone && !spawn.IsDone &&
                    retrySession.Records.Single(r => r.Type == AssetLoadEventType.Bundle).IsSuccess,
                    "The retry records its own success while the original parents are pending.");
                retry.Dispose();

                var other = h.Finish("c.ab", true);
                Check(other == null && h.Refs("b.ab") == 1, "Only the remaining prefab holds the material after the first rollback.");
                var main = h.Finish("a.ab", true);
                await preload;
                var error = material.Error;
                Check(error.ResourceKey == "b.ab" && error.Message == original.Message && ReferenceEquals(error.Exception, original) &&
                    ReferenceEquals(spawn.Error, error) && ReferenceEquals(a.Error, error) && ReferenceEquals(c.Error, error),
                    "The retry does not replace the original material error on either branch.");
                Check(preload.State == AssetHandleState.Failed && !preload.Result && preload.FailedPaths.Single() == PrefabPath &&
                    ReferenceEquals(preload.Error, error) && ReferenceEquals(preload.Errors.Single(), error),
                    "Preload retains the requested path and the same dependency error.");
                Check(main == null && root == null && h.Refs("a.ab") == 0 && h.Refs("b.ab") == 0,
                    "Failed parents release their files and all dependency leases.");

                var read = rootSession.Records.SingleOrDefault(r => r.BundlePath == "b.ab");
                var leaf = originalSession.DependencyTree.Children.Single().Children.SingleOrDefault();
                Check(startLate || clear ? read == null && leaf == null : read != null && !read.IsSuccess && leaf?.Record == read,
                    $"The original sessions only include the failure if its Begin was recorded (late={startLate}, clear={clear}).");
                foreach (var session in new[] { first, second })
                {
                    var parent = session.DependencyTree.Children.Single();
                    Check(!parent.Record.IsSuccess && parent.Record.Dependencies.SequenceEqual(new[] { "b.ab" }) &&
                        parent.Children.Count == 0 && session.BundleCount == 1 && session.TotalSize == parent.Record.Size &&
                        session.Records.All(r => r.BundlePath != "b.ab"),
                        $"Late {parent.Record.BundlePath} declares the material without counting its retry (late={startLate}, clear={clear}).");
                }
                await Cleanup();
                Check(ReferenceEquals(a.Error.Exception, original), "Shutdown preserves the original failure.");
            }

            // A is still pending after its material failed. Only C starts a new read for the same path.
            var branch = New(true);
            var earlier = branch.Asset<GameObject>(PrefabPath);
            branch.Provider.Tick(0);
            branch.Locater.Manual["b.ab"].Fail(new InvalidOperationException("First material read failed"));
            branch.Provider.Tick(0);
            var joined = branch.Asset<AnimationClip>(SpawnPath);
            var branchSession = LatestSession;
            branch.Provider.Tick(0);
            foreach (var path in new[] { "b.ab", "a.ab", "c.ab", "spawn.ab" }) branch.Finish(path, true);
            var branches = branchSession.DependencyTree.Children.Single().Children;
            var failed = branches.Single(node => node.Record.BundlePath == "a.ab");
            var succeeded = branches.Single(node => node.Record.BundlePath == "c.ab");
            Check(earlier.Error != null && joined.Error == earlier.Error && failed.Children.Count == 0 &&
                succeeded.Children.Single().Record == branchSession.Records.Single(r => r.BundlePath == "b.ab" && r.IsSuccess),
                "Only C owns the successful retry. A cannot acquire it by matching the same material path.");
        }

        private static void CheckProfilerExports(ProfilerCore profiler, ProfilerSession cached, ProfilerSession joined)
        {
            var root = ValidationEnvironment.Reports("lifecycle");
            var json = Path.Combine(root, "sessions.json");
            var csv = Path.Combine(root, "records.csv");
            var html = Path.Combine(root, "timeline.html");
            var previous = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                var samples = profiler.GetAllSessions();
                samples.Add(joined);
                ProfilerExportUtils.ExportToJson(samples, json);
                ProfilerExportUtils.ExportToCsv(profiler.GetAllRecords(), csv);
                ProfilerExportUtils.ExportTimelineHtml(new List<ProfilerSession> { cached, joined }, html);
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }

            var sessions = LitJson.JsonMapper.ToObject(File.ReadAllText(json))["sessions"];
            Check((bool)sessions[0]["isSuccess"] && (string)sessions[1]["state"] == "Interrupted" && sessions[1]["isSuccess"] == null,
                "Sessions JSON parses with an explicit interrupted state and no invented failure.");
            var shared = joined.Records.Single(r => r.RecordId == joined.MainBundleRecordId);
            var full = shared.EndTimestamp - shared.StartTimestamp;
            var inSession = shared.EndTimestamp - joined.RequestTimestamp;
            var lines = File.ReadAllLines(csv);
            Check(lines.All(line => line.Split(',').Length == 9) &&
                lines.Single(line => line.StartsWith(shared.RecordId + ",")).Split(',')[5] == full.ToString("F2", CultureInfo.InvariantCulture) &&
                (double)sessions[2]["records"][0]["duration"] == full,
                "JSON and CSV retain the full operation duration for a late subscriber.");
            var bars = File.ReadAllLines(html).Where(line => line.Contains("class=\"bar ")).ToArray();
            Check(bars.Length == 2 + joined.Records.Count && bars.All(line => line.Contains("width:") && !line.Contains(',')) &&
                bars.Take(2).All(line => line.Contains("Duration:") && !line.Contains("Full Operation")) &&
                bars.Take(2).Select(line => line.Split("top:")[1].Split("px")[0]).Distinct().Count() == 2,
                "Cached Bundle and Asset operations have one duration each on separate rows with invariant HTML coordinates.");
            Check(bars.Single(line => line.Contains(shared.BundlePath)).Contains(FormattableString.Invariant(
                $"In Session: {inSession:F1}ms&#10;Full Operation: {full:F1}ms")),
                "The shared Bundle tooltip shows the interval in this session and the full operation.");
        }

        private static async UniTask ProfilerHistory(ProfilerCore profiler)
        {
            var recordLimit = profiler.MaxRecordCount;
            var sessionLimit = profiler.MaxSessionCount;
            var window = ScriptableObject.CreateInstance<ProfilerWindow>();
            try
            {
                profiler.MaxRecordCount = 2;
                profiler.MaxSessionCount = 1;
                var h = New(true);
                var first = h.Asset<GameObject>(PrefabPath);
                var original = LatestSession;
                h.Provider.Tick(0);
                h.Finish("b.ab", true);
                var material = original.Records.Single(r => r.BundlePath == "b.ab");

                // The second type joins the same pending Bundle in a later profiler millisecond.
                await ValidationWait.Until(() => ProfilerCore.Timestamp > material.EndTimestamp, "Separate the two Bundle requests");
                var late = h.Asset<UnityEngine.Object>(PrefabPath);
                var joined = LatestSession;
                var text = h.Asset<TextAsset>(TextPath);
                h.Provider.Tick(0);
                h.Finish("text.ab", true);
                await DriveAssetsUntil(() => text.IsDone, "Evict the material from global profiler history");
                Check(text.Result != null && !first.IsDone && profiler.GetRecordsByPath("b.ab").Count == 0,
                    "Unrelated loads evict the material while the prefab is still pending.");

                var tree = Get<ProfilerTreeView>(window, "_treeView");
                var timeline = Get<ProfilerTimelineView>(window, "_timelineView");
                tree.Refresh();
                var selection = tree.GetRows().OfType<ProfilerTreeItem>().Where(row => row.LoadType == AssetLoadEventType.Session)
                    .OrderBy(row => row.SessionId).Select(row => row.id).ToArray();
                tree.SetSelection(selection, TreeViewSelectionOptions.FireSelectionChanged);
                var groups = Get<List<ProfilerTimelineLayout>>(timeline, "_sessionGroups");
                Check(selection.Length == 3 && joined.Records.Count == 0 && groups.Count == 2 && groups[0].Session == original &&
                    groups[1].Session.RequestPath == TextPath && groups[1].Rows.All(row => row.Record.BundlePath == "text.ab"),
                    "An empty middle session leaves the later timeline rows in their own group.");

                profiler.MaxSessionCount = sessionLimit;
                profiler.MaxRecordCount = recordLimit;
                tree.SetSelection(new[] { selection[0] }, TreeViewSelectionOptions.FireSelectionChanged);
                Check(window.DetailSession == original && original.State == ProfilerSessionState.Pending,
                    "The selected live request is pending while a completed text session remains visible at history capacity one.");
                h.Asset<TextAsset>(TextPath).Dispose();
                h.Finish("a.ab", true);
                await DriveAssetsUntil(() => first.IsDone && late.IsDone, "Both same-Bundle requests complete");
                Check(first.Result != null && first.Result == late.Result && h.Locater.Calls["a.ab"] == 1,
                    "Both sessions share the same native prefab read.");
                Check(original.BundleCount == 2 && material.IsSuccess && original.Records.Contains(material),
                    "The original session retains the material record after global eviction.");
                var parent = joined.DependencyTree.Children.Single();
                Check(joined.BundleCount == 1 && joined.TotalSize == parent.Record.Size && parent.Record.BundlePath == "a.ab" &&
                    parent.Record.Dependencies.SequenceEqual(new[] { "b.ab" }) && joined.Records.All(r => r.BundlePath == "a.ab"),
                    "The late session lists the declared dependency without counting its earlier load.");

                tree.Refresh();
                var refreshed = tree.GetRows().Cast<ProfilerTreeItem>().Single(i => i.id == tree.GetSelection().Single());
                Check(refreshed.Session == original && refreshed.State == ProfilerSessionState.Succeeded &&
                    window.DetailSession == original && refreshed.Duration == original.TotalDuration,
                    "A new request and completion preserve selection and update the status and duration.");
                tree.ExpandAll();
                var item = tree.GetRows().OfType<ProfilerTreeItem>().Single(row =>
                    row.RecordId == joined.MainBundleRecordId && row.SessionId == joined.SessionId);
                tree.SetSelection(new[] { item.id }, TreeViewSelectionOptions.FireSelectionChanged);
                var selected = groups.Single();
                Check(selected.Session == joined && selected.Rows.Count > 0 &&
                    selected.Rows.All(row => row.StartTimestamp >= joined.RequestTimestamp && row.EndTimestamp <= joined.EndTimestamp) &&
                    Get<ProfilerRecord>(window, "_selectedRecord") == item.Record && window.DetailSession == joined,
                    "Selecting a shared Bundle row uses its own session and clips records to that time range.");
                var shared = item.Record;
                var clipped = selected.Rows.Single(row => row.Record == shared);
                var originalItem = tree.GetRows().Cast<ProfilerTreeItem>().Single(i => i.Session == original && i.Record == shared);
                Check(item.Duration == shared.EndTimestamp - joined.RequestTimestamp && clipped.Duration == item.Duration &&
                    item.Duration < originalItem.Duration && originalItem.Duration == shared.Duration,
                    "The same Bundle has a shorter duration in the late session's tree and timeline.");
                foreach (var mode in new[] { ProfilerViewMode.Records, ProfilerViewMode.Hotspots })
                {
                    window.SetViewMode(mode);
                    var global = tree.GetRows().Cast<ProfilerTreeItem>().Single(i => i.id == tree.GetSelection().Single());
                    Check(global.Record == shared && global.Duration == shared.Duration && window.DetailSession == null &&
                        Get<ProfilerRecord>(window, "_selectedRecord") == shared,
                        mode + " shows the full shared operation in both the selected row and its details.");
                }
                window.SetViewMode(ProfilerViewMode.Timeline);
                Check(window.DetailSession == joined && groups.Single().Session == joined,
                    "Timeline restores the selected late session after switching through global views.");
                window.SetViewMode(ProfilerViewMode.Sessions);
                Check(window.DetailSession == joined && tree.GetSelection().Count == 1 &&
                    new ProfilerRecordInterval(shared, window.DetailSession).Duration == clipped.Duration,
                    "Returning to Sessions restores the selected operation's clipped duration.");
                profiler.MaxSessionCount = 1;
                h.Asset<TextAsset>(TextPath).Dispose();
                var cached = LatestSession;
                tree.Refresh();
                Check(tree.GetSelection().Count == 0 && !profiler.GetAllSessions().Contains(joined) && selected.Session.SessionId == item.SessionId &&
                    selected.Session.RequestPath == PrefabPath && selected.Rows.All(row => joined.Records.Contains(row.Record)),
                    "Evicting the selected session preserves its timeline header and records.");
                profiler.MaxSessionCount = 2;
                var other = h.Asset<GameObject>(SecondPrefabPath);
                var partial = LatestSession;
                h.Provider.Tick(0);
                profiler.SetEnabled(false);
                var stoppedAt = partial.EndTimestamp;
                h.Finish("c.ab", true);
                await DriveAssetsUntil(() => other.IsDone, "Finish the prefab after recording stops");
                profiler.SetEnabled(true);
                Check(other.Result != null && partial.State == ProfilerSessionState.Interrupted && partial.EndTimestamp == stoppedAt &&
                    partial.Records.Single().BundlePath == "b.ab" && profiler.GetAllSessions().SequenceEqual(new[] { cached, partial }),
                    "Stopping preserves the observed dependency and freezes the interrupted session independently of the real result.");
                CheckProfilerExports(profiler, cached, joined);

                window.ClearHistory();
                Check(groups.Count == 0 && tree.GetSelection().Count == 0 && window.DetailSession == null &&
                    Get<ProfilerRecord>(window, "_selectedRecord") == null &&
                    profiler.GetAllRecords().Count == 0 && profiler.GetAllSessions().Count == 0,
                    "Clear empties history, timeline, selection and details together.");
            }
            finally
            {
                profiler.MaxRecordCount = recordLimit;
                profiler.MaxSessionCount = sessionLimit;
                UnityEngine.Object.DestroyImmediate(window);
            }
        }

        private static async UniTask ShutdownBeforeBundleDelivery()
        {
            var h = New();
            var handle = h.Asset<TextAsset>(TextPath);
            h.Provider.Tick(0f);
            await ValidationWait.Until(() => AssetBundle.GetAllLoadedAssetBundles().Any(b => b.name == "text.ab"), "Bundle loads before delivery");
            var bundle = AssetBundle.GetAllLoadedAssetBundles().Single(b => b.name == "text.ab");
            h.Locater.Opened.Add(bundle);
            Check(bundle != null && !handle.IsDone, "The native Bundle is loaded and its Handle still awaits delivery.");

            var shutdown = h.Shutdown();
            var retry = h.Asset<TextAsset>(SecondTextPath);
            await shutdown;
            Check(retry.State == AssetHandleState.Failed && retry.Result == null, "Closing rejects new work during handoff.");
            Check(bundle == null && handle.State == AssetHandleState.Failed && handle.Result == null,
                "Shutdown releases the undelivered Bundle and fails the waiting Handle.");
        }

        private static async UniTask ShutdownWithPendingDependency()
        {
            foreach (var dependencyFirst in new[] { true, false })
            {
                var delayed = New(true);
                var material = dependencyFirst ? delayed.Asset<Material>(MaterialPath) : null;
                var prefab = delayed.Asset<GameObject>(PrefabPath);
                material ??= delayed.Asset<Material>(MaterialPath);
                delayed.Provider.Tick(0);
                var main = delayed.Finish("a.ab", true);
                var order = dependencyFirst ? "dependency first" : "parent first";
                Check(main != null && ReferenceEquals(NativeBundle(delayed.Cache("a.ab").Bundle), main) && !prefab.IsDone && !material.IsDone,
                    $"The cache owns the main Bundle while both Handles wait ({order}).");

                var closing = delayed.Shutdown();
                var heldDuringCleanup = closing.Status == UniTaskStatus.Pending && main != null;
                var handlesFailed = prefab.State == AssetHandleState.Failed && material.State == AssetHandleState.Failed;
                await closing;
                Check(handlesFailed, $"Shutdown fails both pending Handles before cleanup completes ({order}).");
                Check(heldDuringCleanup, $"The native main Bundle stays loaded while shutdown is pending ({order}).");
                Check(main == null, $"Shutdown releases the main Bundle after cleanup ({order}).");
                await Cleanup();
            }

            var h = New();
            var handle = h.Asset<GameObject>(PrefabPath);
            h.Provider.Tick(0);
            LiteRuntime.Task.Tick(0);
            var shutdown = h.Shutdown();
            Check(shutdown.Status == UniTaskStatus.Pending && handle.State == AssetHandleState.Failed,
                "Closing ends the prefab Handle's wait while its Bundle loads are in flight.");
            await shutdown;
            Check(!AssetBundle.GetAllLoadedAssetBundles().Any(bundle => bundle.name == "a.ab" || bundle.name == "b.ab"),
                "The old prefab Bundle and its dependency have both been released.");
            await Cleanup();

            var next = New();
            var fresh = next.Asset<GameObject>(PrefabPath);
            await DriveAssetsUntil(() => fresh.IsDone, "Reload the same prefab after shutdown");
            Check(fresh.Result != null && fresh.Result.GetComponent<Renderer>().sharedMaterial != null,
                "The next session can immediately reopen the same prefab and dependency files.");
        }

        private static async UniTask RemoteCleanup()
        {
            var baseline = AssetBundle.GetAllLoadedAssetBundles().Select(bundle => bundle.GetInstanceID()).ToHashSet();
            var info = new BundleInfo(1, "b.ab", new[] { MaterialPath }, null);
            var pack = new VersionPackInfo("validation", "windows", false, false, new[] { info });
            var callbacks = 0;
            var server = new BundleHttpServer(File.ReadAllBytes(Path.Combine(BundleFolder, info.BundlePath)));
            using (server)
            {
                var origin = new Uri(server.Url).GetLeftPart(UriPartial.Authority);
                var provider = new RemoteBundleProvider(origin) { DisableUnityWebCache = true };
                var loader = new AssetBundleLoader(provider, pack, 1);
                try
                {
                    loader.LoadBundle(info, AssetLoadPriority.Normal, _ => callbacks++);
                    loader.Tick(0);
                    await ValidationWait.Until(() => server.BodyStarted || server.Work.IsCompleted, "First HTTP body segment");
                    Check(server.BodyStarted && !server.Work.IsCompleted, "The server holds the second half of the Bundle response.");
                    await ValidationWait.Until(() => loader.GetProgress(info.BundlePath) is > 0f and < 1f, "Partial HTTP Bundle progress");
                    Check(!server.Work.IsCompleted, "The submitted Bundle task reports a partial native download while the response is held.");
                }
                finally
                {
                    var shutdown = loader.DisposeAsync();
                    await ValidationWait.Until(() => shutdown.Status.IsCompleted(), "Loader shutdown with HTTP body held");
                    await shutdown;
                }
                await ValidationWait.Until(() => server.ClientClosed, "Client disconnects before the server releases the body");
            }
            await ValidationWait.Until(() => server.Work.IsCompleted, "Loopback server shutdown");
            Check(!server.Work.IsFaulted && callbacks == 0, "The interrupted download delivers no result.");
            Check(!AssetBundle.GetAllLoadedAssetBundles().Any(bundle => !baseline.Contains(bundle.GetInstanceID())),
                "The interrupted download leaves no native Bundle loaded.");
        }

        private static async UniTask InstantiateFailureProtocol()
        {
            var h = New();
            var prefab = h.Asset<GameObject>(PrefabPath);
            using var cts = new CancellationTokenSource();
            var cancelled = h.Assets.InstantiateHandle(PrefabPath, null, ct: cts.Token);
            h.Handles.Add(cancelled);
            cts.Cancel();
            var didCancel = false;
            try { await cancelled; } catch (OperationCanceledException) { didCancel = true; }
            Check(didCancel && cancelled.State == AssetHandleState.Cancelled && cancelled.Error == null &&
                !cancelled.IsDisposed, "GameObject token cancellation immediately publishes Cancelled and no error.");
            await DriveAssetsUntil(() => prefab.IsDone, "Prefab for instantiate failure");
            Check(cancelled.Result == null && h.AssetRefs("a.ab", PrefabPath, typeof(GameObject)) == 1,
                "Cancelled instantiation releases its late prefab Lease without disturbing the surviving request.");
            var original = new InvalidOperationException("Injected instantiate failure");
            var failed = new GameObjectHandle(prefab, _ => throw original, default);
            h.Handles.Add(failed);
            Exception caught = null;
            try { await failed; } catch (Exception ex) { caught = ex; }
            Check(failed.State == AssetHandleState.Failed && failed.Error.Message == original.Message &&
                failed.Error.ResourceKey == PrefabPath && ReferenceEquals(failed.Error.Exception, original) &&
                ReferenceEquals(caught, original) && prefab.IsDisposed && h.Refs("a.ab") == 0,
                "Instantiation exceptions keep their await behavior and release the prefab owner before observation.");
            failed.Dispose();
            Check(failed.State == AssetHandleState.Failed && failed.IsDisposed && ReferenceEquals(failed.Error.Exception, original),
                "Disposing a failed GameObject Handle preserves its original error.");

            h.Assets.UnloadUnusedAssets();
            var missing = h.Assets.InstantiateHandle("assets/__session_validation/missing.prefab", null);
            h.Handles.Add(missing);
            await missing;
            Check(missing.State == AssetHandleState.Failed && missing.Error.ResourceKey == "assets/__session_validation/missing.prefab" &&
                ReferenceEquals(missing.Error, Get<AssetHandle<GameObject>>(missing, "_prefabHandle").Error),
                "Prefab failure remains a normal await and forwards the same error without wrapping.");

            var success = h.Assets.InstantiateHandle(PrefabPath, null);
            h.Handles.Add(success);
            await DriveAssetsUntil(() => success.IsDone, "Successful instance protocol");
            var instance = success.Result;
            success.Dispose();
            await DriveAssetsUntil(() => instance == null, "Instance destruction");
            Check(success.State == AssetHandleState.Succeeded && success.IsDisposed && success.Error == null && success.Result == null,
                "Successful GameObject disposal destroys the instance without changing its loading history.");
        }

        private static async UniTask SharedRetention()
        {
            var h = New();
            var first = h.Asset<TextAsset>(TextPath);
            var second = h.Asset<TextAsset>(TextPath);
            async UniTask<TextAsset> ObserveFirst()
            {
                await first;
                return first.Result;
            }
            var waiter1 = ObserveFirst();
            var waiter2 = ObserveFirst();
            await DriveAssetsUntil(() => first.IsDone && second.IsDone, "Shared asset delivery");
            var original = first.Result;
            Check(waiter1.Status.IsCompleted() && waiter2.Status.IsCompleted() &&
                await waiter1 == original && await waiter2 == original && await ObserveFirst() == original,
                "Two pending waits and a later await on the same Handle see the delivered resource.");
            Check(original != null && second.Result == original && h.Locater.Calls["text.ab"] == 1, "Two owners share one native read.");
            first.Dispose();
            first.Dispose();
            h.Assets.UnloadUnusedAssets();
            Check(second.Result == original, "The remaining Handle protects its resource.");
            second.Dispose();
            var cached = h.Asset<TextAsset>(TextPath);
            Check(cached.GetAwaiter().IsCompleted, "A retained asset completes synchronously.");
            await cached;
            await cached;
            Check(cached.Result == original, "Repeated waits on a cache hit preserve the original asset.");
            var scale = Time.timeScale;
            try
            {
                LiteRuntime.Setting.Asset.BundleRetainTime = 0.05f;
                Time.timeScale = 0;
                await ValidationWait.Until(() => Time.deltaTime == 0f, "Scaled frame time reaches zero");
                cached.Dispose();
                Check(h.Has("text.ab"), "The paused retention window starts with the bundle cached.");
                await ValidationWait.DriveUntil(() => !h.Has("text.ab"), "Retention expiry while paused",
                    () => h.Assets.Tick(Time.deltaTime));
            }
            finally { Time.timeScale = scale; }
            Check(original == null, "Expiry destroys the original native object.");
            var fresh = h.Asset<TextAsset>(TextPath);
            await DriveAssetsUntil(() => fresh.IsDone, "Same path reload");
            first.Dispose();
            Check(fresh.Result != null && h.Locater.Calls["text.ab"] == 2, "Reload survives old Handle disposal.");
        }

        private static async UniTask SubmittedAsset()
        {
            var h = New(true);
            using var token = new CancellationTokenSource();
            var cancelled = h.Asset<TextAsset>(TextPath, token.Token);
            var other = h.Asset<TextAsset>(TextPath);
            h.Provider.Tick(0);
            var native = h.Finish("text.ab", true);
            LiteRuntime.Task.Tick(0);
            var waiter1 = ObserveCancellation(cancelled, token.Token);
            var waiter2 = ObserveCancellation(cancelled, token.Token);
            token.Cancel();
            Check(waiter1.Status.IsCompleted() && waiter2.Status.IsCompleted() && await waiter1 && await waiter2 &&
                native != null && cancelled.Result == null, "Both pending waits immediately observe the same cancellation token.");
            await DriveAssetsUntil(() => other.IsDone, "Remaining asset consumer");
            Check(other.Result != null && cancelled.Result == null && await ObserveCancellation(cancelled, token.Token),
                "Late delivery completes the other owner and preserves cancellation on a subsequent await.");
            other.Dispose();
            h.Assets.UnloadUnusedAssets();
            Check(native == null, "The native Bundle is released after the read settles.");

            var pending = h.Asset<TextAsset>(SecondTextPath);
            h.Provider.Tick(0);
            var reloaded = h.Finish("text.ab", true);
            LiteRuntime.Task.Tick(0);
            var close = h.Shutdown();
            Check(pending.State == AssetHandleState.Failed && reloaded != null &&
                close.Status == UniTaskStatus.Pending, "Closing ends delivery while the native read still owns its Bundle.");
            await close;
            Check(reloaded == null && pending.Result == null,
                "The submitted read settles before shutdown unloads its Bundle.");
        }
    }
}

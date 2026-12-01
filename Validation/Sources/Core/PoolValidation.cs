using System;
using System.Linq;
using Cysharp.Threading.Tasks;
using LiteQuark.Runtime;
using UnityEngine;
using static LiteQuark.Editor.BundleFixtures;

namespace LiteQuark.Editor
{
    internal sealed class PoolValidation : BundleValidation
    {
        private sealed class DestroyOnAllocPool : EmptyGameObjectPool
        {
            protected override void OnAlloc(GameObject go)
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        private sealed class FailingPool : EmptyGameObjectPool
        {
            internal readonly InvalidOperationException Failure = new("Pool disposal failed.");

            public override void Dispose()
            {
                base.Dispose();
                throw Failure;
            }
        }

        internal static async UniTask Exercise(ValidationCase result)
        {
            _case = result;
            var h = New();
            var assets = LiteRuntime.Asset;
            var original = Get<AssetManager>(assets, "_manager");
            Set(assets, "_manager", h.Provider);
            var pools = new ObjectPoolSystem();
            await pools.Initialize();
            try
            {
                var warmup = pools.PreloadPoolAsync<ActiveGameObjectPool>(PrefabPath, 2, pools.GetPoolRoot());
                await DriveAssetsUntil(() => warmup.Status.IsCompleted(), "Active pool native warmup");
                Check(await warmup, "Active pool preloads a real Bundle prefab and completes generated instances.");
                var pool = pools.GetActiveGameObjectPool(PrefabPath);
                var lease = await pool.Alloc();
                var go = lease.Value;
                Check(go != null && go.activeSelf && pool.CountActive == 1 && pool.CountInactive == 1,
                    "Async allocation preserves Active pool activation and records the borrow.");
                lease.Dispose();
                lease.Dispose();
                Check(lease.Value == null && !go.activeSelf && pool.CountActive == 0 && pool.CountInactive == 2,
                    "Repeated disposal returns the instance once and preserves Active pool deactivation.");

                var nextLease = await pool.Alloc();
                Check(!ReferenceEquals(lease, nextLease) && ReferenceEquals(go, nextLease.Value),
                    "Reusing an instance issues a new lease.");
                lease.Dispose();
                Check(ReferenceEquals(go, nextLease.Value) && go.activeSelf && pool.CountActive == 1 && pool.CountInactive == 1,
                    "Disposing the old lease leaves the new borrow active.");
                nextLease.Dispose();

                var invalidatingPool = pools.AddPool<DestroyOnAllocPool>("destroy-on-alloc", pools.GetPoolRoot());
                Check(await invalidatingPool.Alloc() == null && invalidatingPool.CountActive == 0 && invalidatingPool.CountInactive == 0,
                    "An instance destroyed during allocation produces no lease or remaining pool entry.");
                var delivery = new UniTaskCompletionSource<GameObjectLease>();
                invalidatingPool.Alloc(value => delivery.TrySetResult(value));
                await DriveAssetsUntil(() => delivery.Task.Status.IsCompleted(), "Destroyed instance callback");
                Check(await delivery.Task == null && invalidatingPool.CountActive == 0 && invalidatingPool.CountInactive == 0,
                    "Callback allocation reports a destroyed instance as null and restores the borrow count.");
                pools.RemovePool(invalidatingPool);

                var key = "assets/__session_validation/c.prefab";
                var oldPool = pools.GetActiveGameObjectPool(key);
                var pending = oldPool.Alloc();
                ActiveGameObjectPool replacement = null;
                oldPool.Alloc(_ => replacement = pools.GetActiveGameObjectPool(key));
                pools.RemovePool(oldPool);
                await CheckPoolCancelled(pending);
                Check(replacement != null && !ReferenceEquals(oldPool, replacement) && ReferenceEquals(replacement, pools.GetActiveGameObjectPool(key)),
                    "Cancelling the old pool preserves its same-key replacement.");
                pools.RemovePool(oldPool);
                var ready = replacement.WaitReadyAsync();
                await DriveAssetsUntil(() => ready.Status.IsCompleted(), "Replacement template delivery");
                Check(await ready, "Only the replacement receives the template.");
                var borrower = new GameObject("External pool owner");
                try
                {
                    var borrowed = await replacement.Alloc(borrower.transform);
                    var instance = borrowed.Value;
                    var root = pools.GetPoolRoot();
                    var failing = pools.AddPool<FailingPool>("failing", root);
                    var sibling = pools.GetEmptyGameObjectPool("sibling");
                    Exception failure = null;
                    try { await pools.DisposeAsync(); }
                    catch (InvalidOperationException ex) { failure = ex; }
                    Check(ReferenceEquals(failure, failing.Failure) && !sibling.IsReady,
                        "A pool disposal error reaches the caller after the remaining pool is released.");
                    await UniTask.NextFrame(PlayerLoopTiming.LastPostLateUpdate);
                    Check(root == null && go == null && instance != null && instance.transform.parent == borrower.transform,
                        "Shutdown destroys the pool root and idle objects while an externally parented instance stays with its borrower.");

                    borrowed.Dispose();
                    borrowed.Dispose();
                    Check(borrowed.Value == null && replacement.CountActive == 0 && replacement.CountInactive == 0,
                        "A late lease release leaves the closed pool empty and its borrow count at zero.");
                    await UniTask.NextFrame(PlayerLoopTiming.LastPostLateUpdate);
                    Check(instance == null, "Releasing a lease after shutdown destroys the externally parented instance.");
                }
                finally { UnityEngine.Object.DestroyImmediate(borrower); }
                await h.Shutdown();
                Check(!h.Has("a.ab") && !h.Has("b.ab") && !h.Has("c.ab"), "Pool templates and dependencies are released.");
            }
            finally
            {
                if (pools.GetPoolRoot() != null) await pools.DisposeAsync();
                Set(assets, "_manager", original);
                await Cleanup();
                _case = null;
            }
        }

        private static async UniTask CheckPoolCancelled<T>(UniTask<T> request)
        {
            var cancelled = false;
            try { await request; }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "An asynchronous pool request preserves cancellation instead of returning ordinary failure.");
        }
    }
}

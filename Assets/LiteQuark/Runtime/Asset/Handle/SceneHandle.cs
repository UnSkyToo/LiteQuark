using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine.SceneManagement;

namespace LiteQuark.Runtime
{
    /// <summary>
    /// Handle for a scene load. Disposing a loaded handle releases the scene without waiting for unload to finish.
    /// </summary>
    public class SceneHandle : IAssetHandle<Scene?>
    {
        private UniTaskCompletionSource<Scene?> _tcs;
        private CancellationTokenRegistration _ctr;
        private AssetLoadProgress _progress;
        private IAssetLease<Scene?> _lease;
        private bool _isDisposed;

        public AssetHandleState State { get; private set; }
        public AssetError Error { get; private set; }
        public bool IsDone => State != AssetHandleState.Pending;
        public bool IsDisposed => _isDisposed;
        public float Progress => _progress.Read();
        public Scene? Result => _lease?.Value;
        internal string SceneKey { get; }

        private UniTaskCompletionSource<Scene?> CompletionSource => _tcs ??= new UniTaskCompletionSource<Scene?>();
        internal UniTask<Scene?> Task => State is AssetHandleState.Succeeded or AssetHandleState.Failed
            ? UniTask.FromResult(Result)
            : CompletionSource.Task;
        public UniTask.Awaiter GetAwaiter() => Task.AsUniTask().GetAwaiter();

        internal SceneHandle(string sceneKey, Func<float> readProgress, CancellationToken ct)
        {
            SceneKey = sceneKey;
            if (ct.IsCancellationRequested)
            {
                Cancel(ct);
                return;
            }

            if (ct.CanBeCanceled)
            {
                _ctr = ct.Register(() => Cancel(ct));
            }

            _progress = new AssetLoadProgress(readProgress);
        }

        internal void Succeed(IAssetLease<Scene?> lease)
        {
            if (!TrySetTerminalState(AssetHandleState.Succeeded))
            {
                // 请求已取消时，释放迟到的 Lease 以卸载场景。
                lease.Dispose();
                return;
            }

            _lease = lease;
            _tcs?.TrySetResult(lease.Value);
        }

        internal void Fail(AssetError error)
        {
            if (TrySetTerminalState(AssetHandleState.Failed, error))
            {
                _tcs?.TrySetResult(null);
            }
        }

        private bool TrySetTerminalState(AssetHandleState state, AssetError error = null)
        {
            if (IsDone)
            {
                return false;
            }

            State = state;
            _progress.Complete(state);
            Error = error;
            _ctr.Dispose();
            return true;
        }

        private void Cancel(CancellationToken ct = default)
        {
            if (TrySetTerminalState(AssetHandleState.Cancelled))
            {
                // 取消可能早于首次 await，保留原始 token 供后续等待者观察。
                CompletionSource.TrySetCanceled(ct);
            }
        }

        private void ReleaseLease()
        {
            var lease = _lease;
            _lease = null;
            lease?.Dispose();
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }
            _isDisposed = true;

            _ctr.Dispose();

            if (!IsDone)
            {
                Cancel();
                return;
            }

            if (_lease != null)
            {
                ReleaseLease();
            }
        }
    }
}

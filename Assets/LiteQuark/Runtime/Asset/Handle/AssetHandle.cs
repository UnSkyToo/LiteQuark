using System;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace LiteQuark.Runtime
{
    /// <summary>
    /// Handle for a loaded asset reference. Dispose releases the reference acquired by this handle.
    /// </summary>
    public class AssetHandle<T> : IAssetHandle<T> where T : UnityEngine.Object
    {
        private UniTaskCompletionSource<T> _tcs;
        private CancellationTokenRegistration _ctr;
        private AssetLoadProgress _progress;
        private IAssetLease<T> _lease;
        private bool _isDisposed;

        public AssetHandleState State { get; private set; }
        public AssetError Error { get; private set; }
        public bool IsDone => State != AssetHandleState.Pending;
        public bool IsDisposed => _isDisposed;
        public float Progress => _progress.Read();
        public T Result => _lease?.Value;
        internal string AssetKey { get; }

        private UniTaskCompletionSource<T> CompletionSource => _tcs ??= new UniTaskCompletionSource<T>();
        internal UniTask<T> Task => State is AssetHandleState.Succeeded or AssetHandleState.Failed
            ? UniTask.FromResult(Result)
            : CompletionSource.Task;
        public UniTask.Awaiter GetAwaiter() => Task.AsUniTask().GetAwaiter();

        internal AssetHandle(string assetKey, Func<float> readProgress, CancellationToken ct)
        {
            AssetKey = assetKey;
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

        internal void Succeed(IAssetLease<T> lease)
        {
            if (!TrySetTerminalState(AssetHandleState.Succeeded))
            {
                // 请求已取消时，归还共享加载随后交付的引用。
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

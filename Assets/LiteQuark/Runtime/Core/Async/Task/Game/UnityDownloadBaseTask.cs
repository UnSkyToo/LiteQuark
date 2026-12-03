using System;
using System.Globalization;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace LiteQuark.Runtime
{
    public abstract class UnityDownloadBaseTask : BaseTask
    {
        public override string DebugName => $"Download {Uri}";

        protected readonly Uri Uri;
        private readonly int _timeout;
        private readonly float _retryInterval;
        private readonly bool _forceNoCache;
        private UnityWebRequest _request;
        private int _retryCount;
        private CancellationTokenSource _retryCancellation;

        protected UnityDownloadBaseTask(string uri, RetryParam retry, bool forceNoCache)
            : base()
        {
            Uri = new Uri(uri);
            _timeout = Mathf.Max(retry.Timeout, 0);
            _retryCount = Math.Max(retry.MaxRetries, 0);
            _retryInterval = Mathf.Max(retry.RetryInterval, 0.01f);
            _forceNoCache = forceNoCache;
        }

        protected override void OnTerminated()
        {
            try
            {
                _retryCancellation?.Cancel();
                if (State == TaskState.Failed)
                {
                    OnFailed();
                }
            }
            finally
            {
                using (var request = _request)
                {
                    _request = null;
                    request?.Abort();
                }
            }
        }

        private async UniTaskVoid RetryAsync()
        {
            using var cancellation = new CancellationTokenSource();
            _retryCancellation = cancellation;
            try
            {
                await UniTask.Delay(TimeSpan.FromSeconds(_retryInterval), DelayType.Realtime,
                    cancellationToken: cancellation.Token);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Fail(ex);
                return;
            }
            finally
            {
                _retryCancellation = null;
            }

            // PlayerLoop still runs after a framework error has stopped Runtime ticks.
            if (LiteRuntime.Instance.State == LiteRuntime.RuntimeState.Error)
            {
                Cancel();
                return;
            }

            StartDownload();
        }

        protected override void OnTick(float deltaTime)
        {
            var request = _request;
            if (request == null)
            {
                Progress = 0f;
                return;
            }

            var progress = request.downloadProgress;
            // AssetBundle downloads can report zero progress while bytes have already arrived.
            if (progress <= 0f && request.downloadedBytes > 0 &&
                ulong.TryParse(request.GetResponseHeader("Content-Length"), NumberStyles.None, CultureInfo.InvariantCulture, out var totalBytes) &&
                totalBytes > 0)
            {
                progress = (float)((double)request.downloadedBytes / totalBytes);
            }
            Progress = Mathf.Clamp01(progress);
        }

        protected override void OnExecute()
        {
            if (PathUtils.IsHttpUri(Uri.OriginalString) && Application.internetReachability == NetworkReachability.NotReachable)
            {
                Fail(new InvalidOperationException($"Network is not reachable: {Uri}"));
                return;
            }

            StartDownload();
        }

        private void StartDownload()
        {
            if (IsDone)
            {
                return;
            }

            try
            {
                _request = CreateRequest();

                if (_forceNoCache)
                {
                    _request.SetRequestHeader("Cache-Control", "no-cache");
                    _request.SetRequestHeader("Pragma", "no-cache");
                }

                if (_timeout > 0)
                {
                    _request.timeout = _timeout;
                }

                var asyncOperation = _request.SendWebRequest();
                asyncOperation.completed += OnRequestCompleted;

                LLog.Info("GET : {0}", Uri);
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        protected virtual UnityWebRequest CreateRequest()
        {
            return UnityWebRequest.Get(Uri);
        }

        private void OnRequestCompleted(AsyncOperation op)
        {
            op.completed -= OnRequestCompleted;

            if (IsDone || _request == null)
            {
                return;
            }

            // 完成回调持有请求直到结果读取结束。等待者可同步恢复并释放任务。
            var request = _request;
            _request = null;
            try
            {
                using (request)
                {
                    var downloadHandler = request.downloadHandler;
                    if (request.result == UnityWebRequest.Result.Success && (downloadHandler?.isDone ?? false))
                    {
                        OnSuccess(request);
                        return;
                    }
                    var error = request.error;
                    var message = $"{GetType().Name} failed: {Uri}, {request.result}, HTTP {request.responseCode}, {error}";
                    LLog.Error(message);
                    if (_retryCount > 0 && RetryParam.IsCanRetryError(error ?? string.Empty))
                    {
                        _retryCount--;
                        RetryAsync().Forget();
                        return;
                    }
                    Fail(new InvalidOperationException(message));
                }
            }
            catch (Exception ex)
            {
                if (IsDone)
                {
                    LLog.Exception(ex);
                }
                else
                {
                    Fail(ex);
                }
            }
        }

        protected virtual void OnFailed()
        {
        }

        protected virtual void OnSuccess(UnityWebRequest request)
        {
        }

        public void AddRequestHeader(string name, string value)
        {
            _request?.SetRequestHeader(name, value);
        }
    }
}

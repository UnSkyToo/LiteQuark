using System;
using System.Diagnostics;

namespace LiteQuark.Runtime
{
    internal enum AssetLoadEventType
    {
        Session,
        Bundle,
        Asset,
        Scene,
        SystemClosed
    }

#if UNITY_EDITOR
    internal enum AssetLoadEventSource
    {
        Unknown,
        Local,
        Remote,
        Cached
    }

    internal enum AssetLoadEventTiming
    {
        Begin,
        // 请求前声明 Owner 与 Target 的加载关联，涵盖首次加载、共享在途操作和缓存命中。
        Link,
        End
    }

    /// <summary>Owner 是本次调用方，Target 是请求或执行操作的 Cache。仅用于编辑器同步观测。</summary>
    internal readonly struct AssetLoadEventArgs
    {
        public AssetLoadEventTiming Timing { get; }
        public AssetLoadEventType TargetType { get; }
        public object Owner { get; }
        public object Target { get; }
        public string AssetPath { get; }
        public Type AssetType { get; }
        public string BundlePath { get; }
        public string[] Dependencies { get; }
        public bool IsSuccess { get; }
        public long FileSize { get; }
        public bool IsCached { get; }
        public string ErrorMessage { get; }

        public AssetLoadEventArgs(AssetLoadEventTiming timing, AssetLoadEventType targetType, object target,
            object owner = null, string assetPath = "", Type assetType = null, string bundlePath = "",
            string[] dependencies = null, bool isCached = false, bool isSuccess = true, long fileSize = 0, string errorMessage = "")
        {
            Timing = timing;
            TargetType = targetType;
            Target = target;
            Owner = owner;
            AssetPath = assetPath;
            AssetType = assetType;
            BundlePath = bundlePath;
            Dependencies = dependencies ?? Array.Empty<string>();
            IsCached = isCached;
            IsSuccess = isSuccess;
            FileSize = fileSize;
            ErrorMessage = errorMessage;
        }
    }
#endif

    /// <summary>只转发加载行为。订阅者不得在回调里修改资源生命周期。</summary>
    internal static class AssetLoadEventDispatcher
    {
#if UNITY_EDITOR
        public static event Action<AssetLoadEventArgs> OnLoadEvent;

        private static void Dispatch(AssetLoadEventArgs args)
        {
            try
            {
                OnLoadEvent?.Invoke(args);
            }
            catch (Exception ex)
            {
                LLog.Exception(ex);
            }
        }

        internal static void DispatchBegin(AssetLoadEventType type, object target, string assetPath = "", Type assetType = null,
            string bundlePath = "", string[] dependencies = null, bool isCached = false)
        {
            Dispatch(new AssetLoadEventArgs(AssetLoadEventTiming.Begin, type, target,
                assetPath: assetPath, assetType: assetType, bundlePath: bundlePath, dependencies: dependencies, isCached: isCached));
        }

        internal static void DispatchLink(AssetLoadEventType type, object owner, object target)
        {
            Dispatch(new AssetLoadEventArgs(AssetLoadEventTiming.Link, type, target, owner));
        }

        internal static void DispatchEnd(AssetLoadEventType type, object target, bool isSuccess, long fileSize = 0, string errorMessage = "")
        {
            Dispatch(new AssetLoadEventArgs(AssetLoadEventTiming.End, type, target,
                isSuccess: isSuccess, fileSize: fileSize, errorMessage: errorMessage));
        }
#else
        [Conditional("UNITY_EDITOR")]
        internal static void DispatchBegin(AssetLoadEventType type, object target, string assetPath = "", Type assetType = null,
            string bundlePath = "", string[] dependencies = null, bool isCached = false) { }

        [Conditional("UNITY_EDITOR")]
        internal static void DispatchLink(AssetLoadEventType type, object owner, object target) { }

        [Conditional("UNITY_EDITOR")]
        internal static void DispatchEnd(AssetLoadEventType type, object target, bool isSuccess, long fileSize = 0, string errorMessage = "") { }
#endif
    }
}

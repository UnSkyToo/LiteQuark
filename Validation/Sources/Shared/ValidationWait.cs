using System;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace LiteQuark.Editor
{
    internal static class ValidationWait
    {
        internal static UniTask Until(Func<bool> ready, string operation, float seconds = 12f)
            => Wait(ready, operation, seconds, null);

        internal static UniTask DriveUntil(Func<bool> ready, string operation, Action advance, float seconds = 12f)
            => Wait(ready, operation, seconds, advance);

        private static async UniTask Wait(Func<bool> ready, string operation, float seconds, Action advance)
        {
            var deadline = Time.realtimeSinceStartup + seconds;
            while (!ready())
            {
                if (Time.realtimeSinceStartup >= deadline) throw new TimeoutException(operation);
                await UniTask.NextFrame(PlayerLoopTiming.LastPostLateUpdate);
                if (!ready()) advance?.Invoke();
            }
        }
    }
}

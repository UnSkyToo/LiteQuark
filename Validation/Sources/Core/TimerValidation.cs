using Cysharp.Threading.Tasks;
using LiteQuark.Runtime;

namespace LiteQuark.Editor
{
    internal static class TimerValidation
    {
        internal static async UniTask Exercise(ValidationCase result)
        {
            var timers = new TimerSystem();
            await timers.Initialize();
            try
            {
                var ticks = 0;
                var completions = 0;
                ITimer timer = timers.AddTimer(1f, () => ticks++, () => completions++, totalTime: 1f);
                result.Check(ReferenceEquals(timers.FindTimer(timer.ID), timer), "Creation returns the registered timer.");

                timer.Pause();
                timers.Tick(1f);
                result.Check(timer.IsPaused && !timer.IsDone && ticks == 0, "The returned timer can pause its own updates.");
                timer.Resume();
                timers.Tick(1f);
                timer.Cancel();
                result.Check(timer.IsDone && ticks == 1 && completions == 1 && timers.FindTimer(timer.ID) == null,
                    "Resuming allows natural completion and late cancellation leaves it intact.");

                ITimer cancelled = null;
                timers.NextFrame(() =>
                {
                    cancelled = timers.AddTimer(1f, () => ticks++, () => completions++, totalTime: 1f);
                    cancelled.Cancel();
                    cancelled.Cancel();
                });
                timers.Tick(0f);
                result.Check(cancelled is { IsDone: true }, "A timer created during a callback can be cancelled immediately by reference.");
                timers.Tick(1f);
                result.Check(ticks == 1 && completions == 1 && timers.FindTimer(cancelled.ID) == null,
                    "The cancelled timer sends no callbacks and is removed by the next tick.");

                var catchUpTicks = 0;
                ITimer catchUp = null;
                catchUp = timers.AddTimer(1f, () => { catchUpTicks++; catchUp.Pause(); }, repeatCount: 3);
                timers.Tick(3f);
                result.Check(catchUp.IsPaused && catchUpTicks == 1, "Pausing in a callback stops catch-up within the same tick.");

                var error = new System.InvalidOperationException("Timer callback failed");
                var attempts = 0;
                var failed = timers.NextFrame(() => { attempts++; throw error; });
                var following = timers.NextFrame(() => ticks++);
                System.Exception observed = null;
                try { timers.Tick(0f); }
                catch (System.InvalidOperationException ex) { observed = ex; }
                result.Check(ReferenceEquals(observed, error) && failed.IsDone, "The callback error propagates and cancels its timer.");
                timers.Tick(0f);
                result.Check(attempts == 1 && timers.FindTimer(failed.ID) == null && following.IsDone && ticks == 2,
                    "The next tick retires the failed timer and runs the following callback.");
            }
            finally
            {
                await timers.DisposeAsync();
            }
        }
    }
}

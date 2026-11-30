namespace LiteQuark.Runtime
{
    public interface ITimer
    {
        ulong ID { get; }
        bool IsDone { get; }
        bool IsPaused { get; }
        bool IsUnscaled { get; }

        void Pause();
        void Resume();
        void Cancel();
    }
}

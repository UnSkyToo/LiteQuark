using System.Collections.Generic;

namespace LiteQuark.Runtime
{
    public class Fsm : IFsm
    {
        protected readonly Dictionary<int, IFsmState> StateMap = new();
        protected IFsmState CurrentState = null;

        public Fsm()
        {
        }

        public void Dispose()
        {
            CurrentState?.Leave();

            foreach (var chunk in StateMap)
            {
                chunk.Value.Dispose();
            }
            StateMap.Clear();
        }

        public void Tick(float deltaTime)
        {
            CurrentState?.Tick(deltaTime);
        }

        public void AddState(int id, IFsmState state)
        {
            if (!StateMap.ContainsKey(id))
            {
                state.Fsm = this;
                StateMap.Add(id, state);
            }
        }

        public IFsmState GetState(int id)
        {
            return StateMap.GetValueOrDefault(id);
        }

        public void ChangeToNullState()
        {
            if (CurrentState != null)
            {
                CurrentState.Leave();
                CurrentState = null;
            }
        }

        public bool ChangeToState(int id, params object[] args)
        {
            if (!StateMap.TryGetValue(id, out var next))
            {
                return false;
            }

            if (CurrentState != null)
            {
                if (!CurrentState.CanChangeTo(id))
                {
                    return false;
                }

                CurrentState.Leave();
            }

            CurrentState = next;
            CurrentState.Enter(args);
            return true;
        }

        public bool IsState(int id)
        {
            if (CurrentState == null)
            {
                return false;
            }

            return CurrentState.ID == id;
        }

        public IFsmState GetCurrentState()
        {
            return CurrentState;
        }
    }
}

# TimerSystem 定时器

通过 `LiteRuntime.Timer` 创建定时器，返回的 `ITimer` 用于查询状态、暂停、恢复和取消。框架统一推进计时，默认使用缩放后的时间。

## 常用操作

以下片段在框架初始化后执行：

```csharp
ITimer timer = LiteRuntime.Timer.AddTimer(
    interval: 1f,
    onTick: () => LLog.Info("Tick"),
    repeatCount: TimerSystem.RepeatCountForever,
    delayTime: 0.5f);

timer.Pause();
timer.Resume();
// 拥有者退出或不再需要定时器时：
timer.Cancel();
```

在 Unity 主线程通过返回的 `ITimer` 控制定时器。需要按 ID 查找时，可读取 `timer.ID`。

| API | 行为 |
| --- | --- |
| `AddTimer(interval, onTick, repeatCount = 1, delayTime = 0f)` | 按秒触发；`-1` 为无限重复 |
| `AddTimer(interval, onTick, totalTime)` | 由 `Round(totalTime / interval)` 计算次数 |
| `AddTimer(interval, onTick, onComplete, totalTime)` | 有限次数自然完成后执行完成回调 |
| `AddUnscaledTimer(...)` | 使用未缩放时间，提供次数或总时长加完成回调的重载 |
| `AddTimerWithFrame(frameCount, onTick, repeatCount = 1, delayTime = 0f)` | 根据目标帧率换算时间间隔 |
| `NextFrame(onTick)` | 创建零间隔、执行一次的定时器 |
| `FindTimer(id)` | 返回 `ITimer` 或 null；可 Pause / Resume / Cancel |
| `StopTimer(id)` / `CancelAll()` | 取消单个 / 全部定时器 |

## 时间与完成语义

- `delayTime` 是首次计时间隔前的额外等待，不替代 `interval`。
- 第三个实参为整数时选择次数重载；总时长使用浮点值或命名参数 `totalTime:`，避免混淆。
- `AddTimerWithFrame` 使用创建 TimerSystem 时的 `max(0.01, 1 / TargetFrameRate)` 换算秒数，不是实际渲染帧计数。需要按 Tick 数等待时可使用 Action 的 `WaitFrame`。
- `NextFrame` 在该定时器下一次获得 Tick 时执行；同帧是否发生取决于调用相对框架更新的位置，不是 Unity 帧边界保证。
- 单个定时器每次 Tick 最多补发 10 次回调，达到上限后丢弃剩余累积时间。回调内 `Pause()` 会立即停止本轮补发。
- 定时器回调抛出异常时，TimerSystem 取消该定时器并重新抛出原异常。默认由 LiteLauncher 驱动时，Runtime 随即进入 Error，所有框架定时器停止更新。
- `Cancel()` 立即标记定时器结束，系统在遍历时移除它。对已结束的定时器重复调用安全。`StopTimer` 和 `Cancel()` 只停止计时，`onComplete` 留给自然完成。
- Unscaled 模式不受时间缩放影响，但框架整体暂停时仍不会更新。

完整重载见 [TimerSystem.cs](TimerSystem.cs)，时间推进实现见 [BaseTimer.cs](BaseTimer.cs)。

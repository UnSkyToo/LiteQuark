# Changelog

## **[Unreleased]**

计划版本：`0.5.0`。从 `0.4.3` 升级：最低 Unity 版本为 **2022.3.62f3**。

- **包分发**：声明 uGUI、Android 日志控制台使用的 JNI 模块及资源加载所需的 Unity 模块，包内附 [MIT 许可证](LICENSE.md)及[第三方许可声明](Third%20Party%20Notices.md)。直接复制源码时，目标项目需启用 [package.json](package.json) 中的依赖。
- **Launcher**：升级前备份场景和 Prefab，旧配置须手工转填到 **Release** 默认值和 **Development** 覆盖。将旧 `ILogic` 合并为 `IGameEntry`，把扩展系统及其参数填入 **System List**，恢复 UI 相机等场景引用。见 [Launcher 指南](README.md#release-默认值与-development-覆盖)。
- **资源构建**：将旧 Resource 资源纳入 Bundle，从源资源重建 Bundle 和版本清单并配套部署；旧相对路径清单不能通过读入再导出迁移。旧 `AssetMode`／`BundleLocater` 改用 `BundleMode`：Editor 模式改用 `Simulate=0`，旧 `BuiltIn=0` 和 `Remote=1` 分别迁为 `1` 和 `2`。发布资源前关闭 `DryRunBuild`。增量构建成功后，`Res` 目录只包含本次版本清单及其引用的 Bundle。
- **Bundle 依赖**：发布清单的 `BundleInfo.DependencyList` 只记录 Unity 构建后的直接依赖。框架仍递归加载；自行读取清单的工具如需全部依赖，请在 `VersionPackInfo.Initialize()` 后通过 `GetBundleInfoFromBundlePath()` 逐层查询并去重。Simulate 的依赖列表为空，Bundle Viewer 只展示分包和资源。请用 BuiltIn 或 Remote 检查真实依赖，依赖环在发布时检查。
- **收集过滤**：需要忽略的目录请以 `#` 开头或以 `~` 结尾。名称中间的 `#` 和 `~` 不再排除资源。移除 `LiteConst.InvalidFileNameChars`，收集器不再因目录名含 `&` 或 `?` 而跳过目录。重新构建前请检查收集结果。
- **加载 Profiler**：同路径并发请求各自生成 Session，共享的操作沿用同一个 Record ID。CSV 移除单一的 `SessionId` 列，需要会话归属时请读取 Sessions JSON，按 `recordId` 关联。用 `mainBundleRecordId` 和 `dependencyRecordIds` 在各会话的记录范围内还原依赖。全局文件大小只统计成功的非缓存 Bundle 操作。Sessions JSON 增加 `state`，`Pending` 和 `Interrupted` 的 `isSuccess` 为 `null`，读取工具应按 `state` 区分进行中、中断和失败。
- **App 构建**：构建 Android 或 iOS Player 前，在 Build Settings 切到目标平台并等待编译完成。CI 中将 Unity 的 `-buildTarget` 和 Builder 的 `-target` 设为同一平台，例如 `-buildTarget Android -target Android -enableApp true`。平台不匹配、Player 构建失败或取消时，CLI 返回退出码 `1`。已有发布资源时，单独打 App 需保留匹配的 `BundleCache`。若缺少根清单或同级目录下仍有 `BundleCache.pending`，请重新构建资源。
- **构建回调**：`IBuildCallback` 创建、`PreProjectBuild` 或 `PreStepBuild` 抛出异常会中止构建，CLI 返回 `1`。允许失败的准备工作请在回调内部处理异常。修改资源构建选项的回调请移到 `BuilderConfigureStep` 执行前，分包和命名配置最晚在 `ResCollectInfoStep` 的前置回调中修改。见[构建回调说明](README.md#资源与构建)。
- **资源加载**：统一使用 Handle，`await handle` 后读取 `Result`，用完后 `Dispose()`。业务场景固定 Additive，换关时释放旧 `SceneHandle`，保留启动场景。见 [Asset 指南](Runtime/Asset/README.md)。
- **生命周期**：场景中的 `LiteLauncher` 自动启动框架，自定义集成需移除对 `Startup(launcher)` 和 `Shutdown()` 的手动调用。业务重开使用 `LiteRuntime.Instance.Restart()`，仅在框架运行中受理。自定义系统实现 `UniTask<bool> Initialize(CancellationToken ct = default)` 和 `UniTask DisposeAsync()`。初始化失败也会触发清理，`DisposeAsync()` 需能释放部分初始化时已取得的资源。退出可能中断异步清理，必要数据应提前保存。
- **帧更新与日志**：新增 `ILateTick`。首个传播到 `LiteLauncher` 的帧更新异常会停止框架的 `Tick` 和 `LateTick`，并保留原始异常堆栈。重新进入 Play 模式或重开应用可恢复运行。旧命名 Logger 和自定义日志后端改用 `LLog`。
- **任务调度**：支持分组并发和优先级，提交使用 `BaseTask`。将 `await task.Task` 改为 `await task.WaitForCompletionAsync()`，等待后读取 `State`、`Result` 或 `Error`。协程在提交任务后用 `yield return task.WaitForCompletionAsync().ToCoroutine()` 等待终态。WebGet 成功结果为 `byte[]`。见 [Task 指南](Runtime/Core/Async/Task/README.md)。
- **定时器**：`AddTimer`、`AddUnscaledTimer`、`AddTimerWithFrame` 和 `NextFrame` 返回 `ITimer`。单个定时器的 `Tick` 已收为内部方法。原先自行构造并推进 `NormalTimer` 的代码改用 `LiteRuntime.Timer` 创建定时器，移除手动 `Tick` 调用。保存返回的对象以调用 `Cancel()`，按 ID 操作可读取 `timer.ID`。见 [Timer 指南](Runtime/Core/Async/Timer/README.md)。
- **动作**：`AddAction` / `AddBuilder` 返回 `IAction`，将保存的 ID 改为动作引用并调用 `Cancel()`，按 ID 操作可继续使用 `action.ID`。`SetFinalCallback` 已移除。单次序列的自然结束逻辑放在末尾的 `Callback`。有限循环如果需要在所有轮次完成后只回调一次，把循环动作放进外层单次序列，并在外层末尾添加 `Callback`。取消时的清理由拥有者执行。自定义动作通过继承 `BaseAction` 参与提交与组合，跨程序集的驱动覆写使用 `protected override`。见 [Action 指南](Runtime/Core/Async/Action/README.md)。
- **对象池**：GameObject 池的 `Alloc` 及其回调交付 `GameObjectLease`。保存 Lease，通过 `Value` 使用实例，以 `Dispose()` 归还，自定义池在 `OnAlloc(GameObject)` 中配置已取得的实例。预生成使用 `GenerateAsync(count)`，`WaitReadyAsync` 和 `PreloadPoolAsync` 返回 `UniTask<bool>`。见 [ObjectPool 指南](Runtime/Core/ObjectPool/README.md)。
- **事件**：整数 Tag 注册改为 `CreateSubscriptionScope()` 创建 `EventSubscriptionScope`。通过作用域 `Register` / `UnRegister` 管理监听，使用 `Dispose()` 代替 `UnRegisterAll(tag)`。默认注册入口继续可用。见 [Event 指南](Runtime/Core/Event/README.md)。
- **路径工具**：资源路径转换改用 `AssetPath.ToProjectPath`／`ToRootRelativePath`；URI 拼接使用 `ConcatUri`，普通文件和目录操作使用 `System.IO`。见[路径与文件操作](README.md#通用路径与文件操作)。
- **编辑器命名**：将 `ProduceName`、`IncrementBuildModel`、`GotoBeginingContent` 的调用分别改为 `ProductName`、`IncrementalBuild`、`GoToBeginningContent`。

## **[0.4.3] - 2026-03-04**
- 修复：Uri大小写导致的版本文件无法获取

## **[0.4.2] - 2026-02-28**
- 新增：Action 增加 UnscaledTime 支持
- 新增：Debugger 面板补全 Timer 和 Event 调试信息，Task 显示并发占用情况
- 新增：ResCollectorSetting 增加清理无效目录的功能
- 优化：统一 AssetPath 的处理
- 优化：报错后不再立即暂停框架，改为连续异常熔断机制；EnterErrorState 支持传入 FrameworkErrorCode
- 修复：Release 下所有日志都关闭的 BUG，保留 Error 和 Fatal 级别

## **[0.4.1] - 2026-02-26**
- 新增：Timer 支持 Unscaled 模式，不受 TimeScale 影响
- 新增：TimerSystem 增加 CancelAll 接口
- 新增：LiteUtils.SafeInvoke 增加多参数重载，统一全框架回调异常保护
- 优化：重构 Timer 模块，支持单帧多次触发（MaxTicksPerFrame 上限），修复延迟溢出时间丢失
- 优化：Timer 的 totalTime 计算改用 Round 替代截断，提高精度
- 优化：提取 BaseCoroutineTask 基类，消除 CoroutineTask/AsyncOperationTask/AsyncResultTask 重复代码
- 优化：SafeList/SafeDictionary 迭代结束立即 Flush 延迟操作；Clear 先清空队列再入队
- 优化：SafeList 的 GetEnumerator 增加迭代保护；Sort 在迭代中抛出异常
- 优化：启动流程贯穿 CancellationToken，Shutdown 可安全取消进行中的初始化
- 优化：Shutdown 增加 Idle 状态守卫，防止重复关闭
- 优化：移除多余的 CallbackFuncAction 和 4 参数 Callback/DelayCallback 变体
- 优化：Utils 模块重组，通用方法从 UIUtils 迁移至 UnityUtils；删除 JsonUtils 死代码
- 优化：全框架 callback?.Invoke 统一替换为 SafeInvoke
- 优化：内部类统一 sealed 声明；static lambda 消除闭包分配
- 优化：TaskSystem 接口命名统一（Add 前缀）；Fsm 命名优化（CanChangeTo）
- 优化：统一 IsEnd → IsDone、MarkSafety → MarkAsSafe 等命名
- 修复：System 未受 Setting.TimeScale 影响的 BUG
- 修复：LogAppender 析构函数条件写反，导致未关闭的 Appender 跳过清理
- 修复：场景已加载时 EditorProvider 返回 false，与其他 Provider 结果不一致的 BUG
- 修复：TypeUtils.IsListType/IsDictionaryType 仅按泛型参数数量判断导致误判的 BUG
- 修复：ReflectionUtils.GetPropertyInfo 两个重载默认 BindingFlags 互换的 BUG
- 修复：PositionGameObjectPool 继承 BaseGameObjectPool 导致无模板加载的 BUG
- 修复：LogErrorHandler 方法体为空，日志系统自身错误被静默吞掉
- 修复：LoggingEvent Info 级别不必要的 StackTrace 开销
- 修复：Task 移除 Abort 概念，统一为 Cancel

## **[0.4.0] - 2026-02-25**
- 新增：AudioSystem 增加暂停和恢复接口
- 新增：ActionSystem增加DelayCallback
- 新增：增加 RetryParam，提供重试间隔的参数
- 新增：AssetSystem增加HasAsset接口
- 新增：AssetSystem UniTask Load接口提供Cancel机制
- 新增：AssetSystem 增加Handle模式接口
- 优化：简化 AssetCacheStage 状态，移除 Unloading 瞬态
- 优化：废弃 ListEx，统一使用 SafeList
- 优化：无网络情况下的请求直接失败，避免等待超时
- 优化：更安全的框架启动流程，捕获异步异常
- 优化：InstantiateAsync 不再重复注册 prefab 到 IDToPathMap
- 修复：Bundle 加载失败后状态未重置，导致无法再次加载的 BUG
- 修复：多播委托异常导致后续 Bundle 回调丢失的 BUG
- 修复：回调中重新加载资源导致的迭代器修改异常
- 修复：加载失败时 Bundle 引用计数异常增加的 BUG
- 修复：依赖 Bundle 加载成功但主 Bundle 失败时，引用悬空的 BUG
- 修复：依赖信息缺失时 Bundle 加载卡死的 BUG
- 修复：未加载的 Bundle 执行 Unload 破坏依赖引用计数的 BUG
- 修复：Asset 加载失败后 AssetInfoCache 不过期导致的内存泄漏
- 修复：依赖加载失败时主 Bundle 的 AssetBundle 对象未释放的内存泄漏
- 修复：DecRef 在非法状态下仍执行导致引用计数下溢的 BUG
- 修复：Dispose 时未触发 pending 回调导致 UniTask 无法 resolve 的 BUG
- 修复：场景未加载时卸载导致引用计数错误的 BUG
- 修复：事件响应中抛出异常导致后续事件中断的 BUG
- 修复：事件回调中反注册导致集合修改异常的 BUG
- 修复：DownloadTask 重试未释放 Request 的 BUG
- 修复：取消任务时未取消下载重试计时器的 BUG
- 修复：ObjectPool 模板加载回调的多播问题
- 修复：ParallelAction/SequenceAction 中错误的提前 Dispose 行为
- 修复：SafeList 和 SafeDictionary 在 Foreach 中 Clear 导致的迭代器异常
- 修复：Attribute 顺序错误导致 Condition 属性未生效的 BUG
- 修复：TaskSystem 异常路径下 RunningTaskCount 不一致的 BUG

## **[0.3.0] - 2026-02-09**
- 新增：NetworkSystem 网络模块
- 新增：DataSystem 数据持久化模块
- 新增：Load Profiler模块，资源加载分析器
- 新增：ObjectPool增加UniTask接口版本
- 优化：Setting配置方式，支持自定义System配置Setting
- 优化：重构EntryData，System和Logic共享，也支持自定义的数据展示
- 优化：打包脚本部分设置前置，放置没有勾选App阶段跳过了必要设置
- 优化：Task增加更详细的任务名称和打印
- 修复：编辑器模式重启切后台报错
- 修复：资源加载中重启框架报错
- 修复：Bundle Viewer大小计算异常

## **[0.2.6] - 2025-12-31**
- 修复：引擎未初始化时抛出FrameworkError，逻辑层收不到

## **[0.2.5] - 2025-12-31**
- 新增：System初始化失败的引擎事件
- 修复：VersionPack加载失败没有对外抛出事件的BUG

## **[0.2.4] - 2025-12-31**
- 新增：AssetViewer增加解密版本文件功能
- 新增：资源版本比较工具
- 新增：命令行打包增加新参数copyToStreaming
- 新增：引擎报错事件FrameworkErrorEvent，方面业务层处理如网络请求失败的业务逻辑
- 优化：TaskSystem权限优化，避免过多不必要的函数暴露

## **[0.2.3] - 2025-12-01**
- 新增：网络相关逻辑与远程 Bundle 下载的重试机制
- 修复：AssetSystem 在 Remote 模式下依赖加载顺序错误的问题

## **[0.2.2] - 2025-11-20**
- 修复：重构导致的 Scene 加载失败问题

## **[0.2.1] - 2025-11-20**
- 新增：AssetSystem 增加 Resource 模式
- 优化：统一平台字符串（如 WebGL 与 WebGLPlayer）
- 优化：Remote 模式下使用主版本号
- 修复：版本号不足三位导致的错误

## **[0.2.0] - 2025-10-09**
- 新增：AssetSystem 增加新的打包模式与编译选项；统一加载方式
- 新增：引入 UniTask
- 重构：VersionPackInfo 支持加密并优化加载逻辑
- 修复：若干稳定性问题

## **[0.1.0-preview] - 2025-02-25**
- 重构：Task 模块
- 新增：Asset 模块支持远程资源，可将所有 Bundle 放置于远端
- 新增：编辑器扩展模块，可直接绘制对象，支持大部分类型
- 新增：Codec 模块，可序列化复杂类型
- 优化：Logic Type 记录方式更加稳健
- 优化：多项 UI 显示细节
- 修复：TypeUtils 数组动态创建的特定问题
- 修复：showunitylogo 构建选项被错误关闭的问题

## **[0.0.20-preview] - 2024-09-20**
- 新增：Project Builder 增加 SplitApplicationBinary 命令行参数支持
- 修复：命令行 Bool 参数解析错误

## **[0.0.19-preview] - 2024-09-10**
- 新增：Project Builder 增加 AAB 的 Split Binary 支持
- 新增：宏管理接口
- 优化：Project Builder 关联 CleanModel 与 DebugBuild 选项
- 修复：输出包命名错误

## **[0.0.18-preview] - 2024-08-29**
- 新增：Project Builder 增加 Callback（继承 IBuildCallback）
- 优化：构建完成弹窗逻辑，仅在成功时显示
- 优化：以 SynchronizationContext 替代 TaskSystem 中的主线程执行逻辑
- 修复：ListEx/DictionaryEx 在同一帧 Foreach→Add→Clear 的数据丢失问题

## **[0.0.17-preview] - 2024-08-26**
- 新增：Project Builder 增加 CreateSymbols 选项
- 新增：TaskSystem 增加 AsyncOperation 与 AsyncResult 类型的 Task
- 新增：ObjectSystem 封装 UnityEngine.Pool.CollectionPool 的部分功能

## **[0.0.16-preview] - 2024-07-31**
- 新增：TaskSystem 增加 PipelineTask
- 新增：AudioSystem 增加延迟播放参数
- 优化：Timer.NextFrame 默认使用 0 延迟
- 新增：ObjectPoolSystem 增加异步实例化接口

## **[0.0.15-preview] - 2024-07-25**
- 优化：构建输出名称自动将空格替换为下划线
- 修复：Windows 平台构建脚本错误
- 修复：命令行参数与 Unity 冲突的问题

## **[0.0.14-preview] - 2024-07-19**
- 修复：Debug 构建参数未生效的问题

## **[0.0.13-preview] - 2024-07-19**
- 新增：AAB 构建支持
- 优化：Timer 风格与其他系统统一（使用 ID）
- 修复：Action 循环中无法停止其他新增 Action 的问题

## **[0.0.12-preview] - 2024-07-17**
- 新增：构建系统增加 App Clean Build 选项
- 优化：命令行构建模式
- 修复：Mac 无法打开目录的问题
- 修复：DebugMode 空引用问题

## **[0.0.11-preview] - 2024-07-17**
- 新增：Asset Viewer 资源浏览器
- 新增：多项新的构建参数
- 新增：DebugSetting 设置项
- 优化：运行时可动态添加 Logic

## **[0.0.10-preview] - 2024-07-12**
- 修复：Setting Inspector 界面错误

## **[0.0.9-preview] - 2024-07-12**
- 新增：异常抛出开关，可关闭框架异常捕获，由项目方统一上报
- 新增：日志增加 Simple 模式，启用后使用 UnityLog
- 修复：使用 Text 组件的项目字体丢失问题

## **[0.0.8-preview] - 2024-07-09**
- 新增：AssetSystem 增加 Retain 开关
- 新增：RectTransformMoveAction（操作 anchorPosition）
- 新增：BaseUI 增加 ReplaceSprite 接口；缓存所有加载的 Asset 做统一释放
- 优化：Bundle 自动收集规则排除 Package 目录
- 优化：多项 UI 细节
- 修复：UI 同一帧关闭再打开导致生命周期错误的问题

## **[0.0.7-preview] - 2024-07-02**
- 优化：Bundle 打包增加根目录，避免冲突
- 优化：ActionSystem 增加 SetParent 并补全部分接口
- 优化：构建工具界面；修复构建完成后的报错
- 修复：GetPool 在部分情况下的异常

## **[0.0.6-preview] - 2024-06-19**
- 新增：EventSystem 拆分模块，系统可独立注册/反注册
- 优化：ActionSystem
- 修复：MovePathAction 耗时超出设定的问题

## **[0.0.5-preview] - 2024-05-31**
- 新增：内部系统改用 LitJson，移除 Newtonsoft.Json

## **[0.0.4-preview] - 2024-05-31**
- 修复：资源管理器自动释放资源导致无法再次加载的问题
- 修复：音效资源泄露问题

## **[0.0.3-preview] - 2024-05-29**
- 新增：AudioSystem
- 新增：EmptyObjectPool
- 更新：IngameDebugConsole 至最新版本
- 修复：若干稳定性问题

## **[0.0.2-preview] - 2024-05-20**
- 新增：ActionSystem
- 优化：优化已有逻辑
- 优化：调整外部访问 System 的方式
- 修复：若干稳定性问题

## **[0.0.1-preview] - 2024-04-23**
- 新增：LiteQuark 初版（包含 Asset 相关功能）

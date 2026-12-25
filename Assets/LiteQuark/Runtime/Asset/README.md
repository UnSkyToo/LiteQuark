# AssetSystem 资源管理

通过 `LiteRuntime.Asset` 加载资源、实例和场景。业务保存 Handle，使用 `await handle` 等待、`handle.Result` 读取结果，并在使用结束后调用 `Dispose()`。等待完成不会转移所有权；资源引用本身不能替代 Handle。

## 常用入口

| API | 结果与释放责任 |
| --- | --- |
| `LoadAssetHandle<T>(path, priority, ct)` | `AssetHandle<T>` 持有资源；Dispose 释放引用 |
| `InstantiateHandle(path, parent, ...)` | `GameObjectHandle` 持有实例；Dispose 销毁实例并释放 prefab 引用 |
| `LoadSceneHandle(path, priority, ct)` | 以 Additive 加载业务场景，`SceneHandle.Dispose()` 发起该实例的卸载 |
| `PreloadAssetHandle<T>(paths, priority, ct)` | `PreloadHandle<T>` 持有批量资源引用，Result 为成功标志 |
| `HasAsset(path)` / `GetVersion()` | 查询资源是否收录／获取版本 |
| `UnloadUnusedAssets(maxDepth: 5)` | 清理零引用缓存；不宜逐帧调用 |

Handle 在 Unity 主线程创建、取消和释放。`priority` 默认 `Normal`，`ct` 默认空令牌。示例在框架启动后的异步方法中使用 `LiteQuark.Runtime`、`Cysharp.Threading.Tasks`；完整重载见 [AssetSystem.cs](AssetSystem.cs)。

```csharp
using var handle = LiteRuntime.Asset.LoadAssetHandle<UnityEngine.TextAsset>("Config/game.json");
await handle;
if (handle.State == AssetHandleState.Failed)
{
    LLog.Error("Load failed: {0}, {1}", handle.Error.ResourceKey, handle.Error.Message);
    return;
}
var json = handle.Result.text;
// 在 Handle 有效期内解析或复制所需数据。
```

长期使用的资源把 Handle 保存在拥有者字段，在界面关闭、`OnDestroy()` 或业务释放时 Dispose。手动实例化也须保留 prefab Handle；`UIUtils.ReplaceSpriteHandle(...)` 返回的 Handle 同样由调用者释放。

## 请求状态与错误

Handle 从 `Pending` 单次进入终态；缓存命中可能同步完成。`IsDone` 表示请求结束，底层操作和清理可能仍在进行。主线程可读取 `Progress` 绘制加载条。同一 Handle 的进度不会倒退，成功时为 1，进入 `Failed` 或 `Cancelled` 后保留最近一次读取值。

单项资源和场景的进度前半段按主包及各层依赖包的读取进度等权平均，同一包只计一次。后半段跟踪资源提取或场景加载。实例化沿用 Prefab 的进度，预加载取各子请求的平均值。

`Pending` 期间的进度是估计值。即使某个依赖包已加载失败，其他包的读取、缓存回收或重试仍可能影响进度。远端传输进度依赖 `Content-Length`。请以 `State` 判断加载结果。

| 情况 | 状态、等待与所有权 |
| --- | --- |
| 成功 | `Succeeded`，Error 为 null，Handle 持有结果 |
| 普通加载失败 | `Failed`，Error 非空；await 正常结束，Result 为 null / false |
| 等待中在主线程取消 token 或 Dispose | 立即成为 `Cancelled`，Error 为 null；await 抛 `OperationCanceledException` |
| 成功或失败后 Dispose | State / Error 保留，IsDisposed 为 true；释放持有的资源 |
| 成功后 token 取消 | 保留成功及所有权，业务仍需 Dispose |

- `IsDisposed` 只表示显式释放，重复 Dispose 无额外效果。释放后对象和场景的 `Result` 为空，预加载仍保留批次结论。
- 取消当前 Handle 不保证停止共享加载或 Unity 原生操作。优先用 `using` 或 `try/finally` 确保释放。
- 非法路径等入口参数同步抛异常。实例化异常保存在 `Error`，同时由 `await` 抛出。

[AssetError](Base/AssetError.cs) 的 `ResourceKey` 指向实际失败的资源或依赖 Bundle；`Message` 用于诊断，`Exception` 可能为空。

## 场景与预加载

保留启动场景，用 `LoadSceneHandle("Scenes/Battle.unity")` 叠加加载关卡；请求已在场的启动场景会失败。加载保留当前活动场景；随关卡退场的动态对象应放在该关卡根节点下。`SceneHandle.Result` 是 `Scene?`，失败、释放或场景失效时为空。

同一轮 Runtime 内，同路径从请求受理到实际卸载一直被占用；重复请求得到 Failed Handle，原请求继续。加载失败且未留下场景可立即重试；已加载的场景 Dispose 后应等到实际卸载再重开。**需要同时加载的 Bundle 场景须使用不同文件名**：Unity 2022.3.62f3 验证中，同名场景同包构建冲突、分包也不能同时处于已加载状态；Simulate 可以按路径区分。

```csharp
using var preload = LiteRuntime.Asset.PreloadAssetHandle<UnityEngine.Sprite>(new[] { "UI/IconA.png", "UI/IconB.png" });
await preload;
// 保留 preload 以维持批量引用，使用具体资源时另取 AssetHandle。
```

预加载在发起前校验并去重路径。用 `TotalCount`、`LoadedCount` 和 `FailedCount` 查看结果，`FailedPaths` 与 `Errors` 按索引对应。部分失败仍保留成功项直到 Dispose，`Error` 为首个失败原因。

## 系统关闭

关卡加载或运行期间可调用 `Restart()`。退场时停止新加载、释放业务持有的 Handle。可在游戏入口的 `DisposeAsync()` 中释放已交付的场景。重启后再次加载同一路径前，确认旧场景已卸载，关闭资源系统不会替业务卸载已交付场景。

关闭时拒绝新请求、取消排队工作，未交付的场景请求报告失败，底层迟到结果由框架清理。在途操作收尾成功后，框架统一卸载已接管的 Bundle，即使仍有 Handle 引用或尚在保留期内。退出进程可能中断跨帧清理。

## 路径与模式

默认根目录为 `Assets/StandaloneAssets`。传入带扩展名的相对路径 `Prefabs/Player.prefab` 或项目路径 `Assets/StandaloneAssets/Prefabs/Player.prefab`。场景须以 `.unity` 结尾，实际加载保留源路径大小写。

- 清单按小写完整项目路径查询，反斜杠转为 `/`。路径为空、含 `..` 目录段、无扩展名或场景扩展名有误时，加载入口同步抛 `ArgumentException`；未收录时 `HasAsset` 返回 `false`，加载返回 Failed Handle。
- `Assets/` 开头按项目路径解释，忽略大小写；根外资源也须收录在清单中。访问根下的同名子目录请传完整路径，例如 `Assets/StandaloneAssets/Assets/UI/Hud.prefab`。`Packages/...` 按资源根相对路径解释；真正的 UPM 资源可由 Unity 作为引用依赖隐式打包，框架不支持显式收集或直接加载。
- 编辑器保存与回读路径可用 [`AssetPath.ToRootRelativePath` / `ToProjectPath`](Base/AssetPath.cs)，两者保留输入大小写。

在 Launcher 的 **Asset** 模块配置；模式与 CDN 支持 Development 覆盖，运行时从 `LiteRuntime.Setting.Asset` 读取。

| 配置 | 含义 |
| --- | --- |
| `BundleMode` | Release 默认 BuiltIn，Development 默认 Simulate；Remote 须显式选择。非 Editor 的 Simulate（包括 Development Build）自动按 BuiltIn 加载，仍须部署本地资源 |
| `BundleRemoteUri` | 绝对基础 URI，按目录追加小写平台名和版本号前两段（如 0.4）；传未编码路径名称，已有查询和 fragment 保留，勿配置框架保留参数 t |
| `ConcurrencyLimit` | Bundle Loader 同时提交加载任务的上限，默认 5 |
| `TaskConcurrencyLimit` | 独立 Asset 任务组额度，默认 20，运行时至少为 1；覆盖版本包、Bundle、Asset 和 Scene 加载任务 |
| `EnableRetain` / `BundleRetainTime` | Bundle 零引用保留缓存开关／时间，默认 true／300 秒 |

- **Simulate** 按当前构建目标收集资源和分包，通过 AssetDatabase 读取源资源，无需预构建。模拟清单的 `DependencyList` 为空，加载和 Profiler 只反映请求所属包。改动资源收录或分包后须重新初始化。跨包依赖、引用计数与释放顺序、物理文件名、压缩、下载及原生场景限制用 BuiltIn 或 Remote 验证。
- **BuiltIn** 优先使用 `persistentDataPath/LiteQuark` 中存在的文件，缺失时使用 `StreamingAssets/LiteQuark`。本地清单可离线读取。WebGL 通过 HTTP(S) 读取服务器上的 StreamingAssets。编辑器默认 `EditorForceStreamingAssets = true`，直接使用 StreamingAssets。persistent 文件存在但损坏时不会回退。
- **Remote** 从 CDN 获取清单和 Bundle。清单请求使用随机参数 `t`，重试沿用同一值；CDN 应将它计入清单缓存键，或对清单路径启用绕过缓存或回源验证。Bundle 仍可按地址和 Hash 缓存。启动中关闭会中止在途清单和重试。

## 加载优先级

- `AssetLoadPriority` 的 Low / Normal / High 决定尚未提交的 Bundle 加载顺序，同级 FIFO，提权保留入队顺序。主包、依赖及预加载子请求均使用传入优先级；同一共享加载周期只升不降，取消高优先级请求也不降级。
- 已提交的任务不抢占，优先级不保证完成顺序，持续高优先级请求可能推迟低优先级请求。Bundle 提交额度和 Asset 任务组额度同时生效，排队等待任务组准入的 Bundle 也占提交名额，不占业务 Default 组。
- [TaskPriority](../Core/Async/Task/README.md#优先级与执行时序) 独立生效：版本和 Bundle 任务使用 Urgent，资源和场景任务使用 Normal。Profiler 的 Bundle Begin 不代表实际提交顺序，事件订阅者不要在回调里修改资源生命周期。

## 编辑器加载 Profiler

在 Play Mode 打开 **Lite > Asset > Profiler**。每次进入加载流程的资源或场景请求各有一个 Session。同路径同类型的并发请求和重试也分别记录。Session 跟踪底层请求，取消 Handle 等待后底层操作仍可能继续。

- **Sessions** 按请求展示。加入在途操作时共享同一条 Record，只跟踪仍在等待的依赖。依赖树中再次引用同一条记录的节点标为 **Shared**。详情中的声明依赖来自清单，树中只展示本次请求观察到的操作。子项的耗时和排序、时间线条形长度均按操作与当前会话的重叠区间计算。若短于完整操作，详情和时间线提示同时显示 **In Session** 与 **Full Operation**。每条操作独占一行。
- `Pending` 代表请求进行中，收到结果后标为 `Succeeded` 或 `Failed`。关闭 **Enable Profiler** 或资源系统关闭时，未观察到结果的请求标为 `Interrupted`，保留已完成的操作和截至中断时的耗时。**Clear** 直接清空全部记录。
- 默认保留最近结束的 100 条 Session（含中断），在途请求单独保留。列表默认按请求发起时间倒序排列。
- **Records** 按操作展示。每次缓存命中单独记录，加入在途操作不会增加读取次数。中途开始录制或清空记录后，缺失开始事件的操作不会补录。
- **Records**、**Hotspots** 的列表与详情、全局统计及 JSON 和 CSV 中的 Record 耗时均覆盖完整操作。切回 **Sessions** 或 **Timeline** 时可继续查看原会话内的耗时。Bundle 耗时包含排队、读取和等待依赖，时间条重叠不能说明文件正在并行读取。
- Session 的包数和大小按逻辑包路径去重，包含命中缓存的包。全局 **Loaded File Size** 只累计历史中成功的非缓存 Bundle 操作对应的清单大小，不能用作实际网络流量。多个请求可以共享同一次读取，不能将各 Session 的大小直接相加。

## 缓存与构建工具

发布清单的 `BundleInfo.DependencyList` 只列出直接依赖包的逻辑路径，导出时仍用 Bundle ID。加载任一资源都会递归请求所属包的全部依赖。同包资源共用这组依赖。例如 `A → B → C` 中，A 持有 B，B 持有 C；若 A 也直接引用 C，则 A 和 B 都持有 C，C 只加载一次。

保留期只作用于零引用 Bundle，父包卸载后才释放对直接依赖的引用。`UnloadUnusedAssets(maxDepth)` 跳过保留期，最多清理指定轮数，每轮清理当前可回收的包，并在最后调用 Unity 未使用资源清理和 GC。

收集优先用 `Assets/Editor/ResSetting.asset`，其次查找项目中的 `ResCollectorSetting`，缺失则用默认规则。修改文件夹 Inspector 的 **Individual Bundle** 或使用 Create 菜单可创建设置；浏览、模拟或构建不会自动创建设置。

收集器扫描 `Assets/StandaloneAssets`，并递归查找其引用的根目录外 `Assets/` 资源。符合规则的外部资源同样按所在目录分包，可通过完整项目路径加载。目录名以 `#` 开头、文件或目录名以 `~` 结尾的路径，以及脚本、Meta、PSD 等文件不显式收录。关闭目录的 **Individual Bundle** 会将其合入父包。

构建、Simulate 初始化和 Bundle Viewer 各自按当前规则收集。收集结果按逻辑包路径排序，包内资源按规范化资源键排序，均使用 `StringComparer.Ordinal`。`BundleID` 按排序结果从 1 开始分配，仅在当前清单内有效。

发布时从 Unity 的 `AssetBundleManifest.GetDirectDependencies()` 取得实际跨包依赖，发现循环依赖会中止发布。

`Lite > Asset > Bundle Viewer` 打开时收集一次，展示资源、分包和源文件大小。搜索、排序和切换 **Combine Mode** 复用当前结果。改动资源或分包规则后点击 **Refresh** 重新收集。刷新前重建视图时，已移动或删除的文件显示为 **Missing**。按住 Alt 点击条目可定位源资源或 Bundle 中首个有效资源所在的目录。

用 `Lite > Builder` 生成匹配的清单与 Bundle，一起部署到 StreamingAssets 或 CDN。资源发布时须关闭 Unity 的 `DryRunBuild` 选项。Incremental Build 复用同一输出位置的 Unity 构建缓存；每次成功构建的 `Res` 只包含本次清单及其引用的 Bundle。复制到 StreamingAssets 时，Clean Before Copy 控制是否清除目标中的旧文件。清单读取或解析失败会阻止资源系统启动。旧清单升级见 [CHANGELOG](../../CHANGELOG.md)。`VersionPackInfo` 按以下规则计算物理文件名：

| 配置（逻辑名为 ui/icons.ab） | 构建文件名 | 加载文件名 |
| --- | --- | --- |
| FlatMode、HashMode 关闭 | `ui/icons.ab` | `ui/icons.ab` |
| 仅 FlatMode | `ui_icons.ab` | `ui_icons.ab` |
| 仅 HashMode | `ui/icons.ab` | `ui/icons_<hash>.ab` |
| FlatMode、HashMode 开启，SecurityMode 关闭 | `ui_icons.ab` | `ui_icons_<hash>.ab` |
| FlatMode、HashMode、SecurityMode 开启 | `ui_icons.ab` | `<hash>.ab` |

FlatMode 可能产生同名文件（如 `a/b_c.ab` 和 `a_b/c.ab`）；调整命名或关闭 FlatMode，HashMode 无法避免构建阶段碰撞。

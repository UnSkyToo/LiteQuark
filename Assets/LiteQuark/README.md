# LiteQuark Framework

LiteQuark 是轻量级 Unity 框架，提供应用启动、生命周期、资源加载和常用运行时服务。升级与发布历史见 [CHANGELOG](CHANGELOG.md)。

## 安装

当前源码使用 Unity **2022.3.62f3**，最低版本见 [package.json](package.json)。将本目录连同 `.meta` 文件复制到项目，或在 Package Manager 使用 `https://github.com/UnSkyToo/LiteQuark.git#LiteQuark`。可复现安装应固定已核对的 tag 或 commit。

## 接入与启动

1. 在常驻启动场景的 GameObject 上挂载 `LiteLauncher`。独立关卡用 `LoadSceneHandle` 叠加加载，离开时释放对应 Handle。
2. 在 Launcher 编辑 **Common / Task / Asset / Action / Log**。通过 **System List > +** 注册扩展系统并编辑该条目的设置。
3. 按需选择 **Game Entry**。入口是实现 `IGameEntry`、具有公共无参构造函数的 C# 类。对仅通过 Launcher 类型名引用的自定义入口和扩展系统，在类上标注 `[Preserve]` 或用项目的 `link.xml` 保留其无参构造函数。

```csharp
using System.Threading;
using Cysharp.Threading.Tasks;
using LiteQuark.Runtime;

[UnityEngine.Scripting.Preserve]
public sealed class GameEntry : IGameEntry
{
    public UniTask<bool> Initialize(CancellationToken ct = default) => UniTask.FromResult(true);
    public UniTask DisposeAsync() => UniTask.CompletedTask;
}
```

### Release 默认值与 Development 覆盖

**Environment** 选择 Inspector 的编辑页和下次 Editor 启动或重启的预览环境。普通 Player 使用 Release；Development Build 使用 Development。

- **Release**：编辑默认值、共享字段、游戏入口及 **System List**。每个条目保存自己的设置；禁用保留设置，重排时设置随条目移动。新增或更换配置类型时使用 **Create Settings** / **Replace Settings**。替换会使用新类型的默认值，可用 Undo 恢复。
- **Development**：显示生效值；普通字段和列表结构只读。展开条目或数组元素后，可对 `BuildValue<T>` 勾选 **Override**；取消即恢复继承，已填的覆盖值会保留。`false`、`0`、空字符串和 `LogLevel.None` 都可以是有效覆盖值。

资源模式、CDN、日志与异常抛出策略支持覆盖。自定义设置的 `BuildValue<T>` 字段用 `Resolve(LiteRuntime.Setting.Environment)` 取值。每次启动或重启从 Launcher 解析独立的 `LiteRuntime.Setting`，场景对象引用保持原对象。

## 生命周期与注册

- **启动**由 `LiteLauncher` 驱动。内置系统按 `Log → Event → Timer → Task → Asset → ObjectPool → Action` 初始化，随后按 **System List** 顺序初始化启用的扩展系统（同类型一次），最后初始化可选的游戏入口。业务在 `IGameEntry.Initialize` 或之后获取系统。将启动 token 传给实际异步操作，以便退出时取消。
- **重启**使用 `LiteRuntime.Instance.Restart()`。仅在 Running 受理，下一帧执行，多次请求合并，其他阶段忽略。清理成功后才启动下一轮，期间退出会取消重启。重启后重新获取系统。业务场景的退场责任见 [Asset 系统关闭](Runtime/Asset/README.md#系统关闭)。
- **关闭**由框架在重启或应用退出时执行。先释放游戏入口，再逆序释放系统。取消回调或单个释放操作抛出的异常会被记录，后续清理继续。`DisposeAsync()` 须支持部分初始化。正常关闭可等待尚存的 Timer、Task 或 PlayerLoop，不能等待本系统的 Tick。退出可能中断异步清理，必要数据应提前保存。
- **故障**可在 Launcher Inspector 查看。初始化失败会回滚已创建的对象并停在 Error。首个传播到 Launcher 的帧更新异常会保留原始堆栈，停止框架 Tick 和 LateTick，即使普通日志已关闭也可见。退场中发生帧故障时，已经在等待框架 Tick 的清理也会停住。必须在故障后完成的清理应从一开始就使用 Unity PlayerLoop（如 `UniTask.NextFrame()`）或独立的原生完成回调。重新进入 Play 或重开应用可恢复运行。

| 扩展点 | 约定 |
| --- | --- |
| `ISystem`、`IGameEntry` | `UniTask<bool> Initialize(CancellationToken ct = default)`、`UniTask DisposeAsync()`；同步清理可返回 `UniTask.CompletedTask` |
| `ITick` | Unity Update 中调用 `Tick(float deltaTime)`。先按注册顺序更新系统，再更新 Running 状态的游戏入口 |
| `ILateTick` | Unity LateUpdate 中调用 `LateTick(float deltaTime)`。先更新游戏入口，再按注册顺序更新系统，可独立于 `ITick` 实现 |
| `ISystemSettingProvider<TSetting>` | 框架在初始化前注入可写 `Setting`；配置须可序列化、有无参构造，并实现 `ISystemSetting` |

程序化注册在启动前填写 `LiteSystemEntry` 的程序集限定类型名及可选的 `Setting`。缺少所需配置时使用默认实例并记录警告。修改列表不会动态注册系统。

Core 和 Addons 自带 Player 裁剪规则，UPM 安装和直接复制源码均可使用。业务继承 `Singleton<T>` 时，在项目 `Assets` 下的 `link.xml` 中保留该类型的非公开无参构造函数，或在构造函数上标注 `[UnityEngine.Scripting.RequiredMember]`。可参考 [Core 的裁剪规则](Runtime/link.xml)。

晚更新复用本帧的 deltaTime，只在 Running 且未暂停时分发（`CanLateTick`）。自定义驱动应在同一帧先 `Tick(deltaTime)` 再 `LateTick()`。`Common.TimeScale` 只在 Editor 缩放正常更新的 deltaTime，不修改 `Time.timeScale`。

停止 Play Mode 时，异步释放可能晚于 Unity 对象销毁；访问前请用 `obj != null` 检查原生对象是否仍在。

## 服务与模块

通过 `LiteRuntime.Asset`、`LiteRuntime.Event` 等入口访问内置服务。`LiteRuntime.Get<T>()` 也可查询已初始化的内置或扩展系统，未找到时返回 `null`。

| 核心模块 | 说明 |
| --- | --- |
| [Asset](Runtime/Asset/README.md) | Simulate / BuiltIn / Remote 加载、Handle 所有权、缓存与预加载 |
| [Event](Runtime/Core/Event/README.md) | 类型化事件、Tag 注销、独立事件模块 |
| [Task](Runtime/Core/Async/Task/README.md) | 协程、回调任务、并发限制、主线程投递 |
| [Timer](Runtime/Core/Async/Timer/README.md) | 时间回调、重复执行、暂停与取消 |
| [Action](Runtime/Core/Async/Action/README.md) | Transform 补间、序列/并行、条件等待 |
| [ObjectPool](Runtime/Core/ObjectPool/README.md) | GameObject、集合复用及预生成 |
| Log | `LLog` 输出到 Unity，受 `Log.Levels` 过滤。`Fatal` 控制 `LLog.Exception` 的输出，`None` 关闭全部级别；`ShowLogViewer` 单独控制游戏内窗口 |

UI、Audio、Effect、Network、Data、Config 属于 `LiteQuark.Addons`；安装并注册后通过 `LiteRuntime.Get<T>()` 使用。

## 资源与构建

默认资源根目录为 `Assets/StandaloneAssets`。保留 Handle 直到用完资源、实例或场景，再调用 `Dispose()`。加载模式、寻址和部署规则见 [Asset 指南](Runtime/Asset/README.md)。

安装目标平台的 Unity 构建支持后，通过 `Lite > Builder` 或 [命令行入口](Editor/Builder/ProjectBuilderCommandLine.cs) 构建。App 构建支持 Android 和 iOS。先在 Build Settings 切到目标平台并等待编译完成，再点击 Build。命令行用 Unity 的 `-buildTarget` 选择活动平台，同时用 Builder 的 `-target` 指定相同目标，例如 `-buildTarget Android -target Android -enableApp true`。App 目标无效、平台不匹配、Player 构建失败或取消时，CLI 返回退出码 1。

单独构建资源可使用其他目标。`-copyToStreaming true` 会替换 `Assets/StreamingAssets/LiteQuark`，构建准备还可能修改项目设置。

实现 [IBuildCallback](Editor/Builder/Core/IBuildCallback.cs) 并提供公共无参构造函数，可接入构建流程。必需的准备工作放在 `PreProjectBuild` 或 `PreStepBuild`。回调创建或前置处理抛出异常时，Builder 报告失败并停止，不执行当前及后续步骤，CLI 返回 `1`。已经完成的步骤不会回滚。

Builder 会在 `PreProjectBuild` 之前根据 `ResConfig.Enable`、`AppConfig.Enable`、`IncrementalBuild` 和 `CopyToStreamingAssets` 排定步骤。回调可以调整尚未使用的参数，最晚在对应步骤的 `PreStepBuild` 中完成。

| 步骤 | 本次构建确定的参数 |
| --- | --- |
| `BuilderConfigureStep` | 已排定资源步骤时读取并校验 `ResConfig.Options`。开启 `DryRunBuild` 会在清理缓存和收集资源前中止构建。纯 App 构建跳过此校验 |
| `ResCollectInfoStep` | 分包规则、`HashMode`、`FlatMode`，发布沿用收集时的命名规则 |
| `ResCopyToStreamingAssetStep` | `CleanStreamingAssetsBeforeCopy` |

后续回调再修改这些值时，本次构建沿用已经确定的结果。复用配置对象时，修改会保留到下次构建。

`PostStepBuild` 只在对应步骤成功后通知。目标校验和回调创建成功后，`PostProjectBuild` 会收到最终报告，包括前置处理或构建步骤失败的情况。后置通知中的异常会单独记录，不改变构建结果。

构建 App 时，Builder 会把同一目标平台、版本和 Debug/Release 目录下的 `BundleCache/BundleCache.manifest` 传给 Unity，让裁剪器识别 Bundle 引用的类型。分开构建资源和 App 时，请保留与所发布资源匹配的整个 `BundleCache` 目录。

Builder 在改动缓存前创建与 `BundleCache` 同级的 `BundleCache.pending`，资源发布和本次启用的 StreamingAssets 复制均成功后才移除。若标记仍在，请重新构建资源，勿手动删除标记或单独转存未完成的缓存。

若 `Res` 或 `Assets/StreamingAssets/LiteQuark` 中有当前版本的资源清单，标记未清除或缺少根清单时，App 构建会在清理旧输出前中止。两处均无对应资源清单时仍可单独构建 App，未完成的缓存不会传给 Unity。

**BuiltIn** 打包前，请确保 StreamingAssets 中的清单和 Bundle 与本次使用的 `BundleCache` 来自同一次成功发布。关闭 `CopyToStreamingAssets` 会保留原有内置资源，同版本重建后也需手动同步。**Remote** 可将 `Res` 独立部署到 CDN，无需启用复制。

## 通用路径与文件操作

资源身份用 `AssetPath`。普通文件与目录操作用 `System.IO`；[PathUtils](Runtime/Utils/PathUtils.cs) 提供以下常用操作：

| API | 使用约定 |
| --- | --- |
| `UnifyPath` / `ConcatPath` | 前者仅将反斜杠转为 `/`；后者按宿主平台 `Path.Combine` 组合，不限制 `..` 或根路径替换 |
| `ConcatUri` | 把绝对基础 URI 当目录，追加并转义未编码的名称，保留查询和片段 |
| `GetParentPath` / `GetRelativePath` | 按宿主文件系统解析；根无父级时返回空字符串，相对结果可能是 `../`、`.` 或另一根下的绝对路径，不能据此判断目录归属 |
| `GetAssetDataPath` / `GetPersistentDataPath` / `GetStreamingAssetsPath` | 基于 Unity 目录组合；StreamingAssets 按 Unity 返回的地址选择磁盘路径或 URI，传相对子路径 |
| `CopyDirectory` | 递归复制匹配文件，只为复制的文件建目录并覆盖同名目标；禁止目标等于源或位于源内，不保证解析符号链接 |
| `RenameFile` | 创建目标父目录；源文件不存在返回 `false`，其他文件系统异常向外传播 |

## 依赖与版本

UPM 按 [package.json](package.json) 安装 uGUI 和所需的 Unity 内置模块。直接复制源码时，在目标项目启用相同依赖。核心随包包含 UniTask、LitJson 和 IngameDebugConsole，Runtime 与 Editor 分属独立程序集。

## 许可证

LiteQuark 使用 [MIT 许可证](LICENSE.md)。随包组件的许可见[第三方许可声明](Third%20Party%20Notices.md)。

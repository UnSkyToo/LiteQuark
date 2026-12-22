# Changelog

## **[Unreleased]**

计划版本：`0.5.0`。从 `0.4.3` 升级：最低 Unity 版本为 **2022.3.62f3**。自定义系统随核心包改用 `Initialize(CancellationToken ct = default)` 和 `UniTask DisposeAsync()`。

- **包分发**：依赖 Core `0.5.0`、uGUI 及 Animation、Audio 模块，包内附 [MIT 许可证](LICENSE.md)及[第三方许可声明](Third%20Party%20Notices.md)。
- **[配置表](Runtime/Config/README.md)**：新增 ConfigSystem 和 Excel 工具，支持从 Excel 导出 JSON 和 C#，运行时支持自定义主键。已使用预发布版生成配置代码的项目，请全选并强制导出一次，使 Player 裁剪后仍能反序列化表数据。
- **[UI](Runtime/UI/README.md)**：系统创建跨场景 Canvas，原先依赖场景根节点的代码改用 `CanvasRoot`。`OpenUI` 支持取消，系统关闭时在途打开会抛 `OperationCanceledException`；界面支持 `ILateTick`。
- **UI 裁剪**：`OpenUI<T>` 显式要求公共无参构造函数，调用它的泛型封装需补上 `where T : BaseUI, new()`。`[UINode]`、`[UIComponent]` 和 `[UIClickEvent]` 自动保留绑定成员，修复 High 裁剪后私有点击回调丢失的问题。
- **[Data](Runtime/Data/README.md)**：关闭会等待已受理的异步读写和 Provider 切换。自定义 Provider 的 `Initialize` 增加 `CancellationToken ct = default`。
- **[Network](Runtime/Network/README.md)**：移除 `INetworkChannel` 和 `IProtocolCodec`。业务若使用这两个接口，请将需要的通道或编解码契约移到业务程序集。关闭发出取消后立即返回，必须取得结果的请求应在关闭前等待。被取消的普通请求和上传返回失败响应，下载抛取消异常。
- **[Audio](Runtime/Audio/README.md)**：音频使用独立的对象池，清理共享池后仍可播放。`AudioObject.Unload()` 通过持有的 Lease 归还承载对象，调用时省略池参数。通过 `AudioObject.Pause()` 暂停或受 `AudioListener.pause` 影响的音频会保留播放 ID 和进度。加载期间调用 `StopAudio(id)` 后，音频加载完成时会跳过播放。

## **[0.4.3] - 2026-03-03**
- 修复：部分音效在WebGL平台因为state原因无法播放的BUG

## **[0.4.2] - 2026-02-28**
- 修复：正确的核心库依赖版本

## **[0.4.1] - 2026-02-26**
- 优化：AudioObject/EffectObject/BaseUI 回调统一使用 SafeInvoke 异常保护
- 优化：BaseUI 的 FindComponent 重命名为 GetComponent，迁移至 UnityUtils

## **[0.4.0] - 2026-02-25**
- 修复：音频加载失败时 Carrier 未释放的 BUG
- 修复：编辑器下播放Bundle音频报错的BUG
- 修复：HttpClient.SendBatch 在非主线程使用 UnityWebRequest 的报错
- 修复：EffectObject 加载中 Stop 后未回收 GameObject 的 BUG

## **[0.3.0] - 2026-02-09**
-- 优化：System相关设置放到自己的Package内

## **[0.2.1] - 2026-01-07**
- 新增：音效系统增加音量设置接口
- 新增：音效系统增加音效获取接口

## **[0.2.0] - 2025-10-09**
- 更新：配合主包进行版本升级
- 新增：引入 UniTask

## **[0.1.0-preview] - 2025-02-25**
- 新增：从 LiteQuark 主体中拆分出的扩展库初版

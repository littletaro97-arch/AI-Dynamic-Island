---
name: honor-magic-toolbar
description: 为 Windows x64 上荣耀 Magic 视界官方版制作或排查贴合顶部栏的第三方状态组件，支持独立应用和 AI Dynamic Island 插件。排除 Magic 社区版原生扩展、Seelen 和手机系统栏。
---

先核对目标是官方版，明确要显示的字段、来源、刷新条件和左右键行为。使用本目录 assets 下的源码副本开发。若在原始仓库中阅读且 assets 尚未生成，先在仓库根目录运行 ./toolkits/magic-official/Pack.ps1 并从输出压缩包取出完整技能。

## 选择入口

- 用户只需灵动岛适配时，导入包外层的 magic-view-v*.zip。仅有技能目录时可在 assets 运行 ./Build-Plugin.ps1 重新生成。保持原插件 ID 仅用于升级相同插件。
- 用户自己的应用优先复用 assets/Sample/Program.cs。把 ReadStatus 换成业务快照，保留 STA 消息循环或接到现有桌面 UI 线程。采集在后台完成，限频并缓存，UI 只读结果。数字和单位分别检验，短值有意义，离线或未知不能伪造为零。左右键回调由应用自己处理。
- 如需创建另一款灵动岛插件，复制 assets 到新工作目录，修改 plugins/magic-view/plugin.template.json 的 Id、名称、版本和说明，保持入口程序集与实际构建一致。修改 MagicViewPlugin.Update 和接管后的首次回放，使两处都通过相同映射调用 adapter.UpdateStatus。自定义点击应替换构造函数中的 context.OpenProvider 和 context.OpenContextMenu，宿主只认识已有助手。保持 AcquirePresentationAsync 和 ReleasePresentation 配对，同一时刻只允许一个呈现者。

## 生命周期与边界

官方版借助外部透明窗口跟随 Magictopbar，不向宿主写入代码。用 FindToolbar 定位，返回 0 时不创建窗口。句柄更换先 Stop，保留消息循环至少 180 ms 再重建。智能隐藏可能保留句柄，让 StatusForm 判断可见性。避免改动系统栏、启动项和其它插件。若找不到栏，检查 MagicEnvironment 和 native/MagicBarLayout.cpp 对窗口和布局的假设，不能硬编码全屏坐标。保留透明区域穿透、DPI 缩放、右侧避让及过渡。禁止同一位置同时运行两个覆盖层。

## 验证

在 assets 运行 dotnet build Sample -c Release -r win-x64 和 dotnet run --project Sample -c Release -r win-x64 --no-build -- --check。检查输出含 MagicBarLayout.dll。需要启用真实窗口时先确认授权，再以 --show 运行，右键示例内容退出。对照固定和智能隐藏、缩放与多屏、托盘展开、长文本、左右键、退出重入。单独记录空闲和活跃占用。缺少设备时只报告编译和离线结果，不宣称已实机适配。

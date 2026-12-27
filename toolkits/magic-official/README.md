# 荣耀 Magic 视界官方版适配工具包

适用于 Windows x64 官方版。外部窗口贴合顶栏，不依赖社区版协议，不在荣耀的模块菜单中注册。没有检测到官方顶栏时不会显示。当前方案优先主屏，多个独立覆盖层没有统一的占位协调。

1. 灵动岛用户。在设置 → 插件 → 从文件安装，选择内层 magic-view-v0.1.2.zip。新版主程序 preview.4 支持退出顶栏后休眠，旧版按原逻辑常驻。需要回退时在插件页停用，保留原包再换回。
2. Codex 用户。解压后复制整个 honor-magic-toolbar 到用户目录 .codex/skills 下，保留 assets。新会话可输入「用 $honor-magic-toolbar 把我的构建任务进度显示在官方 Magic 顶栏，左键打开任务，右键退出，先离线验证」。无需安装到系统也可直接指定 SKILL.md 路径。
3. 开发者。进入 honor-magic-toolbar/assets，安装 .NET 8 SDK、Visual Studio C++ x64 构建工具和 Windows SDK。按 SKILL.md 验证 Sample。示例使用本地时间，左键切换格式，右键退出。自有应用可直接引用 MagicStatusbarAdapter 项目，无需启动灵动岛。发布时保留原生 DLL 和项目依赖。仅在可信目录运行自己审核过的组件。

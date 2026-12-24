<h1 align="center">Bangumi UWP</h1>

[Bangumi 番组计划](https://bgm.tv) 的第三方 Windows UWP 客户端，用于浏览和管理动画、书籍、音乐、游戏与三次元条目，并参与 Bangumi 社区。

本项目由 [CanghaiDragon](https://github.com/CanghaiDragon) 在猫苇开发的 [Bangumi UWP 原项目](https://github.com/lhyzf/Bangumi)基础上修改和扩展，使用了Codex进行编程。本项目是非官方客户端，与 Bangumi 官方无隶属关系。

## 功能

* **进度与收藏**：查看正在进行的条目及章节进度，标记观看状态；浏览个人或其他用户的收藏，管理收藏状态、评分、吐槽和标签，也可以删除自己的收藏。
* **条目与放送**：查看条目资料、章节、关联作品、角色与制作人员；浏览放送时间表、查看标签与排行榜、搜索条目，并可使用 [bangumi-data](https://github.com/bangumi-data/bangumi-data) 显示动画放送站点及推测的放送时间。
* **用户与社区**：浏览用户时光机、收藏、好友、人物和日志；查看时间胶囊，发表或回复吐槽、使用贴贴表情，并可打开单条吐槽页面。时光机页面可显示与当前账号的关系并提供添加好友入口。
* **电波提醒**：在应用内查看提醒和未读状态、标记已读；支持将部分提醒链接直接打开到对应的应用页面，以及处理好友申请。
* **界面与通知**：根据窗口尺寸调整页面布局，提供 Legacy、Modern 和 Classic 界面风格及可选亚克力背景；支持动态磁贴、后台身份续期和基于推测放送时间的通知。
* **网络与登录**：提供系统网络和内置 ECH 网络方式，支持网站登录及 API 授权。可在设置中选择网络方式；选择 ECH 时连接失败不会自动切换到系统网络。

部分社区功能使用网站会话和页面数据，需要完成网站登录，并可能受网站页面结构或账号权限变化影响。电波提醒的未读状态在应用内检查，不属于实时推送；放送通知依赖本地数据和 Windows 后台任务。

## 画廊

<img title="" src="docs/1.png" alt="" style="zoom:100%;">

![](docs/2.png)

![](docs/4.png)

![](docs/5.png)

## 系统要求与安装

- Windows 10 版本 1809（内部版本 17763）或更高版本。
- 解决方案提供 x86、x64 和 ARM64 配置；实际运行和打包情况以相应架构的测试结果为准。
- 使用本仓库构建的安装包安装，或在 Visual Studio 中部署运行。预计将很快完成初版开发并上架微软商店。

## 构建

1. 安装 Visual Studio 2022，包含 UWP 开发、C++ UWP 开发工具和 Windows 10 SDK 10.0.19041.0；本机组件使用 v143 工具集。
2. 打开 `Bangumi.sln`，还原 NuGet 包，并选择所需的配置和目标架构。
3. 为目标架构准备支持 UWP 和 ECH 的 OpenSSL 头文件与静态库。当前原生项目默认从与本仓库同级的 `ConnectionTest/dependencies/openssl-4.0.1-uwp-x86`、`openssl-4.0.1-uwp-x64` 或 `openssl-4.0.1-uwp-arm64` 读取；也可通过 MSBuild 属性 `OpenSSLRoot` 指定相应目录。目录应包含 `include` 和 `lib`，后者提供 `libssl.lib`、`libcrypto.lib`。详情见 [Bangumi.Network.Native/README.md](Bangumi.Network.Native/README.md)。
4. 如需使用自己的 OAuth 应用，可在 [Bangumi 开发者平台](https://bgm.tv/dev/app)注册，并在 `Bangumi/Common/Constants.cs` 中配置应用信息及与应用协议一致的回调地址。
5. 编译解决方案；部署或分发安装包时，根据所用包身份配置签名证书。

## 项目来源与致谢

- [Bangumi UWP（猫苇 / lhyzf）](https://github.com/lhyzf/Bangumi)：本项目的原始项目。
- [Bangumi（czy0729）](https://github.com/czy0729/Bangumi)：参考部分功能设计、接口实现及网络连接方案。
- [WinUI 2.8 Template](https://github.com/CanghaiDragon/WinUI-2.8-Template)：参考界面风格与 UI 适配方案。
- 感谢 [Bangumi API](https://github.com/bangumi/api)、[WinUI 2](https://github.com/microsoft/microsoft-ui-xaml)、[Windows Community Toolkit](https://github.com/CommunityToolkit/WindowsCommunityToolkit)、[OpenSSL](https://www.openssl.org/)、[Flurl](https://flurl.dev/)、[WeiPo](https://github.com/Tlaster/WeiPo)、[pixivfs-uwp](https://github.com/sovetskyfish/pixivfs-uwp)、[Polly](https://github.com/App-vNext/Polly) 和 [bangumi-data](https://github.com/bangumi-data/bangumi-data) 等项目及其贡献者。

## 版权与许可

本项目采用 [MIT License](LICENSE)，保留原项目的版权和许可声明。应用图标及原有应用内素材由 ekibun 授权使用，沿用原项目声明；第三方组件和素材遵循各自的许可与授权要求。

应用内“关于”页面列出的版权信息：© 2008–2024 Bangumi（a.k.a. Chobits）；© 2019–2024 猫苇；© 2026 CanghaiDragon（新增开发与修改）。

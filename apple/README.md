# LeXi for macOS

SwiftUI 应用，最低 macOS 26。查询逻辑全部来自 `Lexi.Core`：应用内置自包含单文件发布的 `Lexi.Host`，通过 JSON lines 收发请求与视图（[协议](../docs/host-protocol.md)），界面只渲染 Host 发来的 `QueryView`。功能对照见 [FEATURES.md](../FEATURES.md)。

## 构建

需要 Xcode 26 或更新版本，以及 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。在仓库根目录运行：

```bash
apple/scripts/build-app.sh
```

脚本发布当前架构（Apple 芯片或 Intel）的 `lexi-host`，构建 SwiftUI 应用，并生成 `artifacts/macos/LeXi.app`：

- `Contents/MacOS/LeXi`：SwiftUI 应用
- `Contents/Helpers/lexi-host`：自包含单文件 Host
- `Contents/Resources/assets`：官方客户端读取的模型说明与结构
- `Contents/Resources`：图标（`apple/Resources/AppIcon.icon`，Icon Composer 格式：黑色底由 `icon.json` 定义，ξ 图层在构建时取自 `docs/brandmark.svg`；外形、玻璃质感与阴影由 macOS 绘制，与其他应用的圆角一致）、许可与第三方声明

仓库的 `NuGet.Config` 不含包源；脚本从 nuget.org 获取 .NET 运行时包，不引入第三方依赖。生成的应用使用临时签名，只适合在本机运行。分发版本需要 Developer ID 签名、hardened runtime（Host 需要 .NET 运行时所需的 JIT 权限）和公证，目前尚未提供。

## 开发与检查

```bash
apple/scripts/build-app.sh                     # 完整应用
swift build --package-path apple               # 只编译 Swift
LEXI_HOST="$PWD/.cache/host-publish/lexi-host" swift test --package-path apple
```

- `LeXiKit`：协议模型、`HostClient`（启动 Host、按 id 匹配响应、按顺序转交视图、取消请求）、`LexiStore`（丢弃旧版本视图，保存每次查询的展开状态）与发音接口（`speech.*` 调用、钥匙串中的语音密钥）。
- `LeXiUI`：SwiftUI 界面，采用 Apple 设计语言：Liquid Glass 查询胶囊、工具栏与底部控件浮在结果之上，结果位于连续圆角的分组区域；颜色使用系统颜色与强调色，粉色只用于 TL;DR。设置窗口沿用系统设置的分组表单。
- `LeXi`：应用入口、菜单命令与设置窗口。

`SpeechController` 负责发音：先请 Core 校验文字与声线并查找缓存，本机声线直接用 `AVSpeechSynthesizer` 朗读，在线声线播放 Host 返回的 MP3（`AVAudioPlayer`），缺失时才从钥匙串读取密钥并请求生成。

测试使用 `host-check` 生成的真实 Host 输出（`Tests/LeXiKitTests/Fixtures/views.json`），并在提供 `LEXI_HOST` 或已存在 `.cache/host-publish/lexi-host` 时，用离线测试词库启动真实 Host。界面检查只在内存中布局结果视图，不显示窗口、不模拟输入、不截屏。发音检查使用合成的 Host 与密钥存储，不播放声音、不访问在线服务；写入登录钥匙串的往返检查默认跳过，可用 `LEXI_KEYCHAIN_TESTS=1` 开启，它只写入并删除带随机名称的虚构条目。Core 的视图字段变化后，用下面的命令重新生成样例：

```bash
dotnet Lexi.Tools/bin/Release/net10.0/Lexi.Tools.dll host-check .cache/test-dictionary .cache/host-checks Lexi.Host/bin/Release/net10.0/lexi-host.dll apple/Tests/LeXiKitTests/Fixtures/views.json
```

开发时可设置 `LEXI_HOST` 指向已发布的 `lexi-host`，让 `swift run` 或 Xcode 打开的包使用它；Host 旁的 `assets` 会一并传入。

## 数据与权限

用户数据、缓存和词库位于 `~/Library/Application Support/LeXi`（词库在其中的 `data`，在线发音缓存在 `speech-cache`）。OpenAI、Grok 与 ElevenLabs 的 API Key 由用户在“设置 → 发音”中填写，存入当前用户登录钥匙串的通用密码（服务名 `io.github.oqpsk.lexi.speech`）；新条目的访问控制只信任 LeXi，不同步到 iCloud。钥匙串把每次重新构建的临时签名应用当作新应用，可能不再允许它读取之前保存的密钥；这时在“设置 → 发音”重新粘贴并保存一次即可，保存会替换旧条目。若要在重新构建后继续使用已保存的密钥，用固定的签名身份构建，例如 `LEXI_SIGN_IDENTITY="Apple Development" apple/scripts/build-app.sh`（`security find-identity -v -p codesigning` 列出可用身份）。应用不使用沙盒：它需要启动本机已安装的官方 Codex / Claude Code 客户端，这些客户端自行管理登录。登录在“终端”中运行官方命令，LeXi 不读取令牌或一次性验证码。

## iOS

`apple/iOS` 是 iOS 应用，共用 `LeXiKit`。iOS 不能启动 `lexi-host` 进程，`Lexi.Core` 以 NativeAOT 编译成应用内的动态库（`Lexi.Embed`，`LexiEmbed.dylib`），通过 C 接口逐行收发同样的 Host 协议。不需要安装 .NET 的 iOS 工作负载：NativeAOT 直接使用 NuGet 上的 iOS 运行时包。

```
apple/scripts/build-ios.sh                # 生成 artifacts/ios/LeXi.app（模拟器版本）
apple/scripts/build-ios.sh --run "iPhone 17"   # 生成后启动该模拟器（如未启动），安装并打开
apple/scripts/build-ios.sh --run               # 安装到已启动的模拟器
apple/scripts/build-ios.sh --device            # 生成 artifacts/ios-device/LeXi.app，装到连接的 iPhone 并打开
```

模拟器版本不需要 Apple 开发者账号，使用临时签名。钥匙串所需的权限按 Xcode 的做法链接进可执行文件（`apple/iOS/Package.swift`）；把权限写进签名会让模拟器拒绝启动应用。图标由 `make-icon.swift --ios` 生成满版图片，再用 `actool` 编译成资源目录。

### 真机

真机版本用开发证书签名，需要 Apple 开发者账号。第一次准备：

1. 在 Xcode → Settings → Accounts 登录开发者账号（只登录 Xcode，不改动 Mac 或 iPhone 上的 Apple 账户）。
2. 用数据线连接 iPhone，在手机上点 Trust；在 Settings → Privacy & Security → Developer Mode 打开开发者模式并重启。
3. 让 Xcode 登记这台设备并生成开发证书与描述文件：用 Xcode 在这台设备上运行任意一个选了你团队的 iOS 项目一次，或对这样的项目运行 `xcodebuild -allowProvisioningUpdates -allowProvisioningDeviceRegistration -destination 'platform=iOS,id=<UDID>' build`。

之后 `build-ios.sh --device [UDID]` 会自动挑选：连接中的设备（未指定时）、Xcode 文件夹中仍有效且包含这台设备与 `io.github.oqpsk.lexi`（或通配符）的开发描述文件、该文件列出且钥匙串中有私钥的证书，以及其中的团队（`apple/scripts/ios-signing.swift`）。权限按团队写进签名，描述文件放进应用；仓库中不保存任何账号信息。安装后，脚本把这台 Mac 已安装的离线词库（`~/Library/Application Support/LeXi/data`，未改动的文件跳过）复制到设备上的应用数据目录，输入建议与本地释义随之可用；`LEXI_DICTIONARIES` 可指定其他文件夹，设为空则跳过。装好的版本在描述文件到期（通常一年）前都能打开。

### TestFlight

```
apple/scripts/build-ios.sh --testflight          # 归档、签名并上传到 App Store Connect
apple/scripts/build-ios.sh --testflight export   # 只导出 artifacts/ios-testflight/export/LeXi.ipa
```

脚本按 Xcode 的方式生成归档（`LeXi.xcarchive`，含 Core 的 dSYM），再由 `xcodebuild -exportArchive -allowProvisioningUpdates` 用 Xcode 登录的账号自动签名：分发证书由 Apple 托管，App Store 描述文件与 App ID 按需创建，无需本地证书或 API 密钥。每次构建使用新的构建号（`yymmdd.HHMM`，UTC，可用 `LEXI_BUILD` 指定），版本号取自 `Directory.Build.props`。Core 以 `LexiEmbed.framework` 放在 Frameworks 中（iOS 只允许从框架加载动态代码），应用与框架写入 Xcode 平时生成的 SDK 信息，并带隐私清单（`PrivacyInfo.xcprivacy`）。App Store Connect 按程序文件里记录的 SDK 版本决定是否接收；记录与实际构建所用的 SDK 不一致时，脚本会报错停止。

第一次上传前，在 App Store Connect 的 Apps 中新建 iOS App 并选择 Bundle ID `io.github.oqpsk.lexi`。上传后构建经苹果处理即可在 TestFlight 的内部测试中分发；内部测试员须是 App Store Connect 的用户（Users and Access），在 iPhone 的 TestFlight 应用中用自己的 Apple ID 接受邀请即可，无需在设备上登录开发者账号。

如果 `xcrun simctl boot` 一直没有结果，或 xcodebuild 提示 “CoreSimulator is out of date”，说明系统中的模拟器组件比 Xcode 旧：打开一次 Xcode 并按提示安装附加组件，或运行 `xcodebuild -runFirstLaunch`（需要管理员密码），然后重新启动模拟器。

首次打开时，欢迎页提供下载 ECDICT 离线词典（约 34 MB），并引导到“设置 → 模型服务”填写 OpenAI 或 Anthropic 的 API Key 或自定义文本服务；密钥只保存在本机钥匙串中。没有连接模型服务时，关闭欢迎页会关掉“自动补充双语释义”，查词只显示词典和 Wiktionary 的释义。开发时也可以把 Mac 的离线词库直接复制进模拟器中的应用数据目录：

```
cp -R ~/Library/Application\ Support/LeXi/data "$(xcrun simctl get_app_container booted io.github.oqpsk.lexi data)/Library/Application Support/LeXi/"
```

应用内下载的词典包发布在本仓库的 Release `dictionary-ecdict-bc015ed`，`Lexi.Core/DictionaryPacks.cs` 固定了它的地址、大小和 SHA-256。词典包可以逐字节重建：用 `scripts/Install-Dictionary.ps1` 固定的 ECDICT 版本运行 `Lexi.Tools build-data ecdict.csv <文件夹>`，再运行 `Lexi.Tools pack-data <文件夹> licenses/ECDICT-LICENSE.txt ecdict ecdict-bc015ed.zip`。更换词典版本时，发布新的 Release，并同时更新 `DictionaryPacks.cs` 中的地址、大小和校验值。

`xcrun simctl openurl booted "lexi://lookup?q=serendipity"` 可以直接查一个词（系统会先询问是否打开）。检查界面或截屏时，也可以用启动参数跳过点击：`xcrun simctl launch booted io.github.oqpsk.lexi -LexiLookup serendipity` 打开后直接查词，`-LexiSettings YES` 打开设置。`swift test --package-path apple` 中的 `EmbeddedHost` 测试用 macOS 版的 `LexiEmbed.dylib`（`dotnet publish Lexi.Embed -r osx-arm64 -o .cache/embed-publish`）检查同一条应用内调用路径。

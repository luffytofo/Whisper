<p align="center">
  <img src="docs/assets/app-icon.png" width="108" alt="Whisper Logo" />
</p>

<h1 align="center">Whisper</h1>

<p align="center">
  <strong>原生跨平台「多风格本地文本编码」个人隐私防窥助手</strong><br />
  选中文本按下单一全局快捷键（macOS <code>⌃⇧E</code> / Windows <code>Ctrl+Shift+E</code>），本地完成口令加盐加密并原地替换，接收端在气泡正上方自动还原原文
</p>

<p align="center">
  <a href="https://github.com/luffytofo/Whisper/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/luffytofo/Whisper/ci.yml?branch=main&label=CI&style=flat-square" alt="CI Status" /></a>
  <a href="https://github.com/luffytofo/Whisper/releases"><img src="https://img.shields.io/github/v/release/luffytofo/Whisper?label=Release&style=flat-square&color=blue" alt="GitHub Release" /></a>
  <img src="https://img.shields.io/badge/macOS-13.0%2B%20(Universal)-0A84FF?style=flat-square&logo=apple&logoColor=white" alt="macOS Universal" />
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20(x64)-0078D6?style=flat-square&logo=windows&logoColor=white" alt="Windows x64" />
  <img src="https://img.shields.io/badge/Crypto-ChaCha20--Poly1305%20%2B%20Argon2id-28A745?style=flat-square" alt="Crypto" />
  <a href="./LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-orange?style=flat-square" alt="GPL-3.0 License" /></a>
</p>

<p align="center">
  <a href="#-一图看懂交互流程">交互演示</a> ·
  <a href="#-核心特性">核心特性</a> ·
  <a href="#-界面预览">界面预览</a> ·
  <a href="#-下载与安装">下载安装</a> ·
  <a href="#-密码学与安全架构whisper-protocol-v1">安全架构</a> ·
  <a href="#-本地编译与-github-actions-发布">编译与 CI</a> ·
  <a href="#-合规使用与免责声明">合规与免责</a>
</p>

---

**Whisper** 是一款纯本地、零联网、驻留菜单栏 / 系统托盘的轻量桌面个人隐私防窥与密码学学习工具（支持 **macOS Universal** 与 **Windows x64** 跨端互通），适用于**公共场合聊天防旁人肩窥、亲友间合法私人对话保护**及现代密码学工程学习：所有运算均在本地设备离线完成，不连接任何远程服务器，基于共享口令实现强加盐认证加密与 **5 种紧凑文本编码风格**（端正汉字、极简无前缀汉字、GBK 错码风格、接口 `tk_` 字符串、日常 Emoji 串）。

> **⚖️ 合规提示**：本工具仅限用于个人日常隐私防窥、合法私人交流保护及公开密码学算法学习。使用者须严格遵守中国内地及所在地法律法规与所使用平台的用户协议，严禁用于任何违法违规用途。详情请参阅文末 [合规使用与免责声明](#-合规使用与免责声明)。

## 📸 一图看懂交互流程

<p align="center">
  <img src="docs/assets/wechat-workflow.png" width="780" alt="Whisper 发送加密与接收还原流程" />
</p>

| 使用角色 | 操作步骤 | Whisper 自动行为 |
| --- | --- | --- |
| **发送方** | 输入框打字 → 拖选或全选（`⌘A` / `Ctrl+A`）→ 按快捷键 | 原封不动保留 `@某人` 提醒，正文**原地替换为该分组配置的编码密文**；多分组下弹出无焦点选单（支持 `1–9` 秒选） |
| **接收方** | 双击或拖选对方消息气泡 → 按快捷键 | **自动识别 5 种编码风格并遍历本地全部口令分组**（发送与接收风格不同也可互通），在消息气泡**正上方**悬浮显示「原文」弹窗 |

> **典型编码效果示例**（明文：`今晚老地方见，别迟到！`，底层同为 `Argon2id + ChaCha20-Poly1305`；**发送自选风格，接收端全自动识别跨风格互通**）：
> - **纯汉字 · 经典标记**（36 字）：`·阿彻拱际旅跑怂无烙杆舀擞慰扇翔撒薇龋虞咦葭颇香蜕磅个泡瀑筏荧然鸳斗掖终`
> - **纯汉字 · 极简无前缀**（35 字）：`阿彻拱际旅跑怂无烙杆舀擞慰扇翔撒薇龋虞咦葭颇香蜕磅个泡瀑筏荧然鸳斗掖终`
> - **乱码风格 · `U+FFFD`**（52 字）：`锘�鋪琚聿�儠嫥悎槡溁�墐彀珢槩�湠暉灑�锟斤拷��敳嗙摗瘺滀�繘憢灊泴�鍚須悏�憼瓴畫摳盃�悱珳穼��`
> - **技术参数 · `tk_` 字符串**（75 ASCII，双击全选）：`tk_00M5Rx98ttPBj7RE3w6fjb2CSJOq3kz8EKKik59NBY2RHUGGIxWo8JkD2QftMmuM2I0dijs0`
> - **趣味表情 · Emoji 256**（52 个）：`🌀🌻🍌🍝🍮🎃🎣🎶🏒🐝🐮👑🎋🍜😉👖🍃🐦🐭🔭📙🐶🍒🐶😂📅🎒💕🌹🍹😀🎆💙🐵📎🍷🌟🌙🍆🎷🐙📚🍑🍷🍺🏑🐉🐪🍌😜😸📅`
> - **保留微信 `@提醒`**：`@张三 ·阿彻拱际...`（5 种风格均无损保留 `@某人`）

### 🎨 五种紧凑编码风格（跨风格 100% 自动解码互通）

| 编码风格 | 最短长度（36B 最小包） | 视觉特点与适用场景 |
| --- | --- | --- |
| **纯汉字 · 经典标记** | **26 字**（含 `·`） | 经典醒目，4,096 端正全宽常用汉字 |
| **纯汉字 · 极简无前缀** | **25 字** | 省略开头 `·`，纯汉字排版更简洁统一 |
| **乱码风格 · `U+FFFD`** | **38–43 字** | 独立 4,096 真实 GBK 错码字表 + `锘 / 锟斤拷 / �`，模拟常见编码错位视觉效果，公共场合防旁人肩窥更自然 |
| **技术参数 · `tk_` 字符串** | **53 半角字符** | 仅含 `[A-Za-z0-9_]`（无 `-`），微信内**双击即整段全选**，呈现类接口参数 / Trace ID 格式 |
| **趣味表情 · Emoji 256** | **36 个 Emoji** | 精选 256 个跨端单码点常见 Emoji，零体积膨胀，适合亲友日常趣味互动与防肩窥 |

---

## ✨ 核心特性

- **单键智能双工识别（默认 `⌃⇧E`，可自定义）**
  - **无需切换加密/解密按键**：同一快捷键自动判断选区是普通明文还是编码密文。多分组模式下仅在发送加密时弹出轻量分组选单（支持数字键 `1–9` / 方向键 `↑↓` / `↩`），接收解密时全自动匹配所有已保存口令。
- **无损保留微信 `@某人` 群聊提醒**
  - 精准识别微信原生 `@昵称 `（含 `U+2005` 特殊空格、中英文标点、Emoji）与手打 `@某人`，同时智能区分邮箱地址（如 `user@company.com` 仍会正常编码，绝不遗漏）。
- **五种高密度紧凑编码风格（发送自选风格，接收统一无感解码）**
  - 按口令分组自由切换 **纯汉字 · 经典标记**、**纯汉字 · 极简无前缀**、**乱码风格 · `U+FFFD`**（独立 4,096 真实 `UTF-8 → GBK` 错码字表 + `锘 / 锟斤拷 / U+FFFD`）、**技术参数 · `tk_` 字符串**（仅含 `[A-Za-z0-9_]`，微信双击一键整段全选）及 **趣味表情 · Emoji 256**；收发双方即使选了不同风格也能 100% 自动匹配还原，并可在「试炼场」中一键切换预览。
- **分场景口令分级：兼顾零门槛上手与个人隐私强度**
  - **日常防肩窥 / 上手体验**：内置「默认通用」分组（`whisper-public-default-v1`），两位刚安装软件的亲友无需提前约定口令即可体验互通。
  - **个人私密对话保护**：支持一键生成 **140-bit 硬件真随机 Crockford Base32 密钥**（`wsp-XXXXXXX-...`）或设定自定义高强度口令，所有分组统一受 `64 MiB Argon2id` + `ChaCha20-Poly1305` 保护。
- **零弹窗硬件加密保险箱 & 隐私剪贴板**
  - **macOS**：所有口令与分组名称使用本机硬件 `IOPlatformUUID` 经 `HKDF-SHA256` 派生密钥 + `ChaCha20-Poly1305` 加密落盘（`0600` 权限 `.bin` 文件），`.plist` 不存任何明文，拷贝到其他电脑无法解密，且**未来无论升级多少次都不会弹出系统钥匙串密码框**。
  - **Windows**：使用当前用户 **Windows DPAPI**（`CryptProtectData`）包裹随机 32 字节密钥 + `ChaCha20-Poly1305` 加密落盘至 `%LOCALAPPDATA%\Whisper\vault.v1.bin`，同样**零弹窗、换机/换账户不可解**。
  - 模拟粘贴与「复制原文 / 复制口令」在双端均写入隐私防记录标记（macOS 为 `ConcealedType` / `TransientType`，Windows 阻断 `Win+V` 剪贴板历史与云剪贴板同步），并在 **30 秒后自动清空剪贴板**。

---

## 🖥 界面预览

<table>
  <tr>
    <td width="50%" align="center">
      <strong>通用设置与双栏工作流</strong><br /><br />
      <img src="docs/assets/preview-general.png" alt="Whisper 通用设置" />
    </td>
    <td width="50%" align="center">
      <strong>多口令分组管理（防无限拉长）</strong><br /><br />
      <img src="docs/assets/preview-groups.png" alt="Whisper 口令分组" />
    </td>
  </tr>
  <tr>
    <td colspan="2" align="center">
      <strong>内置加解密试炼场</strong><br /><br />
      <img src="docs/assets/preview-playground.png" width="540" alt="Whisper 试炼场" />
    </td>
  </tr>
</table>

---

## 📦 下载与安装

### macOS (macOS 13.0+ Universal · Apple Silicon & Intel)
1. 前往 **[GitHub Releases 最新版本](https://github.com/luffytofo/Whisper/releases/latest)** 下载 `Whisper.dmg`（可顺手下载 `Whisper.dmg.sha256` 执行 `shasum -a 256 -c Whisper.dmg.sha256` 校验完整性）。
2. 双击挂载 `.dmg` 后，将 `Whisper.app` 拖入「应用程序（`Applications`）」。
3. **首次打开未公证开源应用（Gatekeeper）**：
   - 由于本开源项目未购买付费 Apple 开发者签名证书，直接打开会提示「Apple 无法验证“Whisper”是否包含恶意软件」。
   - **鼠标放行（适配 macOS 15+ Sequoia 及以上）**：弹窗出现时点击 **「完成」** → 打开 **系统设置 → 隐私与安全性** 滑到底部 → 点击 **「仍要打开」** 并验证指纹/密码即可。
   - **或终端一行放行**：
     ```bash
     xattr -cr /Applications/Whisper.app
     ```
4. **开启辅助功能权限**：
   - 启动后按引导前往 **系统设置 → 隐私与安全性 → 辅助功能** 打开 `Whisper` 开关（默认快捷键 `⌃⇧E`）。
   - 后续覆盖升级新版 `.app` 时，应用会自动清理失效的旧版本权限条目并提示重新开启，状态页实时变绿生效。

### Windows (Windows 10 / 11 x64 · 无需单独安装 .NET 运行时)
1. 前往 **[GitHub Releases 最新版本](https://github.com/luffytofo/Whisper/releases/latest)** 下载：
   - **安装版**：`Whisper-Windows-x64-Setup.exe`（自动创建开始菜单与可选桌面快捷方式）
   - **绿色便携版**：`Whisper-Windows-x64-Portable.zip`（解压单文件 `Whisper.exe` 即开即用）
2. 由于本开源版本未购买付费 EV 代码签名证书，首次运行若遇 Windows SmartScreen 蓝屏拦截，点击 **「更多信息」→「仍要运行」** 即可。
3. 启动后程序静默驻留右下角系统托盘，默认全局快捷键为 `Ctrl + Shift + E`（支持在设置页自定义并开启开机自启），与 macOS 客户端 **100% 密文互通**。

---

## 🔐 密码学与安全架构（Whisper Protocol v1）

Whisper 完全遵循**柯克霍夫原则**：全部公开标准算法与源码透明可审计，安全性完全由密钥熵值保障。在未知用户私密口令的前提下，即使面对大规模 GPU/ASIC 离线字典爆破也无法在可行时间内还原明文。

```mermaid
flowchart LR
    Pass["共享口令 / 140-bit 密钥"] --> Argon["RFC 9106 Argon2id<br/>64 MiB · t=3 · p=1"]
    Argon --> MK["32B MasterKey (内存缓存)"]
    MK --> HKDF["RFC 5869 HKDF-SHA256<br/>salt = 12B CSPRNG Nonce"]

    Plain["明文文本"] --> Compact["CompactCJK + Raw DEFLATE"]
    Compact --> Pad["1B Header + 8B 对齐随机填充"]
    Pad --> AEAD["RFC 8439 ChaCha20-Poly1305<br/>AAD = Whisper.v1 · 128-bit Tag"]
    HKDF --> AEAD

    AEAD --> Mask["SHA-256 比特流 / 字节流噪声掩码"]
    Mask --> Disguise["DisguiseCodec 五种紧凑编码风格<br/>·汉字 / 无·汉字 / GBK 错码 / tk_字符串 / Emoji"]
```

### 协议核心参数

| 模块 | 实现标准 | 安全作用 |
| --- | --- | --- |
| **密钥派生 (KDF)** | `Argon2id` (`0x13`, `m=65536 KiB`, `t=3`, `p=1`) | 内存硬化设计，大幅抬高 GPU/ASIC 并行字典爆破成本 |
| **消息密钥派生** | `HKDF-SHA256(masterKey, salt=nonce)` | 每条消息独立密钥与 Nonce，本地按快捷键 **0 延迟** |
| **认证加密 (AEAD)** | `ChaCha20-Poly1305` (`96-bit Nonce`, `128-bit Tag`) | `2^48`（约 281 万亿条）撞盐门槛，先验签再解压防篡改与压缩炸弹 |
| **长度侧信道防护** | 8 字节对齐随机填充 + SHA-256 比特流掩码 | 抹平“好/不同意”等极短回复的密文字数特征 |
| **跨平台字符编码** | `CompactCJK` 纯位运算 + `RFC 1951 Raw DEFLATE` | 彻底消除 Apple `CFString` / Windows 编码表差异 |

### 不同口令级别的安全边界

| 口令类型 | 适用场景 | 安全说明 |
| --- | --- | --- |
| **「默认通用」公开口令** | 公共场合防旁人肩窥、亲友零门槛上手体验 | 源码中已公开 `whisper-public-default-v1`，**仅作防肩窥与体验，请勿用于重要个人隐私** |
| **自定口头口令** | 亲友间日常私密交流、个人隐私保护 | 受 `64 MiB Argon2id` 保护，建议采用 10 位以上混合短语避免弱口令 |
| **「随机生成高强密钥」** | 个人较高隐私保护需求、现代密码学本地实验 | 由 `SecRandomCopyBytes` 生成的 `140-bit` 无偏随机密钥，离线暴力穷举在算力上不可行 |

> 📖 完整协议规范、冻结词表与跨语言测试向量见：[spec/PROTOCOL.md](./spec/PROTOCOL.md) · [spec/vocabulary_4096.txt](./spec/vocabulary_4096.txt) · [spec/mojibake_4096.txt](./spec/mojibake_4096.txt) · [spec/emoji_256.txt](./spec/emoji_256.txt) · [spec/test_vectors.json](./spec/test_vectors.json)

---

## 🗂 仓库结构与多平台路线图

```text
.
├── .github/workflows/
│   ├── ci.yml                # 每次 Push/PR 并行验证 macOS + Windows 自测与全量打包
│   └── release.yml           # 推送 v* Tag 自动双端构建并发布 DMG + EXE + Portable
├── docs/assets/              # README 图标、流程图与深色界面预览截图
├── macos/                    # macOS 客户端（SwiftUI + AppKit + Carbon + C99 Argon2id）
│   ├── Package.swift
│   ├── Sources/
│   │   ├── CArgon2/          # 零外部依赖便携式 C99 RFC 9106 Argon2id + BLAKE2b
│   │   ├── WhisperCore/      # 核心加密、CompactCJK、DisguiseCodec 五样式编解码与 @提及分段
│   │   ├── WhisperApp/       # 菜单栏主程序、IOPlatformUUID 加密保险箱、悬浮窗与隐私剪贴板
│   │   └── WhisperSelfTest/  # RFC 9106 官方向量与 8 项端到端自动化测试套件
│   ├── Resources/
│   └── scripts/              # build_app.sh / update_local.sh / build_dmg.sh / DMG 界面生成器
├── windows/                  # Windows 客户端（.NET 8 原生 WPF + Win32 P/Invoke）
│   ├── Whisper.sln
│   ├── Whisper.Core/         # 纯托管 RFC 9106 Argon2id + RFC 8439 ChaCha20-Poly1305 + DPAPI 保险箱
│   ├── Whisper.App/          # 系统托盘、全局热键、无焦点悬浮窗与 Win+V 隐私剪贴板
│   ├── Whisper.SelfTest/     # 9 项自动化自测套件（含 RFC 9106 / RFC 8439 / DPAPI / 跨平台向量）
│   └── installer/            # Inno Setup 脚本（Whisper.iss）与一键打包脚本 build_windows.ps1
├── spec/                     # 跨平台协议规范（Mac ↔ Windows 比特级互通基石）
│   ├── PROTOCOL.md
│   ├── vocabulary_4096.txt   # 4,096 端正简体汉字词表
│   ├── mojibake_4096.txt     # 4,096 真实 UTF-8 → GBK 错码繁僻字表
│   ├── emoji_256.txt         # 256 跨端单码点常见 Emoji 词表
│   └── test_vectors.json     # 5 种编码样式确定性跨端校验向量
├── LICENSE                   # GNU General Public License v3.0
└── README.md
```

- [x] **macOS 客户端**（macOS 13.0+ Universal：Apple Silicon & Intel）
- [x] **Windows 客户端**（Windows 10 / 11 x64：单文件绿色便携版 + Setup 安装包，零外部依赖）
- [x] **跨平台协议规范与确定性测试向量**（`spec/`，Mac ↔ Windows 比特级互通）

---

## 🛠 本地编译与 GitHub Actions 发布

### 本地命令行编译与测试

**macOS：**
```bash
# 1. 运行全部 8 项协议与加密自测（含 RFC 9106 Argon2id 官方向量校验）
swift run --package-path macos --disable-sandbox WhisperSelfTest

# 2. 构建并覆盖安装本机版至 /Applications/Whisper.app
./macos/scripts/update_local.sh

# 3. 构建跨芯片通用安装包 dist/Whisper.dmg（arm64 + x86_64）
UNIVERSAL=1 ./macos/scripts/build_dmg.sh
```

**Windows (PowerShell)：**
```powershell
# 1. 运行全部 9 项协议、密码学与 DPAPI 保险箱自测
dotnet run --project windows/Whisper.SelfTest/Whisper.SelfTest.csproj -c Release

# 2. 一键打包单文件绿色便携版 (Portable.zip) 与安装版 (Setup.exe)
./windows/installer/build_windows.ps1
```

### GitHub Actions 自动编译与发布
- **CI 持续集成（[ci.yml](./.github/workflows/ci.yml)）**：每次推送到 `main` / `feat/**` 或提交 PR 时，自动并行在 `macos-15-intel` 与 `windows-latest` Runner 上运行全部端到端协议测试并产出 macOS Universal DMG 与 Windows 安装包/绿色版。
- **自动发布 Release（[release.yml](./.github/workflows/release.yml)）**：推送版本标签（例如执行 `git tag v1.4.0 && git push origin v1.4.0`）或在 Actions 页面手动点击触发，即可全自动编译发布包含双端完整产物与 SHA-256 校验文件的一体化 GitHub Release。

---

## ⚖️ 合规使用与免责声明

在下载、编译或使用本项目前，请仔细阅读并同意以下条款：

1. **工具定位与适用范围**：Whisper 是一款**纯本地、零联网的个人开源桌面辅助工具**，设计初衷仅限于**个人日常隐私防窥（如公共场合防旁人肩窥屏幕）、亲友间合法私人对话的隐私保护，以及现代公开密码学算法（RFC 9106 Argon2id、RFC 5869 HKDF-SHA256、RFC 8439 ChaCha20-Poly1305）的学习与跨平台工程实践**。
2. **严格遵守法律法规**：使用者必须严格遵守**中华人民共和国法律法规**（包括但不限于《中华人民共和国网络安全法》、《中华人民共和国数据安全法》、《中华人民共和国密码法》、《互联网信息服务管理办法》、《中华人民共和国民法典》等）以及使用者所在地适用法律，自觉遵守社会公序良俗及所使用聊天软件 / 平台的用户服务协议。
3. **严禁违法违规用途**：**严禁**将本工具用于传播违法有害信息、实施电信网络诈骗或灰黑产活动、规避依法开展的监管与内容审核、侵犯他人合法权益，或任何危害国家安全、公共安全与社会秩序的行为。
4. **纯本地开源性质说明**：本软件不提供任何云端托管、账号体系或网络通信转发服务，不收集、上传或存储任何用户数据，亦不构成商业密码产品销售、商用密码运营或互联网信息服务。
5. **责任自负与免责条款**：本项目依据 GPL-3.0 协议按“现状（AS IS）”提供，不作任何明示或默示担保。因使用者违反法律法规、平台规则或不当使用本软件所产生的一切直接或间接后果及法律责任，均由**使用者本人独立承担**，项目作者及所有贡献者不承担任何法律或连带责任。如不同意上述条款，请立即停止使用并删除本软件。

---

## 📄 开源协议

本项目采用 **[GNU General Public License v3.0 (GPL-3.0)](./LICENSE)** 协议开源。

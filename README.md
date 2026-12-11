<p align="center">
  <img src="docs/assets/app-icon.png" width="108" alt="Whisper Logo" />
</p>

<h1 align="center">Whisper</h1>

<p align="center">
  <strong>原生跨平台「自然口语编码 + 多风格本地文本加密」桌面助手</strong><br />
  选中文本按下单一全局快捷键（macOS <code>⌃⇧E</code> / Windows <code>Ctrl+Shift+E</code>），本地完成口令加盐加密并原地替换为自然口语或紧凑编码文本，接收端在消息气泡正上方自动还原原文
</p>

<p align="center">
  <a href="https://github.com/luffytofo/Whisper/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/luffytofo/Whisper/ci.yml?branch=main&label=CI&style=flat-square" alt="CI Status" /></a>
  <a href="https://github.com/luffytofo/Whisper/releases"><img src="https://img.shields.io/github/v/release/luffytofo/Whisper?label=Release&style=flat-square&color=blue" alt="GitHub Release" /></a>
  <img src="https://img.shields.io/badge/macOS-13.0%2B%20(Universal)-0A84FF?style=flat-square&logo=apple&logoColor=white" alt="macOS Universal" />
  <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20(x64)-0078D6?style=flat-square&logo=windows&logoColor=white" alt="Windows x64" />
  <img src="https://img.shields.io/badge/Crypto-ChaCha20--Poly1305%20%2F%20SIV%20%2B%20Argon2id-28A745?style=flat-square" alt="Crypto" />
  <a href="./LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-orange?style=flat-square" alt="GPL-3.0 License" /></a>
</p>

<p align="center">
  <a href="#-交互演示">交互演示</a> ·
  <a href="#-核心特性">核心特性</a> ·
  <a href="#-界面预览">界面预览</a> ·
  <a href="#-下载与安装">下载安装</a> ·
  <a href="#-密码学与自然口语编码架构whisper-protocol-v1--v2">安全架构</a> ·
  <a href="#-本地编译与-github-actions-发布">编译与 CI</a>
</p>

---

**Whisper** 是一款轻量、加解密纯本地离线运行、驻留菜单栏 / 系统托盘的桌面文本加解密工具（支持 **macOS Universal** 与 **Windows x64** 跨端比特级互通），适合在日常桌面沟通场景中保护个人聊天隐私、防止公共场合旁人肩窥，也可作为现代密码学与高密度中文口语隐写编码的跨平台工程参考：全部加解密运算均在本地设备毫秒级完成（`< 1 ms`），不上传任何明文或密钥，内置基于共享口令的强加盐认证加密、**8 种文本编码风格**（3 套轻量 `39 KB` 词库驱动的**单主题连贯自然口语风格** + 5 种高信息密度**紧凑编码风格**）以及 **GitHub Releases 自动检查与 SHA-256 校验更新**。

## 🎬 交互演示

<p align="center">
  <img src="docs/assets/whisper-wechat-demo.gif" width="820" alt="Whisper 微信内接收解密与发送加密实操演示" /><br />
  <sub>接收方选中密文按 <code>⌃⇧E</code> 气泡上方悬浮还原 · 发送方选中正文按 <code>⌃⇧E</code> 选分组原地替换（<a href="./docs/assets/whisper-wechat-demo.mp4">下载 1440×900 原画 MP4</a>）</sub>
</p>

<details>
  <summary>📸 查看静态双栏交互流程示意图</summary>
  <p align="center">
    <br />
    <img src="docs/assets/wechat-workflow.png" width="780" alt="Whisper 发送加密与接收还原流程" />
  </p>
</details>

| 使用角色 | 操作步骤 | Whisper 自动行为 |
| --- | --- | --- |
| **发送方** | 输入框打字 → 拖选或全选（`⌘A` / `Ctrl+A`）→ 按快捷键 | 原封不动保留 `@某人` 提醒，正文**原地替换为该分组配置的自然口语或紧凑密文**；多分组下弹出无焦点选单（支持 `1–9` 秒选），耗时超过 `60 ms` 自动展示底部轻量进度胶囊 |
| **接收方** | 双击或拖选对方消息气泡 → 按快捷键 | **自动识别全系 8 种编码风格并遍历本地全部口令分组**（收发双方风格不同也可直接互通），在消息气泡**正上方**悬浮显示「原文」弹窗 |

> **典型编码效果示例**（同一底层 `64 MiB Argon2id` 主密钥体系，每次触发均由硬件真随机盐生成**完全不同的句子或字符序列**；**发送自选风格，接收端全自动识别跨风格互通**）：
> - **自然口语 · 日常亲友**（单主题连贯口语）：`餐厅吃了清蒸 感觉特开胃吧，顺手舀了时蔬，顺便打卡呢`
> - **自然口语 · 职场技术**（办公协作口语）：`小赵核对工单，表现挺迅速的 接着改了统计，顺手再聊啊`
> - **自然口语 · 兄弟闲聊**（休闲生活口语）：`刚好拎了雪糕，咬着还惊喜的 另外尝些藕粉 顺道躺会的`
> - **纯汉字 · 经典标记**（36 字）：`·阿彻拱际旅跑怂无烙杆舀擞慰扇翔撒薇龋虞咦葭颇香蜕磅个泡瀑筏荧然鸳斗掖终`
> - **纯汉字 · 极简无前缀**（35 字）：`阿彻拱际旅跑怂无烙杆舀擞慰扇翔撒薇龋虞咦葭颇香蜕磅个泡瀑筏荧然鸳斗掖终`
> - **乱码风格 · `U+FFFD`**（52 字）：`锘鋪琚聿儠嫥悎槡溁墐彀珢槩湠暉灑锟斤拷敳嗙摗瘺滀繘憢灊泴鍚須悏憼瓴畫摳盃悱珳穼`
> - **技术参数 · `tk_` 字符串**（75 ASCII，双击全选）：`tk_00M5Rx98ttPBj7RE3w6fjb2CSJOq3kz8EKKik59NBY2RHUGGIxWo8JkD2QftMmuM2I0dijs0`
> - **趣味表情 · Emoji 256**（52 个）：`🌀🌻🍌🍝🍮🎃🎣🎶🏒🐝🐮👑🎋🍜😉👖🍃🐦🐭🔭📙🐶🍒🐶😂📅🎒💕🌹🍹😀🎆💙🐵📎🍷🌟🌙🍆🎷🐙📚🍑🍷🍺🏑🐉🐪🍌😜😸📅`
> - **保留微信 `@提醒`**：`@张三 趁空把最新的打包脚本补齐细节了...`（全系 8 种风格均无损保留 `@某人`）

### 🎨 八种编码风格一览（跨风格 100% 自动解码互通）

| 编码风格 | 底层协议 | 视觉特点与适用场景 |
| --- | --- | --- |
| **自然口语 · 日常亲友** | `v2.3` `WSP4` 高频词典压缩 + `ChaCha20-SIV` | 单主题四拍连贯日常口语（吃喝/购物/居家/出行），纯可见汉字 `0` 隐形符、`< 1 ms` 秒出 |
| **自然口语 · 职场技术** | `v2.3` `WSP4` 高频词典压缩 + `ChaCha20-SIV` | 独立人设掩码驱动的同架构连贯口语，适合日常办公桌面防肩窥 |
| **自然口语 · 兄弟闲聊** | `v2.3` `WSP4` 高频词典压缩 + `ChaCha20-SIV` | 独立人设掩码驱动的同架构连贯口语，贴合朋友群聊日常语境 |
| **纯汉字 · 经典标记** | `v1` `ChaCha20-Poly1305` (最短 26 字) | 经典 `·` 前缀 + 4,096 端正全宽常用汉字，结构紧凑 |
| **纯汉字 · 极简无前缀** | `v1` `ChaCha20-Poly1305` (最短 25 字) | 省略开头 `·`，纯汉字排版更简洁统一 |
| **乱码风格 · `U+FFFD`** | `v1` `ChaCha20-Poly1305` (最短 38 字) | 独立 4,096 真实 GBK 错码字表 + `锘 / 锟斤拷 / `，模拟常见编码错位显示效果 |
| **技术参数 · `tk_` 字符串** | `v1` `ChaCha20-Poly1305` (最短 53 字符) | 仅含 `[A-Za-z0-9_]`（无 `-`），微信内**双击即整段全选** |
| **趣味表情 · Emoji 256** | `v1` `ChaCha20-Poly1305` (最短 36 个) | 精选 256 个跨端单码点常见 Emoji，零体积膨胀，适合亲友趣味互动 |

---

## ✨ 核心特性

- **超轻量单主题连贯口语隐写（`WSP4` · 仅 `39 KB` 冻结词库 · `< 1 ms` 瞬时响应）**
  - **最优 DP 前缀压缩 + 紧凑 `ChaCha20-SIV` + 单主题四拍叙事**：正向将任意中英文、数字与 Emoji 无损压缩为自定界前缀比特流，经 `64 MiB Argon2id` + 抗盐碰撞 `ChaCha20-SIV` 流加密后，反向按「起因 6 字 → 感受 6 字 → 顺带 6 字 → 收尾 5 字」在 8 大日常场景内自然展开；**全程 100% 标准可见汉字（`0` 零宽/控制符）**，微信/QQ/小红书/飞书全平台防吞字。
  - **100% 跨平台位级一致**：macOS（Swift）与 Windows（.NET 8 C#）共用同一份 `39 KB` 冻结词库 [whisper_spoken_v2.bin](./spec/whisper_spoken_v2.bin) 与确定性测试向量，跨操作系统逐字符精确互通。
- **GitHub Releases 自动检查与 SHA-256 校验更新**
  - 启动后静默对照 GitHub 最新 Release（也支持在设置页底栏与托盘菜单随时手动检查），发现新版本时一键后台下载、自动核对同 Release 发布的 `.sha256` 校验文件，校验通过后自动覆盖替换并重启升级（macOS 静默挂载 DMG 替换并清理残留权限，Windows 静默拉起 Inno Setup 覆盖并重启）。
- **全异步无阻塞交互与 `60 ms` 智能耗时感知**
  - 全局快捷键加解密运行于高优后台队列，绝不阻塞当前输入焦点：短句在 `< 60 ms` 内秒出**零弹窗闪烁**；长段落或首次冷启动超过 `60 ms` 时，屏幕正下方自动浮现轻量无焦点进度胶囊（`正在识别密文…` / `正在生成自然口语…`），完成后平滑切换为转换提示；内置「试炼场」同步展示毫秒级实测耗时。
- **单键智能双工识别 & 无损保留微信 `@某人`**
  - 同一快捷键自动区分普通明文与全系 8 种编码文本；精准识别微信原生 `@昵称 `（含 `U+2005` 特殊空格）并区分邮箱地址（如 `user@company.com` 仍正常加密）。
- **零弹窗硬件加密保险箱 & 隐私剪贴板**
  - **macOS**：绑定本机硬件 `IOPlatformUUID` 经 `HKDF-SHA256` + `ChaCha20-Poly1305` 加密落盘，覆盖升级永不弹出系统钥匙串密码框。
  - **Windows**：采用当前用户 **Windows DPAPI** 包裹随机密钥 + `ChaCha20-Poly1305` 加密落盘至 `%LOCALAPPDATA%\Whisper\vault.v1.bin`。
  - 粘贴与复制操作均写入双端隐私防记录标记（阻断剪贴板历史记录与云同步），并在 **30 秒后自动清空剪贴板**。

---

## 🖥 界面预览

<table>
  <tr>
    <td width="50%" align="center">
      <strong>通用设置与双栏工作流</strong><br /><br />
      <img src="docs/assets/preview-general.png" alt="Whisper 通用设置" />
    </td>
    <td width="50%" align="center">
      <strong>多口令分组与 8 种编码风格管理</strong><br /><br />
      <img src="docs/assets/preview-groups.png" alt="Whisper 口令分组" />
    </td>
  </tr>
  <tr>
    <td colspan="2" align="center">
      <strong>内置加解密试炼场（支持自然口语预览与毫秒级耗时统计）</strong><br /><br />
      <img src="docs/assets/preview-playground.png" width="540" alt="Whisper 试炼场" />
    </td>
  </tr>
</table>

---

## 📦 下载与安装

### macOS (macOS 13.0+ Universal · Apple Silicon & Intel)
1. 前往 **[GitHub Releases 最新版本](https://github.com/luffytofo/Whisper/releases/latest)** 下载 `Whisper.dmg`（可下载 `Whisper.dmg.sha256` 执行 `shasum -a 256 -c Whisper.dmg.sha256` 校验完整性）。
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
   - **绿色便携版**：`Whisper-Windows-x64-Portable.zip`（解压单文件 `Whisper.exe` 即开即用，已内嵌 `39 KB` 冻结口语词库）
2. 由于本开源版本未购买付费 EV 代码签名证书，首次运行若遇 Windows SmartScreen 提示，点击 **「更多信息」→「仍要运行」** 即可。
3. 启动后程序静默驻留右下角系统托盘，默认全局快捷键为 `Ctrl + Shift + E`（支持在设置页自定义并开启开机自启），与 macOS 客户端 **100% 密文互通**。

---

## 🔐 密码学与自然口语编码架构（Whisper Protocol v1 & v2）

Whisper 完全遵循**柯克霍夫原则**：全部公开标准密码学算法、词库与源码透明可审计，安全性完全由密钥熵值保障。无论是紧凑密文风格（v1）还是自然口语风格（v2.3），均共享 `64 MiB Argon2id` 主密钥体系，在未知用户私密口令的前提下无法离线还原明文。

```mermaid
flowchart LR
    Pass["共享口令 / 140-bit 密钥"] --> Argon["RFC 9106 Argon2id<br/>64 MiB · t=3 · p=1"]
    Argon --> MK["32B MasterKey (内存缓存)"]

    Plain["明文文本"] --> Branch{"所选编码风格"}

    Branch -->|"v2.3 自然口语 (3 套人设)"| NComp["最优 DP 前缀压缩<br/>高频词典 + BCD 数字 + Alnum64"]
    NComp --> SIV["ChaCha20-SIV 认证加密<br/>6-bit Salt + 14-bit SIV Tag + 256-bit ChaCha20"]
    MK --> SIV
    SIV --> NStego["WSP4 单主题四拍口语流<br/>8 场景人工精选词表 · 39 KB · < 1 ms"]

    Branch -->|"v1 紧凑密文 (5 种风格)"| Compact["CompactCJK + Raw DEFLATE<br/>+ 8B 对齐随机填充"]
    Compact --> AEAD["RFC 8439 ChaCha20-Poly1305<br/>96-bit Nonce · 128-bit Tag"]
    MK --> AEAD
    AEAD --> Disguise["DisguiseCodec 紧凑编码<br/>·汉字 / 无·汉字 / 错码 / tk_ / Emoji"]
```

### 协议核心参数

| 模块 | 实现标准 | 安全与工程作用 |
| --- | --- | --- |
| **密钥派生 (KDF)** | `Argon2id` (`0x13`, `m=65536 KiB`, `t=3`, `p=1`) | 内存硬化设计，大幅抬高 GPU/ASIC 并行字典爆破成本 |
| **v2.3 口语认证加密** | `ChaCha20-SIV` (`6-bit Salt` + `14-bit HMAC-SIV` + `ChaCha20`) | 仅 `20-bit` 极简包头，且合成 Nonce 绑定明文摘要，即使短随机盐重复也零异或密钥流泄漏 |
| **v2.3 口语隐写词库** | `WSP4` (`39 KB` 冻结二进制词库，8 场景单主题四拍) | 纯可见现代汉语双字词，零隐形符、零造词、零量词错配，双端 `< 1 ms` 100% 可逆解码 |
| **v1 紧凑认证加密** | `ChaCha20-Poly1305` (`96-bit Nonce`, `128-bit Tag`, 8B 对齐填充) | 抹平极短回复字数特征，先验签再解压防篡改 |

### 不同口令级别的安全边界

| 口令类型 | 适用场景 | 安全说明 |
| --- | --- | --- |
| **「默认通用」公开口令** | 公共场合防旁人肩窥、亲友零门槛上手体验 | 源码中已公开 `whisper-public-default-v1`，**仅作防肩窥与体验，请勿用于重要个人隐私** |
| **自定口头口令** | 亲友间日常私密交流、个人隐私保护 | 受 `64 MiB Argon2id` 保护，建议采用 10 位以上混合短语避免弱口令 |
| **「随机生成高强密钥」** | 个人较高隐私保护需求、现代密码学本地实验 | 由系统 CSPRNG 生成的 `140-bit` 无偏随机密钥，离线暴力穷举在算力上不可行 |

> 📖 完整协议规范、冻结词库与跨语言测试向量见：[spec/PROTOCOL.md](./spec/PROTOCOL.md) · [spec/whisper_spoken_v2.bin](./spec/whisper_spoken_v2.bin) · [spec/vocabulary_4096.txt](./spec/vocabulary_4096.txt) · [spec/mojibake_4096.txt](./spec/mojibake_4096.txt) · [spec/emoji_256.txt](./spec/emoji_256.txt) · [spec/test_vectors.json](./spec/test_vectors.json)

---

## 🗂 仓库结构

```text
.
├── .github/workflows/
│   ├── ci.yml                # 每次 Push/PR 并行验证 macOS + Windows 9 项自测与全量打包
│   └── release.yml           # 推送 v* Tag 自动双端构建并发布 DMG + EXE + Portable
├── docs/assets/              # README 图标、演示动图/视频、流程图与深色界面预览截图
├── macos/                    # macOS 客户端（SwiftUI + AppKit + Carbon + C99 内核）
│   ├── Package.swift
│   ├── Sources/
│   │   ├── CArgon2/          # 零外部依赖便携式 C99 RFC 9106 Argon2id + BLAKE2b
│   │   ├── WhisperCore/      # ChaCha20-Poly1305 / SIV、WSP4 口语隐写、8 风格编解码与 @提及分段
│   │   ├── WhisperApp/       # 菜单栏主程序、GitHub 自动更新、硬件保险箱与隐私剪贴板
│   │   └── WhisperSelfTest/  # RFC 9106 官方向量与 9 项端到端自动化测试套件
│   ├── Resources/
│   └── scripts/              # build_app.sh / update_local.sh / build_dmg.sh
├── windows/                  # Windows 客户端（.NET 8 原生 WPF + Win32 P/Invoke）
│   ├── Whisper.sln
│   ├── Whisper.Core/         # 纯托管 Argon2id + ChaCha20-Poly1305/SIV + WSP4 口语隐写 + DPAPI
│   ├── Whisper.App/          # 系统托盘、全局热键、GitHub 自动更新、无焦点悬浮窗与隐私剪贴板
│   ├── Whisper.SelfTest/     # 9 项自动化自测套件（含 Mac ↔ Windows 确定性口语向量逐字校验）
│   └── installer/            # Inno Setup 脚本（Whisper.iss）与一键打包脚本 build_windows.ps1
├── spec/                     # 跨平台协议规范（Mac ↔ Windows 比特级互通基石）
│   ├── PROTOCOL.md
│   ├── whisper_spoken_v2.bin # 冻结的 39 KB WSP4 单主题连贯口语词库
│   ├── vocabulary_4096.txt   # 4,096 端正简体汉字词表
│   ├── mojibake_4096.txt     # 4,096 真实 UTF-8 → GBK 错码繁僻字表
│   ├── emoji_256.txt         # 256 跨端单码点常见 Emoji 词表
│   └── test_vectors.json     # 全系 8 种编码风格确定性跨端校验向量
├── LICENSE                   # GNU General Public License v3.0
└── README.md
```

---

## 🛠 本地编译与 GitHub Actions 发布

### 本地命令行编译与测试

**macOS：**
```bash
# 1. 运行全部 9 项协议、密码学与神经口语编码自测（Release 优化模式）
swift run -c release --package-path macos --disable-sandbox WhisperSelfTest

# 2. 构建并覆盖安装本机版至 /Applications/Whisper.app
./macos/scripts/update_local.sh

# 3. 构建跨芯片通用安装包 dist/Whisper.dmg（arm64 + x86_64）
UNIVERSAL=1 ./macos/scripts/build_dmg.sh
```

**Windows (PowerShell)：**
```powershell
# 1. 运行全部 9 项协议、密码学、神经口语向量与 DPAPI 保险箱自测
dotnet run --project windows/Whisper.SelfTest/Whisper.SelfTest.csproj -c Release

# 2. 一键打包单文件绿色便携版 (Portable.zip) 与安装版 (Setup.exe)
./windows/installer/build_windows.ps1
```

### GitHub Actions 自动编译与发布
- **CI 持续集成（[ci.yml](./.github/workflows/ci.yml)）**：每次推送到 `main` / `feat/**` 或提交 PR 时，自动并行在 `macos-15-intel` 与 `windows-latest` Runner 上运行全部 9 项跨端一致性测试（包括 Windows C# 对 macOS Swift 生成口语向量的逐字匹配验证）并产出全套安装包。
- **自动发布 Release（[release.yml](./.github/workflows/release.yml)）**：推送版本标签（例如执行 `git tag v2.1.0 && git push origin v2.1.0`）或在 Actions 页面手动触发，即可全自动编译发布包含双端完整产物与 SHA-256 校验文件的一体化 GitHub Release。

---

## 📄 开源协议与说明

本项目采用 **[GNU General Public License v3.0 (GPL-3.0)](./LICENSE)** 协议开源，按「现状（AS IS）」提供，不附带任何明示或默示担保。

Whisper 为纯本地离线运行的桌面工具，仅用于个人日常文本隐私保护及密码学与编码算法学习交流；请遵守所在地适用法律法规及所使用软件的用户协议，合理合法使用，因不当使用产生的后果由使用者自行承担。

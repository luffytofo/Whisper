# Whisper Protocol v1 Specification

本文档定义了 **Whisper Protocol v1** 的完整密码学与编解码规范。任何平台（macOS、Windows、Linux、移动端）只要严格按本规范实现并通过 [test_vectors.json](./test_vectors.json) 校验，即可与当前 macOS 客户端实现 **100% 比特级互通**。

---

## 1. 密码学原语与参数

| 组件 | 规范 / 参数 | 说明 |
| --- | --- | --- |
| 密钥派生 (KDF) | **RFC 9106 `Argon2id` (`0x13`)** | 内存 `m = 65536 KiB (64 MiB)`，迭代 `t = 3`，并行度 `p = 1`，输出 `32 bytes` |
| KDF 盐值 | UTF-8 `"Whisper.Protocol.v1.Argon2id.Salt"` | 共 33 字节；`secret` 与 `ad` 均为空 |
| 消息密钥扩展 | **RFC 5869 `HKDF-SHA256`** | `IKM = masterKey (32B)`，`salt = nonce (12B)`，`info = "Whisper.v1.ChaCha20Poly1305.Key"`，输出 `32B` |
| 认证加密 (AEAD) | **RFC 8439 `ChaCha20-Poly1305`** | `nonce = 12 bytes (96-bit CSPRNG)`，`tag = 16 bytes (128-bit)`，`AAD = "Whisper.v1"` |
| 外层噪声掩码 | `SHA-256(nonce \|\| "Whisper.v1.BitMask" \|\| BE32(counter))` | 对 Nonce 之后的密文、Tag 与 `10*` 填充比特流进行异或掩码 |
| 公开默认口令 | UTF-8 `"whisper-public-default-v1"` | 仅用于非敏感日常防窥/防关键词过滤；高敏会话须使用 `140-bit` 随机密钥或自定义强口令 |

> **为什么引入 Argon2id + HKDF？**
> - 每个口令组只需在本地内存缓存派生一次 `masterKey`，按全局快捷键时通过轻量 `HKDF-SHA256` 瞬间生成每条消息独立的 `messageKey`，兼顾零延迟体验与抗 GPU/ASIC 集群爆破能力。
> - `96-bit` 随机 `nonce` 将碰撞门槛提升至 $2^{48}$（约 281 万亿条同口令消息）。

---

## 2. 内层紧凑文本编码 (`CompactCJK` + Raw DEFLATE)

为彻底摆脱各操作系统原生编码表差异，所有文本按 Unicode Scalar 序列编码，不依赖 `GB18030` 等系统表：

1. **`CompactCJK` 字节规则**：
   - `0x0000...0x007F`：1 字节 `[u]`
   - `0x4E00...0x9FFF`（CJK 统一汉字）：`d = u - 0x4E00` (`0x0000...0x51FF`) → 2 字节 `[0x80 + (d >> 8), d & 0xFF]`
   - `0x3000...0x303F`（CJK 标点）：`d = 0x5200 + (u - 0x3000)` → 2 字节 `[0x80 + (d >> 8), d & 0xFF]`
   - `0xFF00...0xFFEF`（全角符号）：`d = 0x5240 + (u - 0xFF00)` → 2 字节 `[0x80 + (d >> 8), d & 0xFF]`
   - `0x2000...0x206F`（通用标点与 `\u{2005}` 等）：`d = 0x5330 + (u - 0x2000)` → 2 字节 `[0x80 + (d >> 8), d & 0xFF]`
   - 其它合法 BMP (`0x0080...0xFFFF`，不含代理区)：3 字节 `[0xE0, u >> 8, u & 0xFF]`
   - 辅助平面 (`0x10000...0x10FFFF`，Emoji/扩展汉字)：4 字节 `[0xE1, (u >> 16) & 0xFF, (u >> 8) & 0xFF, u & 0xFF]`

2. **条件压缩 (`RFC 1951 Raw DEFLATE`)**：
   - 当 `compact.count > 32` 且无包装头部的 Raw DEFLATE 压缩后字节数 `< compact.count` 时，使用压缩结果并置 `isCompressed = true`。

---

## 3. AEAD 明文块对齐填充

为消除“好/不好”等极短回复的长度侧信道特征，在送入 `ChaCha20-Poly1305` 加密前强制按 **8 字节对齐**：

```text
unpaddedLen = 1 + rawBody.count
padLen      = (8 - (unpaddedLen % 8)) % 8     // 取值 0..7
header      = (isCompressed ? 0x40 : 0x00) | padLen
plaintext   = [header (1B)] || rawBody || CSPRNG_random_bytes(padLen)
```

---

## 4. 外层紧凑编码伪装样式 (`DisguiseCodec`)

加密后得到 `SaltedBitStream`：`packet = nonce (12B) || ciphertext (8*k B) || tag (16B)`，总长按 8 字节步进（最短 `36 bytes`：`36, 44, 52, ...`）。外层支持 **5 种高信息密度编码样式**，同一口令下**发送端自选样式、接收端全自动识别并无感解码**：

### 4.1 12-bit 比特流封装（供汉字 / 乱码样式使用）
1. 将 `nonce`（96 bits）原样放在比特流最前。
2. 构造 `postBits = bits(ciphertext || tag) || [1] || [0 * padZeros]`，使总比特数为 `12` 的整数倍（`padZeros` 在 `0..11` 之间，最小总比特数 `300 bits = 25 个汉字`）。
3. 使用 `SHA-256(nonce || "Whisper.v1.BitMask" || BE32(counter))` 对 `postBits` 逐位异或掩码，消除尾部填充比特的统计指纹。
4. 每 `12 bits`（高比特在前 `0..4095`）映射为 [vocabulary_4096.txt](./vocabulary_4096.txt) 中对应下标的单个端正全宽汉字。

### 4.2 字节流掩码封装（供 `tk_` Token / Emoji 样式使用）
1. 计算 `maskedTail = (ciphertext || tag) XOR publicMaskStream(nonce, ctAndTagLen)`。
2. 得到等长随机化字节序列 `raw = nonce (12B) || maskedTail`，长度恒为 `8 * fullBlocks + 4`（最短 `36 bytes`，即 `4 × 8B + 4B`）。

### 4.3 五种紧凑伪装样式

1. **`hanzi_dot`（纯汉字 · 经典标记，默认）**：
   - `·`（`U+00B7`）+ 12-bit 汉字串（最短 **26 字**）。
2. **`hanzi_stealth`（纯汉字 · 隐蔽无前缀）**：
   - 无 `·` 前缀的纯 12-bit 汉字串（最短 **25 字**，规避固定前缀正则特征审查）。
3. **`mojibake`（仿真乱码 · 真实 `UTF-8 → GBK` 损坏风）**：
   - 采用独立冻结的 4,096 真实 `UTF-8 → GBK` 错码繁僻字表 [mojibake_4096.txt](./mojibake_4096.txt)（12 bits/字，与 [vocabulary_4096.txt](./vocabulary_4096.txt) 及 `{锘, 锟, 斤, 拷}` 100% 零交集）。
   - 以 `"锘\u{FFFD}"`（`U+9518` + `U+FFFD`）开头，按确定性间隔 `gap = 3 + (nonce[stepIdx % 12] % 3)`（每 `3~5` 字）在内部穿插单/双 `U+FFFD`（`((nonce[stepIdx % 12] >> 3) & 1) == 1` 时为双 `U+FFFD`），并在第 `1 + (nonce[10] % 3)` 个间隔处插入一次经典 `"\u{FFFD}锟斤拷\u{FFFD}\u{FFFD}"`，末尾追加 `1~2` 个 `U+FFFD`（最短约 **38~43 字**）。
   - 解码器剥离全部 `{U+FFFD, 锘, 锟, 斤, 拷}` 后按 [mojibake_4096.txt](./mojibake_4096.txt) 无损还原 12-bit 比特流（即使漏选开头 `锘` 或末尾 `U+FFFD` 仍可正常解密）。
4. **`tech_token`（技术参数 · `tk_` Token 风）**：
   - 构造 `raw` 字节流后，输出前缀 `"tk_"` + 确定性 Base62（`0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz`）：
     - 前 `fullBlocks` 组每组 8 字节按大端 `UInt64` 编码为定长 **11** 位 Base62（$62^{11} > 2^{64}$）。
     - 末尾 4 字节按大端 `UInt32` 编码为定长 **6** 位 Base62（$62^6 > 2^{32}$）。
   - 仅含 `[A-Za-z0-9_]`（无连字符 `-`），微信中**双击即可一次性整段全选**，最短 **53 个半角字符**（视觉宽度相当于约 26 个汉字）。
5. **`emoji`（日常表情串 · Emoji 256）**：
   - 将 `raw` 的每个字节 `0..255` 一对一映射为 [emoji_256.txt](./emoji_256.txt) 中对应下标的单个标准单码点 Emoji（最短 **36 个 Emoji**，零膨胀）。

### 4.4 接收端统一自动识别
解码器在保留微信 `@Nickname` 分段后，按以下优先级自动识别并交付 `Poly1305` 128-bit Tag 验签：
1. `·` / `・` / `•` / `∙` / `⋅` 开头 → 经典标记汉字流。
2. 含 `U+FFFD`、以 `U+9518`（`锘`）开头，或全由 [mojibake_4096.txt](./mojibake_4096.txt) 与 `{锘, 锟, 斤, 拷, U+FFFD}` 组成 → 剥离装饰字符后按 12-bit 乱码表还原。
3. `tk_` 开头 + 合法 Base62 块长（`>= 50` 且 `(len - 6) % 11 == 0`）→ Base62 还原 `raw`。
4. 全部非空白码点均属于 `emoji_256.txt`（长度 `>= 36` 且 `(len - 28) % 8 == 0`）→ 256 表情映射还原 `raw`。
5. 全部非空白码点均属于 `vocabulary_4096.txt`（长度 `>= 25`）→ 隐蔽无前缀汉字候选，依次尝试本地口令组验签；若全部口令不匹配则回落为普通明文（不误报拦截）。

---

## 5. 跨平台测试向量

新平台实现完成后，必须通过 [test_vectors.json](./test_vectors.json) 中全部用例（含 5 种编码样式产物）的端到端校验，并运行 RFC 9106 Section 5.3 官方 Argon2id 测试向量。

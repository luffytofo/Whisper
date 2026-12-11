# Whisper Protocol v1 & v2 Specification

本文档定义了 **Whisper Protocol v1 & v2** 的完整密码学与编解码规范。任何平台（macOS、Windows、Linux、移动端）只要严格按本规范实现并通过 [test_vectors.json](./test_vectors.json) 校验，即可在 **全系 8 种编码风格** 下实现 **100% 比特级互通**。

---

## 1. 共享密钥派生体系 (`Argon2id` + `HKDF-SHA256`)

所有编码风格（v1 紧凑密文风格与 v2 自然口语风格）共享同一套内存硬化主密钥派生层：

| 组件 | 规范 / 参数 | 说明 |
| --- | --- | --- |
| 密钥派生 (KDF) | **RFC 9106 `Argon2id` (`0x13`)** | 内存 `m = 65536 KiB (64 MiB)`，迭代 `t = 3`，并行度 `p = 1`，输出 `32 bytes` (`masterKey`) |
| KDF 盐值 | UTF-8 `"Whisper.Protocol.v1.Argon2id.Salt"` | 共 33 字节；`secret` 与 `ad` 均为空 |
| 公开默认口令 | UTF-8 `"whisper-public-default-v1"` | 仅用于日常防旁人肩窥与上手体验；个人私密会话须使用 `140-bit` 随机密钥（`wsp-XXXXXXX-...`）或自定义强口令 |

> **为什么采用 Argon2id + HKDF 分层架构？**
> - 每个口令分组只需在本地内存缓存派生一次 `masterKey`，按全局快捷键时通过轻量 `HKDF-SHA256` 派生单条消息子密钥，兼顾毫秒级交互响应与高强度离线抗爆破能力。

---

## 2. Whisper Protocol v2：对称神经算术压缩 + `ChaCha20-SIV` + 自然口语编码

Whisper v2 引入冻结权重的端侧纯整数微型语言模型 **`TinyChatLM`（[whisper_talk_v1.bin](./whisper_talk_v1.bin)，`WTLM` v1 格式，约 `5.57 MiB`）**，在不降低 `64 MiB Argon2id` + `256-bit ChaCha20` 密码学强度的前提下，实现短句精简、长文近似等长的自然口语文本编码（支持 3 套人设风格：`spoken_life`、`spoken_tech`、`spoken_bro`）。

### 2.1 零浮点纯整数 Transformer 内核 (`WTLM v1`)

为彻底消除不同 CPU 架构（Apple Silicon `ARM64` vs Intel/AMD `x86_64`）与不同运行时（C99 vs .NET 8 C#）在浮点融合乘加（FMA）及超越函数上的舍入分叉，`WTLM v1` **全链路禁止任何 `float` / `double` 运算**：

1. **模型结构**：`V = 4096`（`0..2` 控制符，`3` `<COMPRESS>`，`4..6` 三套口语人设符，`8..263` UTF-8 原始字节回退，`264..4095` 常用汉字与口语标点直接码点），`D = 256`，`H = 4`（`head_dim = 64`），`L = 6` 层，`FF = 640`（SwiGLU），`max_seq_len = 1024`，输入/输出词嵌入权重共享。
2. **定点精度与查表**：
   - 激活值统一采用 `Q7`（`int16_t`，裁剪区间 `[-8192, 8192]` / 残差流 `[-16384, 16384]`）；
   - 线性层与词嵌入权重采用逐行对称 `Int8`（`[-127, 127]`）配合 `Q23` `int32_t` 行缩放因子：
     `y_q7 = clamp_i16(((int64_t)dot_i32 * (int64_t)scale_q23) >> 23, -8192, 8192)`；
   - `RMSNorm` 使用纯整数 64 位位运算平方根 `isqrt64((mean_sq + 1) << 14)`；
   - `RoPE` 旋转位置编码、`SiLU` 激活与 `exp` 指数权重均直接读取模型文件内置的冻结定点查找表（`Q14` / `Q7` / `Q15`）。

### 2.2 正向：神经算术压缩 (`[<BOS>, <COMPRESS>]`)

1. 将任意 UTF-8 明文贪心切分为 `DirectChar`（`264..4095`）或 `ByteFallback`（`8 + byte`）序列，末尾附加 `<EOS> (2)`。
2. 以 `[<BOS>, <COMPRESS>]` 预热模型，每步将有效 Token 的 `Q15` 指数权重整数归一化至总频数 $2^{20} = 1,048,576$（保底频数 `1`），通过 **48-bit Witten-Neal-Cleary 整数算术编码** 压缩为紧凑字节流 `compressedPlaintext`（日常中文约 `2.0 ~ 3.5 bits/字`）。

### 2.3 中间层：抗随机盐碰撞认证加密 (`ChaCha20-SIV`)

为将认证与头部开销压缩至极致（`9 ~ 10 bytes`）且确保 `16-bit` 短随机盐重复时**绝不发生流密码异或密钥流复用泄漏**：

1. 生成 `16-bit` 随机盐 `saltData`（2 字节大端 `salt16`）。
2. **48-bit SIV 合成认证标签 (`sivTag48`, 6 bytes)**：
   - `macKey = HKDF-SHA256(IKM = masterKey, salt = "Whisper.v2.SpokenSIV.Salt", info = "Whisper.v2.SpokenSIV.MacKey", L = 32)`
   - `sivTag48 = HMAC-SHA256(macKey, [uint8(personaToken)] || saltData || compressedPlaintext)[0..6]`
3. **合成密钥与 Nonce 流加密**：
   - `derived44 = HKDF-SHA256(IKM = masterKey, salt = saltData || sivTag48, info = "Whisper.v2.SpokenSIV.EncKeyNonce", L = 44)`
   - 取 `encKey = derived44[0..32]`，`nonce = derived44[32..44]`，执行标准 **RFC 8439 `ChaCha20`**（起始块计数器 `1`）异或加密 `compressedPlaintext` 得到等长 `ciphertext`。
4. **紧凑变长掩码包头（`3` 或 `4` 字节）**：
   - 令 `rawPayloadLen = 6 + ciphertext.count`（取值 `7 .. 4096`），由 `salt16` 经 SplitMix64 派生公开掩码 `mask16 = LengthMask16(salt16)`（`maskHi = mask16 >> 8`，`maskLo = mask16 & 0xFF`）。
   - 当 `rawPayloadLen <= 127`（覆盖绝大多数日常短句与百字段落）：包头仅 **3 字节** `saltData (2B) || ((uint8(rawPayloadLen) & 0x7F) ^ maskHi)`。
   - 当 `128 <= rawPayloadLen <= 4096`：包头为 **4 字节** `saltData (2B) || ((0x80 | uint8(rawPayloadLen >> 8)) ^ maskHi) || (uint8(rawPayloadLen & 0xFF) ^ maskLo)`。
   - 完整 SIV 数据包 `sivPacket = header (3B/4B) || sivTag48 (6B) || ciphertext`。

### 2.4 反向：Settled-Bit 口语区间编码、多核分片并行与流式验签还原 (`[<BOS>, <P_PERSONA>]`)

1. **确定性多核分片（长文加速与无滚动截断）**：
   - 当明文 UTF-8 长度 `<= 84` 字节时，作为单个无句号（`U+3002`）口语块编码。
   - 当明文 UTF-8 长度 `> 84` 字节时，按 UTF-8 码点与标点边界确定性切分为约 `66` 字节的子句块（第 `i` 块子盐与尾部种子由 `SHA-256(BE16(baseSalt16) || baseTailSeed16 || LE32(i))` 派生），在多核 CPU 上并行独立执行压缩、SIV 封装与口语生成，块间以 `。`（`U+3002`，口语词表内保留禁用、句尾不带 `。`）拼接并按序流式输出。
2. 以 `[<BOS>, personaToken]`（`4` 日常亲友 / `5` 职场技术 / `6` 兄弟闲聊）驱动同一纯整数模型（4 行寄存器分块 ARM NEON / x86 AVX2 SIMD 内核，零浮点运算）。
3. 每步对候选口语字符施加对称反重复约束（连字阻断 + 5-gram 精确阻断 + 近 24 字软频次惩罚），通过单趟 Top-20 阈值筛选（按 `(logit DESC, tokenId ASC)` 严格全序排列，`raw_diff >= -352`），截取语法相干核（`top-p = 97%`，总频数归一化至 $2^{16} = 65,536$）。
4. 使用 **48-bit 区间解码器** 将均匀随机的 `sivPacket` 比特流（耗尽后由 `SplitMix64(tailSeed16, salt16)` 补充尾部比特）映射为口语 Token 序列；**仅当 48-bit 编码器区间高位收敛（Settled Bits）真正达到 `targetBits` 后**，才在自然分句边界动态开放 `<EOS>` 权重，确保口语平滑收束且接收端 100% 精确还原全部数据包比特。
5. **接收端单人设早停与多核流式还原**：接收端先按 `。` 切分并执行 `O(N)` 词表与标点合法性快筛（首尾或连续 `。` 直接 `O(1)` 排除）；在首块上按人设逐一解码并立即遍历本地口令分组校验 `sivTag48`（误判率 $2^{-48} \approx 3.55 \times 10^{-15}$），**一旦命中即锁定该人设与口令（零多余人设推理）**，随即在多核 CPU 上并行解码剩余分块并按序流式输出还原文本。

---

## 3. Whisper Protocol v1：五种高密度紧凑编码风格 (`DisguiseCodec`)

### 3.1 消息密钥与 `CompactCJK` 内层封装
1. **消息子密钥**：`HKDF-SHA256(IKM = masterKey, salt = nonce (12B), info = "Whisper.v1.ChaCha20Poly1305.Key", L = 32)`。
2. **`CompactCJK` + 条件 `RFC 1951 Raw DEFLATE`**：将 Unicode Scalar 序列紧凑编码（CJK 汉字与常用标点固定 2 字节，长度 `> 32B` 且压缩有益时启用 Raw DEFLATE），并按 **8 字节对齐** 追加随机填充后交由 **RFC 8439 `ChaCha20-Poly1305`**（`AAD = "Whisper.v1"`，`128-bit Tag`）认证加密。
3. 外层使用 `SHA-256(nonce || "Whisper.v1.BitMask" || BE32(counter))` 对 Nonce 之后的密文、Tag 与填充位进行异或掩码。

### 3.2 五种紧凑编码风格
1. **`hanzi_dot`（纯汉字 · 经典标记）**：`·`（`U+00B7`）+ [vocabulary_4096.txt](./vocabulary_4096.txt) 12-bit 汉字串（最短 **26 字**）。
2. **`hanzi_stealth`（纯汉字 · 极简无前缀）**：省略 `·` 的纯 12-bit 汉字串（最短 **25 字**）。
3. **`mojibake`（乱码风格 · `U+FFFD`）**：采用与 `vocabulary_4096.txt` 零交集的独立 4,096 错码字表 [mojibake_4096.txt](./mojibake_4096.txt)，按确定性间隔穿插 `锘`、`锟斤拷` 与 `U+FFFD`。
4. **`tech_token`（技术参数 · `tk_` 字符串）**：`"tk_"` + 确定性分块 Base62（仅含 `[A-Za-z0-9_]`，双击整段全选，最短 **53 字符**）。
5. **`emoji`（趣味表情 · Emoji 256）**：每字节映射为 [emoji_256.txt](./emoji_256.txt) 中单个单码点常见 Emoji（最短 **36 个**）。

---

## 4. 接收端全系 8 种风格统一自动识别

解码器在无损剥离并保留微信 `@Nickname` 分段后，按以下顺序自动识别（**收发双方即使配置了不同编码风格亦可 100% 自动互通**）：
1. 显式结构特征（`·` 前缀汉字、`锘 / 锟斤拷 / U+FFFD` 错码表、`tk_` Base62 串、`Emoji-256` 串）→ `ChaCha20-Poly1305` 128-bit Tag 验签还原。
2. 无前缀纯汉字候选（全属于 `vocabulary_4096.txt` 且长度 `>= 25`）→ 尝试 `ChaCha20-Poly1305` 多口令验签；若不匹配则继续尝试 v2 口语验签。
3. 自然口语候选（通过 `WTLM v1` 口语字符集与标点规则快筛）→ 提取候选 SIV 数据包并遍历本地口令验证 `48-bit SIV Tag`；若全部口令均不匹配则安全回落为普通明文（进入发送加密流程，绝不误报拦截）。

---

## 5. 跨平台一致性测试向量

任何平台实现均须完整通过：
- RFC 9106 Section 5.3 官方 `Argon2id` 测试向量；
- [test_vectors.json](./test_vectors.json) 中全部 **8 种编码风格**（含 `spokenLife`、`spokenTech`、`spokenBro` 确定性神经口语向量）的逐字符精确匹配校验。

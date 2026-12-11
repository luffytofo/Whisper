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

## 2. Whisper Protocol v2.3：高频词典压缩 + 紧凑 `ChaCha20-SIV` + 单主题连贯口语 (`WSP4`)

Whisper v2.3 采用冻结词库资产 **[whisper_spoken_v2.bin](./whisper_spoken_v2.bin)（`WSP4` 格式，仅约 `39 KiB`）**，在不降低 `64 MiB Argon2id` + `256-bit ChaCha20` 密码学抗破解强度的前提下，实现全平台纯可见汉字（`0` 零宽/控制符）、`< 1 ms` 瞬时响应、无量词错配、单主题四拍连贯的现代日常口语编码（支持 3 套人设风格：`spoken_life`、`spoken_tech`、`spoken_bro`）。

### 2.1 正向：自定界动态规划前缀压缩 (`DP Optimal Prefix Compressor`)

按最小比特路径将任意 UTF-8 明文无损切分为以下自定界前缀码，末尾以 7-bit `<EOS> (1111111)` 结束（无需独立长度字节）：
- `00 + 6b` (`8b`)：`TOP64` 高频中文功能字与标点；
- `01 + 7b` (`9b`)：`T0` 128 个极高频聊天短语；
- `10 + 11b` (`13b`)：`T1` 2,048 个通用现代汉语高频词；
- `110 + 9b` (`12b`)：`T2` 512 个常用汉字；
- `1110 + 12b` (`16b`)：`T3` 全量 4,096 汉字（[vocabulary_4096.txt](./vocabulary_4096.txt)）；
- `11110 + 4b + BCD`：纯数字串（1..16 位，`~3.4 bit/位`）；
- `111110 + 4b + 6b*L`：ASCII 字母数字串（`6 bit/字符`）；
- `1111110 + 2b + 8b*nb`：通用原始 UTF-8 字符回退（支持任意 Emoji 与多语言 Unicode）。

### 2.2 中间层：20-bit 紧凑抗盐碰撞认证加密 (`ChaCha20-SIV`)

1. 生成 `6-bit` 随机盐 `salt6`（同句具备 64 种随机口语变化）。
2. **14-bit SIV 合成认证标签 (`siv14`)**：
   - `macKey = HKDF-SHA256(IKM = masterKey, salt = "Whisper.v2.SpokenSIV.Salt", info = "Whisper.v2.SpokenSIV.MacKey", L = 32)`
   - `siv14 = BE16(HMAC-SHA256(macKey, [uint8(personaToken), salt6] || plaintextUTF8)[0..2]) & 0x3FFF`
   - `maskedSalt6 = salt6 ^ (siv14 & 0x3F)`（用 `siv14` 混淆盐值，使输出首词均匀随机分布）。
3. **合成密钥与 Nonce 流加密**：
   - `derived44 = HKDF-SHA256(IKM = masterKey, salt = [salt6, siv14_hi, siv14_lo], info = "Whisper.v2.SpokenSIV20.EncKeyNonce", L = 44)`
   - 以 `encKey = derived44[0..32]`、`nonce = derived44[32..44]` 执行标准 **RFC 8439 `ChaCha20`** 生成等长密钥流，与压缩比特流逐位异或得到 `ctBits`。
   - 完整密文比特流：`siv14 (14b) || maskedSalt6 (6b) || ctBits`。

### 2.3 反向：8 场景单主题四拍连贯口语流 (`70 bits / 26 字`)

- 词表由人工精选的 **100% 真实日常现代汉语词** 构成（零造词、零量词错配），每段固定围绕 8 大日常场景之一（水果零食 / 咖啡茶饮 / 正餐面食 / 居家整理 / 快递日用 / 职场技术 / 影视听读 / 运动出游）按四拍自然展开：
  - **第一拍（起因，6 字 = 22b）**：`时间/人称(7b) + 场景动词(5b) + 全局互不相交场景名词(7b + 3b场景)`；
  - **第二拍（感受，6 字 = 16b + 1b分隔）**：`场景引导(4b) + 程度副词(3b) + 纯形容词(6b) + 语气词(3b)`；
  - **第三拍（顺带，6 字 = 15b + 1b分隔）**：`顺带连接(4b) + 同域动词(5b) + 同域小物(6b)`；
  - **第四拍（收尾，5 字 = 14b + 1b分隔）**：`收尾引导(5b) + 自然收尾动作(6b) + 语气词(3b)`。
- 接收端执行 `O(N)` 词表反查提取比特流，按首选人设早停遍历本地口令分组解密解压，并校验 `14-bit SIV` 与合法 UTF-8 文本；全部不匹配时安全回落为普通明文。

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

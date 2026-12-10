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

## 4. 汉字词表映射与比特流封装

加密后得到 `packet = nonce (12B) || ciphertext (N*8 B) || tag (16B)`，最小总长 `36 bytes`：

1. 将 `nonce`（96 bits）原样放在比特流最前。
2. 构造 `postBits = bits(ciphertext || tag) || [1] || [0 * padZeros]`，使总比特数为 `12` 的整数倍（`padZeros` 在 `0..11` 之间，最小总比特数 `300 bits = 25 个汉字`）。
3. 使用 `SHA-256(nonce || "Whisper.v1.BitMask" || BE32(counter))` 对 `postBits` 逐位异或掩码，消除尾部填充比特的统计指纹。
4. 每 `12 bits`（高比特在前 `0..4095`）映射为 [vocabulary_4096.txt](./vocabulary_4096.txt) 中对应下标的单个端正全宽汉字。
5. 输出格式：
   - **标准模式**：前加 `·`（`U+00B7`），如 `·<汉字串>`。
   - **无特征隐蔽模式**：不加 `·`，直接输出纯汉字串 `<汉字串>`。接收端始终同时支持自动识别两种格式（跳过至少 25 个汉字以上的合法块后以 Poly1305 128-bit Tag 进行无歧义验证）。

---

## 5. 跨平台测试向量

新平台实现完成后，必须通过 [test_vectors.json](./test_vectors.json) 中全部用例的端到端校验，并运行 RFC 9106 Section 5.3 官方 Argon2id 测试向量。

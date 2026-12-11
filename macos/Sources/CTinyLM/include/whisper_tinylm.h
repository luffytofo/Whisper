#ifndef WHISPER_TINYLM_H
#define WHISPER_TINYLM_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/// Persona token IDs matching the frozen WTLM v1 vocabulary:
///   0 = <PAD>, 1 = <BOS>, 2 = <EOS>, 3 = <COMPRESS>,
///   4 = <P_LIFE> (日常亲友), 5 = <P_TECH> (职场技术), 6 = <P_BRO> (兄弟吹水), 7 = <P_BIZ>
#define WHISPER_TLM_TOK_PAD       0
#define WHISPER_TLM_TOK_BOS       1
#define WHISPER_TLM_TOK_EOS       2
#define WHISPER_TLM_TOK_COMPRESS  3
#define WHISPER_TLM_TOK_P_LIFE    4
#define WHISPER_TLM_TOK_P_TECH    5
#define WHISPER_TLM_TOK_P_BRO     6
#define WHISPER_TLM_TOK_P_BIZ     7
#define WHISPER_TLM_BYTE_OFFSET   8
#define WHISPER_TLM_DIRECT_START  264

typedef struct whisper_tinylm whisper_tinylm_t;

/// Streaming callback invoked with valid UTF-8 delta slices as tokens are generated/decoded.
typedef void (*whisper_tinylm_stream_cb)(
    const uint8_t *utf8_delta,
    size_t delta_len,
    void *user_data
);

/// Loads a frozen WTLM v1 integer model from a file path.
/// Returns NULL if the file does not exist or fails header/size validation.
whisper_tinylm_t *whisper_tinylm_load_file(const char *path);

/// Loads a frozen WTLM v1 integer model by copying from an in-memory buffer.
/// Returns NULL if validation fails.
whisper_tinylm_t *whisper_tinylm_load_memory(const uint8_t *data, size_t size);

/// Releases all memory owned by `model`.
void whisper_tinylm_free(whisper_tinylm_t *model);

/// Fast O(N) structural check (no neural forward pass):
/// Returns 1 if `utf8_text` consists solely of valid spoken cover tokens,
/// has no leading/trailing/consecutive ASCII spaces, and has >= 8 characters; else 0.
int whisper_tinylm_is_plausible_spoken(
    const whisper_tinylm_t *model,
    const uint8_t *utf8_text,
    size_t text_len
);

/// Compresses arbitrary UTF-8 plaintext using forward neural arithmetic coding
/// conditioned on [<BOS>, <COMPRESS>].
/// Returns compressed byte count (> 0) on success, or < 0 on error/overflow.
int whisper_tinylm_compress(
    const whisper_tinylm_t *model,
    const uint8_t *utf8_in,
    size_t in_len,
    uint8_t *out_buf,
    size_t out_cap
);

/// Decompresses a neural-compressed buffer back into exact UTF-8 plaintext.
/// Returns UTF-8 byte count (>= 0) on success, or < 0 on error/corruption.
int whisper_tinylm_decompress(
    const whisper_tinylm_t *model,
    const uint8_t *comp_in,
    size_t comp_len,
    uint8_t *utf8_out,
    size_t out_cap
);

/// Decompresses a neural-compressed buffer while streaming valid UTF-8 chunks via `on_delta` (if non-NULL).
int whisper_tinylm_decompress_stream(
    const whisper_tinylm_t *model,
    const uint8_t *comp_in,
    size_t comp_len,
    uint8_t *utf8_out,
    size_t out_cap,
    whisper_tinylm_stream_cb on_delta,
    void *user_data
);

/// Encodes a framed SIV packet (`salt16[2] || masked_len16[2] || payload[payload_len]`,
/// where `payload_len >= 6` and `total packet_len == 4 + payload_len`) into natural
/// persona-conditioned spoken UTF-8 text via settled-bit zero-distortion range steganography.
/// `persona_token` must be one of WHISPER_TLM_TOK_P_LIFE / P_TECH / P_BRO (4..6).
/// `tail_seed` (16 bytes) seeds the deterministic post-payload tail bitstream until <EOS>.
/// Returns UTF-8 byte length (> 0) on success, or < 0 on error.
int whisper_tinylm_encode_spoken(
    const whisper_tinylm_t *model,
    int persona_token,
    const uint8_t *siv_packet,
    size_t packet_len,
    uint16_t raw_payload_len,
    const uint8_t *tail_seed16,
    uint8_t *utf8_out,
    size_t out_cap
);

/// Same as `whisper_tinylm_encode_spoken`, invoking `on_delta` (if non-NULL) incrementally as clauses/tokens generate.
int whisper_tinylm_encode_spoken_stream(
    const whisper_tinylm_t *model,
    int persona_token,
    const uint8_t *siv_packet,
    size_t packet_len,
    uint16_t raw_payload_len,
    const uint8_t *tail_seed16,
    uint8_t *utf8_out,
    size_t out_cap,
    whisper_tinylm_stream_cb on_delta,
    void *user_data
);

/// Extracts the exact framed SIV packet (`4 + payload_len` bytes) from spoken UTF-8 text
/// under a candidate `persona_token` (4..6).
/// `unmask_key16` is XORed with bytes [2..3] of the settled stream to recover `payload_len`:
/// pass `unmask_key16_fn(salt16)` via deterministic SHA-like integer mixing built into protocol
/// (computed internally from `salt16` so caller needs no secret key at extraction time!).
/// Returns total extracted packet byte length (`4 + payload_len`) on success, or < 0 if
/// `utf8_spoken` is not valid under `persona_token`.
int whisper_tinylm_decode_spoken(
    const whisper_tinylm_t *model,
    int persona_token,
    const uint8_t *utf8_spoken,
    size_t spoken_len,
    uint8_t *packet_out,
    size_t out_cap
);

/// Computes the deterministic 16-bit public length mask from `salt16` (big-endian uint16).
uint16_t whisper_tinylm_length_mask16(uint16_t salt16);

#ifdef __cplusplus
}
#endif

#endif

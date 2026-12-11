#include "whisper_tinylm.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* =========================================================================
 * WTLM v1 Pure-Integer Fixed-Point Transformer + Settled-Bit Range Stego
 * Zero floating-point operations anywhere in this file: guaranteed 100%
 * bit-identical across Apple Silicon ARM64, Intel/AMD x86_64, and C# port.
 * ========================================================================= */

#define WTLM_MAGIC_0 'W'
#define WTLM_MAGIC_1 'T'
#define WTLM_MAGIC_2 'L'
#define WTLM_MAGIC_3 'M'
#define WTLM_VERSION 1u

#define WTLM_MAX_VOCAB      4096
#define WTLM_MAX_D_MODEL    256
#define WTLM_MAX_HEADS      4
#define WTLM_HEAD_DIM       64
#define WTLM_MAX_LAYERS     8
#define WTLM_MAX_DFF        768
#define WTLM_MAX_SEQ        1024

#define WTLM_SILU_HALF      8192
#define WTLM_SILU_LEN       16385   /* [-8192 .. +8192] in Q7 (-64.0 .. +64.0) */
#define WTLM_EXP_MAX_DELTA  4096
#define WTLM_EXP_LEN        4097    /* [-4096 .. 0] in Q7 (-32.0 .. 0.0) -> Q15 [1 .. 32768] */

#define WTLM_HASH_SIZE      8192    /* power-of-2 open addressing table for scalar -> token */

/* 48-bit Witten-Neal-Cleary exact integer arithmetic coder constants */
#define WNC_TOP_MASK        0xFFFFFFFFFFFFULL
#define WNC_HALF            (1ULL << 47)
#define WNC_QUARTER         (1ULL << 46)
#define WNC_THREE_QUARTER   (3ULL << 46)

#define COMP_TOTAL_BITS     20
#define COMP_TOTAL_FREQ     (1u << COMP_TOTAL_BITS)   /* 1,048,576 */

#define STEGO_TOTAL_BITS    16
#define STEGO_TOTAL_FREQ    (1u << STEGO_TOTAL_BITS)  /* 65,536 */
#define STEGO_MAX_KEEP      96
#define STEGO_TOP_P_PCT     92u

typedef struct {
    int16_t *rms_att_w;      /* [d_model] Q7 */
    int16_t *rms_ffn_w;      /* [d_model] Q7 */

    int8_t  *wq;             /* [d_model * d_model] */
    int32_t *wq_scale;       /* [d_model] Q23 */
    int8_t  *wk;             /* [d_model * d_model] */
    int32_t *wk_scale;       /* [d_model] Q23 */
    int8_t  *wv;             /* [d_model * d_model] */
    int32_t *wv_scale;       /* [d_model] Q23 */
    int8_t  *wo;             /* [d_model * d_model] */
    int32_t *wo_scale;       /* [d_model] Q23 */

    int8_t  *w_gate;         /* [d_ff * d_model] */
    int32_t *w_gate_scale;   /* [d_ff] Q23 */
    int8_t  *w_up;           /* [d_ff * d_model] */
    int32_t *w_up_scale;     /* [d_ff] Q23 */
    int8_t  *w_down;         /* [d_model * d_ff] */
    int32_t *w_down_scale;   /* [d_model] Q23 */
} wtlm_layer_t;

struct whisper_tinylm {
    uint32_t vocab_size;
    uint32_t d_model;
    uint32_t n_heads;
    uint32_t head_dim;
    uint32_t n_layers;
    uint32_t d_ff;
    uint32_t max_seq_len;
    uint32_t direct_char_start;
    uint32_t space_token_id;

    uint8_t *owned_blob;
    size_t   blob_size;

    uint32_t token_scalars[WTLM_MAX_VOCAB];
    uint32_t hash_keys[WTLM_HASH_SIZE];
    uint16_t hash_vals[WTLM_HASH_SIZE];

    const int16_t  *rope_cos_q14; /* [max_seq_len * (head_dim/2)] */
    const int16_t  *rope_sin_q14; /* [max_seq_len * (head_dim/2)] */
    const int16_t  *silu_lut_q7;  /* [16385] */
    const uint16_t *exp_lut_q15;  /* [4097] */

    const int8_t   *tok_emb_w;    /* [vocab_size * d_model] */
    const int32_t  *tok_emb_scale;/* [vocab_size] Q23 */
    const int16_t  *final_rms_w;  /* [d_model] Q7 */

    wtlm_layer_t layers[WTLM_MAX_LAYERS];
};

typedef struct {
    uint32_t pos;
    int16_t *k_cache; /* [n_layers * max_seq_len * d_model] */
    int16_t *v_cache; /* [n_layers * max_seq_len * d_model] */
    int16_t  x[WTLM_MAX_D_MODEL];
    int16_t  xb[WTLM_MAX_D_MODEL];
    int16_t  q[WTLM_MAX_D_MODEL];
    int16_t  k[WTLM_MAX_D_MODEL];
    int16_t  v[WTLM_MAX_D_MODEL];
    int16_t  att_out[WTLM_MAX_D_MODEL];
    int16_t  gate[WTLM_MAX_DFF];
    int16_t  up[WTLM_MAX_DFF];
    int32_t  scores[WTLM_MAX_SEQ];
    uint32_t weights[WTLM_MAX_SEQ];
} wtlm_ctx_t;

/* ---- Endian-safe readers ---- */

static uint32_t rd_u32_le(const uint8_t *p) {
    return (uint32_t)p[0]
         | ((uint32_t)p[1] << 8)
         | ((uint32_t)p[2] << 16)
         | ((uint32_t)p[3] << 24);
}

static int16_t clamp_i16(int32_t v, int32_t lo, int32_t hi) {
    if (v < lo) return (int16_t)lo;
    if (v > hi) return (int16_t)hi;
    return (int16_t)v;
}

static int32_t clamp_i32(int32_t v, int32_t lo, int32_t hi) {
    if (v < lo) return lo;
    if (v > hi) return hi;
    return v;
}

/* Exact floor(sqrt(n)) for uint64_t, zero floating-point */
static uint64_t isqrt64(uint64_t n) {
    if (n == 0) return 0;
    uint64_t res = 0;
    uint64_t bit = 1ULL << 62;
    while (bit > n) {
        bit >>= 2;
    }
    while (bit != 0) {
        if (n >= res + bit) {
            n -= res + bit;
            res = (res >> 1) + bit;
        } else {
            res >>= 1;
        }
        bit >>= 2;
    }
    return res;
}

/* Deterministic 16-bit public length mask derived solely from salt16 */
uint16_t whisper_tinylm_length_mask16(uint16_t salt16) {
    uint64_t z = ((uint64_t)salt16 ^ 0x57544C4D53495631ULL) + 0x9E3779B97F4A7C15ULL;
    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ULL;
    z = (z ^ (z >> 27)) * 0x94D049BB133111EBULL;
    z = z ^ (z >> 31);
    return (uint16_t)(z & 0xFFFFu);
}

/* Deterministic SplitMix64 PRNG for post-payload tail padding bits */
typedef struct {
    uint64_t s0;
    uint64_t s1;
    uint64_t cur_word;
    int      bits_left;
} wtlm_tail_prng_t;

static uint64_t splitmix64_step(uint64_t *state) {
    uint64_t z = (*state += 0x9E3779B97F4A7C15ULL);
    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ULL;
    z = (z ^ (z >> 27)) * 0x94D049BB133111EBULL;
    return z ^ (z >> 31);
}

static void tail_prng_init(wtlm_tail_prng_t *rng, const uint8_t *seed16, uint16_t salt16) {
    uint64_t a = 0, b = 0;
    if (seed16 != NULL) {
        for (int i = 0; i < 8; i++) a = (a << 8) | (uint64_t)seed16[i];
        for (int i = 8; i < 16; i++) b = (b << 8) | (uint64_t)seed16[i];
    } else {
        a = (uint64_t)salt16 * 0x517CC1B727220A95ULL;
        b = ~a;
    }
    rng->s0 = a ^ ((uint64_t)salt16 << 32) ^ 0x5768697370657232ULL;
    rng->s1 = b ^ 0x446973636F705631ULL;
    (void)splitmix64_step(&rng->s0);
    rng->cur_word = 0;
    rng->bits_left = 0;
}

static uint8_t tail_prng_next_bit(wtlm_tail_prng_t *rng) {
    if (rng->bits_left <= 0) {
        rng->cur_word = splitmix64_step(&rng->s0) ^ splitmix64_step(&rng->s1);
        rng->bits_left = 64;
    }
    rng->bits_left--;
    return (uint8_t)((rng->cur_word >> rng->bits_left) & 1ULL);
}

/* ---- Hash table for O(1) Unicode scalar -> token_id lookup ---- */

static void hash_insert(whisper_tinylm_t *m, uint32_t scalar, uint16_t tok) {
    if (scalar == 0) return;
    uint32_t slot = (scalar * 2654435761u) & (WTLM_HASH_SIZE - 1u);
    for (uint32_t probe = 0; probe < WTLM_HASH_SIZE; probe++) {
        uint32_t idx = (slot + probe) & (WTLM_HASH_SIZE - 1u);
        if (m->hash_keys[idx] == 0 || m->hash_keys[idx] == scalar) {
            m->hash_keys[idx] = scalar;
            m->hash_vals[idx] = tok;
            return;
        }
    }
}

static int hash_lookup(const whisper_tinylm_t *m, uint32_t scalar) {
    if (scalar == 0) return -1;
    uint32_t slot = (scalar * 2654435761u) & (WTLM_HASH_SIZE - 1u);
    for (uint32_t probe = 0; probe < WTLM_HASH_SIZE; probe++) {
        uint32_t idx = (slot + probe) & (WTLM_HASH_SIZE - 1u);
        uint32_t k = m->hash_keys[idx];
        if (k == 0) return -1;
        if (k == scalar) return (int)m->hash_vals[idx];
    }
    return -1;
}

/* ---- Strict RFC 3629 UTF-8 Codec ---- */

static int utf8_decode_one(const uint8_t *s, size_t len, uint32_t *out_scalar) {
    if (len == 0) return 0;
    uint8_t b0 = s[0];
    if (b0 < 0x80) {
        *out_scalar = b0;
        return 1;
    }
    if ((b0 & 0xE0) == 0xC0) {
        if (len < 2) return -1;
        uint8_t b1 = s[1];
        if ((b1 & 0xC0) != 0x80) return -1;
        uint32_t u = ((uint32_t)(b0 & 0x1F) << 6) | (uint32_t)(b1 & 0x3F);
        if (u < 0x80) return -1;
        *out_scalar = u;
        return 2;
    }
    if ((b0 & 0xF0) == 0xE0) {
        if (len < 3) return -1;
        uint8_t b1 = s[1], b2 = s[2];
        if ((b1 & 0xC0) != 0x80 || (b2 & 0xC0) != 0x80) return -1;
        uint32_t u = ((uint32_t)(b0 & 0x0F) << 12)
                   | ((uint32_t)(b1 & 0x3F) << 6)
                   | (uint32_t)(b2 & 0x3F);
        if (u < 0x800 || (u >= 0xD800 && u <= 0xDFFF)) return -1;
        *out_scalar = u;
        return 3;
    }
    if ((b0 & 0xF8) == 0xF0) {
        if (len < 4) return -1;
        uint8_t b1 = s[1], b2 = s[2], b3 = s[3];
        if ((b1 & 0xC0) != 0x80 || (b2 & 0xC0) != 0x80 || (b3 & 0xC0) != 0x80) return -1;
        uint32_t u = ((uint32_t)(b0 & 0x07) << 18)
                   | ((uint32_t)(b1 & 0x3F) << 12)
                   | ((uint32_t)(b2 & 0x3F) << 6)
                   | (uint32_t)(b3 & 0x3F);
        if (u < 0x10000 || u > 0x10FFFF) return -1;
        *out_scalar = u;
        return 4;
    }
    return -1;
}

static int utf8_encode_one(uint32_t u, uint8_t *out, size_t cap) {
    if (u < 0x80) {
        if (cap < 1) return -1;
        out[0] = (uint8_t)u;
        return 1;
    }
    if (u < 0x800) {
        if (cap < 2) return -1;
        out[0] = (uint8_t)(0xC0 | (u >> 6));
        out[1] = (uint8_t)(0x80 | (u & 0x3F));
        return 2;
    }
    if (u < 0x10000) {
        if (cap < 3) return -1;
        out[0] = (uint8_t)(0xE0 | (u >> 12));
        out[1] = (uint8_t)(0x80 | ((u >> 6) & 0x3F));
        out[2] = (uint8_t)(0x80 | (u & 0x3F));
        return 3;
    }
    if (u <= 0x10FFFF) {
        if (cap < 4) return -1;
        out[0] = (uint8_t)(0xF0 | (u >> 18));
        out[1] = (uint8_t)(0x80 | ((u >> 12) & 0x3F));
        out[2] = (uint8_t)(0x80 | ((u >> 6) & 0x3F));
        out[3] = (uint8_t)(0x80 | (u & 0x3F));
        return 4;
    }
    return -1;
}

static int is_leading_or_after_space_punct(uint32_t u) {
    return (u == 0x0020u || u == 0x002Cu || u == 0x002Eu || u == 0x0021u ||
            u == 0x003Fu || u == 0x003Bu || u == 0x003Au ||
            u == 0xFF0Cu || u == 0x3002u || u == 0xFF01u || u == 0xFF1Fu ||
            u == 0x3001u || u == 0xFF1Bu || u == 0xFF1Au);
}

/* ---- Model Loading ---- */

whisper_tinylm_t *whisper_tinylm_load_memory(const uint8_t *data, size_t size) {
    if (data == NULL || size < 64) return NULL;
    if (data[0] != WTLM_MAGIC_0 || data[1] != WTLM_MAGIC_1 ||
        data[2] != WTLM_MAGIC_2 || data[3] != WTLM_MAGIC_3) {
        return NULL;
    }
    uint32_t ver   = rd_u32_le(data + 4);
    uint32_t V     = rd_u32_le(data + 8);
    uint32_t D     = rd_u32_le(data + 12);
    uint32_t H     = rd_u32_le(data + 16);
    uint32_t L     = rd_u32_le(data + 20);
    uint32_t FF    = rd_u32_le(data + 24);
    uint32_t S     = rd_u32_le(data + 28);
    uint32_t dstart= rd_u32_le(data + 32);
    uint32_t sp_id = rd_u32_le(data + 36);

    if (ver != WTLM_VERSION) return NULL;
    if (V == 0 || V > WTLM_MAX_VOCAB) return NULL;
    if (D == 0 || D > WTLM_MAX_D_MODEL || (D % H) != 0) return NULL;
    if (H == 0 || H > WTLM_MAX_HEADS || (D / H) != WTLM_HEAD_DIM) return NULL;
    if (L == 0 || L > WTLM_MAX_LAYERS) return NULL;
    if (FF == 0 || FF > WTLM_MAX_DFF) return NULL;
    if (S < 64 || S > WTLM_MAX_SEQ) return NULL;
    if (dstart != WHISPER_TLM_DIRECT_START || dstart >= V) return NULL;

    uint32_t half_hd = (D / H) / 2; /* 32 */
    size_t silu_bytes = ((size_t)WTLM_SILU_LEN * 2u + 3u) & ~3ULL; /* 32772 */
    size_t exp_bytes  = ((size_t)WTLM_EXP_LEN  * 2u + 3u) & ~3ULL; /* 8196 */

    size_t expected = 64u
        + (size_t)V * 4u                              /* token_scalars */
        + (size_t)S * half_hd * 2u                    /* rope_cos_q14 */
        + (size_t)S * half_hd * 2u                    /* rope_sin_q14 */
        + silu_bytes                                  /* silu_lut_q7 */
        + exp_bytes                                   /* exp_lut_q15 */
        + (size_t)V * D                               /* tok_emb_w */
        + (size_t)V * 4u                              /* tok_emb_scale */
        + (size_t)D * 2u;                             /* final_rms_w */

    size_t per_layer = (size_t)D * 2u * 2u            /* rms_att_w + rms_ffn_w */
        + 4u * ((size_t)D * D + (size_t)D * 4u)       /* wq, wk, wv, wo + scales */
        + 2u * ((size_t)FF * D + (size_t)FF * 4u)     /* w_gate, w_up + scales */
        + ((size_t)D * FF + (size_t)D * 4u);          /* w_down + scale */

    expected += (size_t)L * per_layer;
    if (size < expected) return NULL;

    whisper_tinylm_t *m = (whisper_tinylm_t *)calloc(1, sizeof(whisper_tinylm_t));
    if (!m) return NULL;

    m->owned_blob = (uint8_t *)malloc(expected);
    if (!m->owned_blob) {
        free(m);
        return NULL;
    }
    memcpy(m->owned_blob, data, expected);
    m->blob_size = expected;

    m->vocab_size = V;
    m->d_model = D;
    m->n_heads = H;
    m->head_dim = D / H;
    m->n_layers = L;
    m->d_ff = FF;
    m->max_seq_len = S;
    m->direct_char_start = dstart;
    m->space_token_id = sp_id;

    const uint8_t *ptr = m->owned_blob + 64;
    for (uint32_t i = 0; i < V; i++) {
        uint32_t sc = rd_u32_le(ptr + i * 4u);
        m->token_scalars[i] = sc;
        if (i >= dstart && sc != 0) {
            hash_insert(m, sc, (uint16_t)i);
        }
    }
    ptr += (size_t)V * 4u;

    /* Note: All modern ARM64 & x86_64 hosts supported by Whisper are little-endian
       and all sections in WTLM v1 are 4-byte aligned. */
    m->rope_cos_q14 = (const int16_t *)ptr;
    ptr += (size_t)S * half_hd * 2u;

    m->rope_sin_q14 = (const int16_t *)ptr;
    ptr += (size_t)S * half_hd * 2u;

    m->silu_lut_q7 = (const int16_t *)ptr;
    ptr += silu_bytes;

    m->exp_lut_q15 = (const uint16_t *)ptr;
    ptr += exp_bytes;

    m->tok_emb_w = (const int8_t *)ptr;
    ptr += (size_t)V * D;

    m->tok_emb_scale = (const int32_t *)ptr;
    ptr += (size_t)V * 4u;

    m->final_rms_w = (const int16_t *)ptr;
    ptr += (size_t)D * 2u;

    /* Pad to 4-byte boundary if D*2 is not multiple of 4 (for D=256, 512 is 4B-aligned) */
    for (uint32_t l = 0; l < L; l++) {
        wtlm_layer_t *ly = &m->layers[l];
        ly->rms_att_w = (int16_t *)ptr; ptr += (size_t)D * 2u;
        ly->rms_ffn_w = (int16_t *)ptr; ptr += (size_t)D * 2u;

        ly->wq = (int8_t *)ptr;         ptr += (size_t)D * D;
        ly->wq_scale = (int32_t *)ptr;  ptr += (size_t)D * 4u;

        ly->wk = (int8_t *)ptr;         ptr += (size_t)D * D;
        ly->wk_scale = (int32_t *)ptr;  ptr += (size_t)D * 4u;

        ly->wv = (int8_t *)ptr;         ptr += (size_t)D * D;
        ly->wv_scale = (int32_t *)ptr;  ptr += (size_t)D * 4u;

        ly->wo = (int8_t *)ptr;         ptr += (size_t)D * D;
        ly->wo_scale = (int32_t *)ptr;  ptr += (size_t)D * 4u;

        ly->w_gate = (int8_t *)ptr;        ptr += (size_t)FF * D;
        ly->w_gate_scale = (int32_t *)ptr; ptr += (size_t)FF * 4u;

        ly->w_up = (int8_t *)ptr;          ptr += (size_t)FF * D;
        ly->w_up_scale = (int32_t *)ptr;   ptr += (size_t)FF * 4u;

        ly->w_down = (int8_t *)ptr;        ptr += (size_t)D * FF;
        ly->w_down_scale = (int32_t *)ptr; ptr += (size_t)D * 4u;
    }

    return m;
}

whisper_tinylm_t *whisper_tinylm_load_file(const char *path) {
    if (!path) return NULL;
    FILE *fp = fopen(path, "rb");
    if (!fp) return NULL;
    if (fseek(fp, 0, SEEK_END) != 0) {
        fclose(fp);
        return NULL;
    }
    long sz = ftell(fp);
    if (sz <= 64 || fseek(fp, 0, SEEK_SET) != 0) {
        fclose(fp);
        return NULL;
    }
    uint8_t *buf = (uint8_t *)malloc((size_t)sz);
    if (!buf) {
        fclose(fp);
        return NULL;
    }
    size_t nr = fread(buf, 1, (size_t)sz, fp);
    fclose(fp);
    if (nr != (size_t)sz) {
        free(buf);
        return NULL;
    }
    whisper_tinylm_t *m = whisper_tinylm_load_memory(buf, (size_t)sz);
    free(buf);
    return m;
}

void whisper_tinylm_free(whisper_tinylm_t *model) {
    if (!model) return;
    free(model->owned_blob);
    free(model);
}

/* ---- Inference Context ---- */

static int ctx_init(wtlm_ctx_t *ctx, const whisper_tinylm_t *m) {
    memset(ctx, 0, sizeof(*ctx));
    size_t kv_elems = (size_t)m->n_layers * m->max_seq_len * m->d_model;
    ctx->k_cache = (int16_t *)calloc(kv_elems, sizeof(int16_t));
    ctx->v_cache = (int16_t *)calloc(kv_elems, sizeof(int16_t));
    if (!ctx->k_cache || !ctx->v_cache) {
        free(ctx->k_cache);
        free(ctx->v_cache);
        return -1;
    }
    return 0;
}

static void ctx_free(wtlm_ctx_t *ctx) {
    free(ctx->k_cache);
    free(ctx->v_cache);
}

/* ---- Core Fixed-Point Tensor Kernels ---- */

static void rmsnorm_q7(
    int16_t *out,
    const int16_t *x,
    const int16_t *gamma_q7,
    uint32_t dim
) {
    uint64_t sum_sq = 0;
    for (uint32_t i = 0; i < dim; i++) {
        int64_t v = (int64_t)x[i];
        sum_sq += (uint64_t)(v * v);
    }
    uint64_t mean_sq = (sum_sq / (uint64_t)dim) + 1ULL;
    /* rms in Q14: sqrt(mean_sq * 2^14) where mean_sq is Q14 -> sqrt is Q7 * 2^7 = Q14 */
    uint64_t rms_q14 = isqrt64(mean_sq << 14);
    if (rms_q14 == 0) rms_q14 = 1;

    for (uint32_t i = 0; i < dim; i++) {
        int64_t num = ((int64_t)x[i]) << 14;
        int64_t normed_q7 = num / (int64_t)rms_q14; /* Q7 */
        int64_t scaled = (normed_q7 * (int64_t)gamma_q7[i]) >> 7;
        out[i] = clamp_i16((int32_t)scaled, -8192, 8192);
    }
}

static void matvec_q7(
    int16_t *out,
    const int8_t *w,
    const int32_t *scale_q23,
    const int16_t *x_q7,
    uint32_t out_dim,
    uint32_t in_dim
) {
    for (uint32_t o = 0; o < out_dim; o++) {
        const int8_t *row = w + (size_t)o * in_dim;
        int32_t acc = 0;
        for (uint32_t i = 0; i < in_dim; i++) {
            acc += (int32_t)row[i] * (int32_t)x_q7[i];
        }
        int64_t prod = (int64_t)acc * (int64_t)scale_q23[o];
        int32_t y_q7 = (int32_t)(prod >> 23);
        out[o] = clamp_i16(y_q7, -8192, 8192);
    }
}

/* Advances Transformer by 1 token. Computes output logits (Q7) iff `logits_out != NULL`. */
static void tinylm_forward_one(
    const whisper_tinylm_t *m,
    wtlm_ctx_t *ctx,
    uint16_t token,
    int32_t *logits_out,
    int spoken_only_logits
) {
    if (ctx->pos >= m->max_seq_len) {
        /* Deterministic context window rollover for arbitrarily long paragraphs */
        ctx->pos = 0;
    }
    const uint32_t pos = ctx->pos;
    const uint32_t D = m->d_model;
    const uint32_t H = m->n_heads;
    const uint32_t HD = m->head_dim;
    const uint32_t half_hd = HD / 2;
    const uint32_t FF = m->d_ff;

    /* 1. Token embedding lookup -> Q7 */
    const int8_t *emb_row = m->tok_emb_w + (size_t)token * D;
    const int64_t emb_sc = (int64_t)m->tok_emb_scale[token];
    for (uint32_t d = 0; d < D; d++) {
        int32_t v = (int32_t)(((int64_t)emb_row[d] * emb_sc) >> 16);
        ctx->x[d] = clamp_i16(v, -16384, 16384);
    }

    const int16_t *rcos = m->rope_cos_q14 + (size_t)pos * half_hd;
    const int16_t *rsin = m->rope_sin_q14 + (size_t)pos * half_hd;

    /* 2. Transformer blocks */
    for (uint32_t l = 0; l < m->n_layers; l++) {
        const wtlm_layer_t *ly = &m->layers[l];

        rmsnorm_q7(ctx->xb, ctx->x, ly->rms_att_w, D);
        matvec_q7(ctx->q, ly->wq, ly->wq_scale, ctx->xb, D, D);
        matvec_q7(ctx->k, ly->wk, ly->wk_scale, ctx->xb, D, D);
        matvec_q7(ctx->v, ly->wv, ly->wv_scale, ctx->xb, D, D);

        /* RoPE rotation on Q and K */
        for (uint32_t h = 0; h < H; h++) {
            uint32_t off = h * HD;
            for (uint32_t p = 0; p < half_hd; p++) {
                int32_t c = (int32_t)rcos[p];
                int32_t s = (int32_t)rsin[p];
                int32_t q0 = (int32_t)ctx->q[off + 2u * p];
                int32_t q1 = (int32_t)ctx->q[off + 2u * p + 1u];
                ctx->q[off + 2u * p]      = clamp_i16((q0 * c - q1 * s) >> 14, -8192, 8192);
                ctx->q[off + 2u * p + 1u] = clamp_i16((q0 * s + q1 * c) >> 14, -8192, 8192);

                int32_t k0 = (int32_t)ctx->k[off + 2u * p];
                int32_t k1 = (int32_t)ctx->k[off + 2u * p + 1u];
                ctx->k[off + 2u * p]      = clamp_i16((k0 * c - k1 * s) >> 14, -8192, 8192);
                ctx->k[off + 2u * p + 1u] = clamp_i16((k0 * s + k1 * c) >> 14, -8192, 8192);
            }
        }

        /* Write to KV cache */
        int16_t *k_layer = ctx->k_cache + (size_t)l * m->max_seq_len * D;
        int16_t *v_layer = ctx->v_cache + (size_t)l * m->max_seq_len * D;
        memcpy(k_layer + (size_t)pos * D, ctx->k, (size_t)D * sizeof(int16_t));
        memcpy(v_layer + (size_t)pos * D, ctx->v, (size_t)D * sizeof(int16_t));

        /* Multi-head causal attention */
        for (uint32_t h = 0; h < H; h++) {
            uint32_t off = h * HD;
            const int16_t *qh = ctx->q + off;
            int32_t max_score = -2147483647;

            for (uint32_t t = 0; t <= pos; t++) {
                const int16_t *kt = k_layer + (size_t)t * D + off;
                int32_t dot = 0;
                for (uint32_t d = 0; d < HD; d++) {
                    dot += (int32_t)qh[d] * (int32_t)kt[d];
                }
                int32_t sc = dot >> 10; /* Q14 / sqrt(64) -> Q7 */
                ctx->scores[t] = sc;
                if (sc > max_score) max_score = sc;
            }

            uint64_t sum_w = 0;
            for (uint32_t t = 0; t <= pos; t++) {
                int32_t idx = clamp_i32(ctx->scores[t] - max_score + WTLM_EXP_MAX_DELTA, 0, WTLM_EXP_MAX_DELTA);
                uint32_t w = (uint32_t)m->exp_lut_q15[idx];
                ctx->weights[t] = w;
                sum_w += (uint64_t)w;
            }
            if (sum_w == 0) sum_w = 1;

            for (uint32_t d = 0; d < HD; d++) {
                int64_t acc = 0;
                for (uint32_t t = 0; t <= pos; t++) {
                    acc += (int64_t)ctx->weights[t] * (int64_t)v_layer[(size_t)t * D + off + d];
                }
                ctx->att_out[off + d] = clamp_i16((int32_t)(acc / (int64_t)sum_w), -8192, 8192);
            }
        }

        matvec_q7(ctx->xb, ly->wo, ly->wo_scale, ctx->att_out, D, D);
        for (uint32_t d = 0; d < D; d++) {
            ctx->x[d] = clamp_i16((int32_t)ctx->x[d] + (int32_t)ctx->xb[d], -16384, 16384);
        }

        /* SwiGLU FFN */
        rmsnorm_q7(ctx->xb, ctx->x, ly->rms_ffn_w, D);
        matvec_q7(ctx->gate, ly->w_gate, ly->w_gate_scale, ctx->xb, FF, D);
        matvec_q7(ctx->up,   ly->w_up,   ly->w_up_scale,   ctx->xb, FF, D);

        for (uint32_t j = 0; j < FF; j++) {
            int32_t g_idx = clamp_i32((int32_t)ctx->gate[j], -WTLM_SILU_HALF, WTLM_SILU_HALF) + WTLM_SILU_HALF;
            int32_t sg = (int32_t)m->silu_lut_q7[g_idx];
            ctx->gate[j] = clamp_i16((sg * (int32_t)ctx->up[j]) >> 7, -8192, 8192);
        }

        matvec_q7(ctx->xb, ly->w_down, ly->w_down_scale, ctx->gate, D, FF);
        for (uint32_t d = 0; d < D; d++) {
            ctx->x[d] = clamp_i16((int32_t)ctx->x[d] + (int32_t)ctx->xb[d], -16384, 16384);
        }
    }

    ctx->pos = pos + 1u;

    if (logits_out != NULL) {
        rmsnorm_q7(ctx->xb, ctx->x, m->final_rms_w, D);
        uint32_t V = m->vocab_size;
        for (uint32_t t = 0; t < V; t++) {
            if (spoken_only_logits && t < m->direct_char_start && t != WHISPER_TLM_TOK_EOS) {
                logits_out[t] = -1000000;
                continue;
            }
            const int8_t *row = m->tok_emb_w + (size_t)t * D;
            int32_t acc = 0;
            for (uint32_t d = 0; d < D; d++) {
                acc += (int32_t)row[d] * (int32_t)ctx->xb[d];
            }
            logits_out[t] = (int32_t)(((int64_t)acc * (int64_t)m->tok_emb_scale[t]) >> 23);
        }
    }
}

/* =========================================================================
 * 1. Forward Neural Arithmetic Compressor / Decompressor (<COMPRESS> mode)
 * ========================================================================= */

static void build_compress_cdf(
    const whisper_tinylm_t *m,
    const int32_t *logits,
    uint32_t *cdf_out /* [vocab_size + 1], sum == COMP_TOTAL_FREQ */
) {
    const uint32_t V = m->vocab_size;
    int32_t max_l = -1000000;
    for (uint32_t t = 0; t < V; t++) {
        if (t == WHISPER_TLM_TOK_EOS || t >= WHISPER_TLM_BYTE_OFFSET) {
            if (logits[t] > max_l) max_l = logits[t];
        }
    }

    uint32_t raw_w[WTLM_MAX_VOCAB];
    uint64_t sum_w = 0;
    uint32_t active_count = 0;
    uint32_t best_t = WHISPER_TLM_TOK_EOS;
    uint32_t best_w = 0;

    for (uint32_t t = 0; t < V; t++) {
        if (t == WHISPER_TLM_TOK_EOS || t >= WHISPER_TLM_BYTE_OFFSET) {
            int32_t idx = clamp_i32(logits[t] - max_l + WTLM_EXP_MAX_DELTA, 0, WTLM_EXP_MAX_DELTA);
            uint32_t w = (uint32_t)m->exp_lut_q15[idx];
            if (w == 0) w = 1;
            raw_w[t] = w;
            sum_w += (uint64_t)w;
            active_count++;
            if (w > best_w) {
                best_w = w;
                best_t = t;
            }
        } else {
            raw_w[t] = 0;
        }
    }

    uint32_t rem = COMP_TOTAL_FREQ - active_count;
    uint32_t freq[WTLM_MAX_VOCAB];
    uint32_t sum_f = 0;
    for (uint32_t t = 0; t < V; t++) {
        if (raw_w[t] == 0) {
            freq[t] = 0;
        } else {
            uint32_t f = 1u + (uint32_t)(((uint64_t)raw_w[t] * (uint64_t)rem) / sum_w);
            freq[t] = f;
            sum_f += f;
        }
    }
    freq[best_t] += (COMP_TOTAL_FREQ - sum_f);

    cdf_out[0] = 0;
    for (uint32_t t = 0; t < V; t++) {
        cdf_out[t + 1] = cdf_out[t] + freq[t];
    }
}

typedef struct {
    uint8_t *buf;
    size_t   cap;
    size_t   bit_pos;
    int      overflow;
} bit_writer_t;

static void bw_put(bit_writer_t *bw, uint8_t bit) {
    size_t byte_idx = bw->bit_pos >> 3;
    if (byte_idx >= bw->cap) {
        bw->overflow = 1;
        return;
    }
    if ((bw->bit_pos & 7u) == 0) {
        bw->buf[byte_idx] = 0;
    }
    if (bit) {
        bw->buf[byte_idx] |= (uint8_t)(1u << (7u - (bw->bit_pos & 7u)));
    }
    bw->bit_pos++;
}

int whisper_tinylm_compress(
    const whisper_tinylm_t *model,
    const uint8_t *utf8_in,
    size_t in_len,
    uint8_t *out_buf,
    size_t out_cap
) {
    if (!model || (!utf8_in && in_len > 0) || !out_buf || out_cap == 0) return -1;

    /* 1. Deterministically tokenize UTF-8 plaintext -> tokens + <EOS> */
    size_t max_toks = in_len + 2u;
    uint16_t *toks = (uint16_t *)malloc(max_toks * sizeof(uint16_t));
    if (!toks) return -1;

    size_t n_toks = 0;
    size_t pos = 0;
    while (pos < in_len) {
        uint32_t sc = 0;
        int nb = utf8_decode_one(utf8_in + pos, in_len - pos, &sc);
        if (nb > 0) {
            int direct_id = hash_lookup(model, sc);
            if (direct_id >= (int)model->direct_char_start) {
                toks[n_toks++] = (uint16_t)direct_id;
                pos += (size_t)nb;
                continue;
            }
        } else {
            nb = 1;
        }
        for (int k = 0; k < nb; k++) {
            toks[n_toks++] = (uint16_t)(WHISPER_TLM_BYTE_OFFSET + utf8_in[pos + (size_t)k]);
        }
        pos += (size_t)nb;
    }
    toks[n_toks++] = WHISPER_TLM_TOK_EOS;

    wtlm_ctx_t ctx;
    if (ctx_init(&ctx, model) != 0) {
        free(toks);
        return -1;
    }

    int32_t logits[WTLM_MAX_VOCAB];
    uint32_t cdf[WTLM_MAX_VOCAB + 1];

    /* Condition on [<BOS>, <COMPRESS>] */
    tinylm_forward_one(model, &ctx, WHISPER_TLM_TOK_BOS, NULL, 0);
    tinylm_forward_one(model, &ctx, WHISPER_TLM_TOK_COMPRESS, logits, 0);

    bit_writer_t bw = { out_buf, out_cap, 0, 0 };
    uint64_t low = 0;
    uint64_t high = WNC_TOP_MASK;
    uint64_t pending = 0;

    for (size_t i = 0; i < n_toks; i++) {
        build_compress_cdf(model, logits, cdf);
        uint16_t t = toks[i];
        uint64_t c_lo = (uint64_t)cdf[t];
        uint64_t c_hi = (uint64_t)cdf[t + 1];

        uint64_t range = high - low + 1ULL;
        uint64_t step = range >> COMP_TOTAL_BITS;
        high = (c_hi == COMP_TOTAL_FREQ) ? high : (low + step * c_hi - 1ULL);
        low  = low + step * c_lo;

        for (;;) {
            if ((low & WNC_HALF) == (high & WNC_HALF)) {
                uint8_t b = (uint8_t)((low >> 47) & 1ULL);
                bw_put(&bw, b);
                while (pending > 0) {
                    bw_put(&bw, (uint8_t)(b ^ 1u));
                    pending--;
                }
            } else if (low >= WNC_QUARTER && high < WNC_THREE_QUARTER) {
                pending++;
                low -= WNC_QUARTER;
                high -= WNC_QUARTER;
            } else {
                break;
            }
            low = (low << 1) & WNC_TOP_MASK;
            high = ((high << 1) | 1ULL) & WNC_TOP_MASK;
        }

        if (i + 1 < n_toks) {
            tinylm_forward_one(model, &ctx, t, logits, 0);
            if (ctx.pos >= 400u) {
                ctx.pos = 0;
                tinylm_forward_one(model, &ctx, WHISPER_TLM_TOK_BOS, NULL, 0);
                tinylm_forward_one(model, &ctx, WHISPER_TLM_TOK_COMPRESS, logits, 0);
            }
        }
    }

    /* Flush final interval point */
    pending++;
    if (low < WNC_QUARTER) {
        bw_put(&bw, 0);
        while (pending > 0) { bw_put(&bw, 1); pending--; }
    } else {
        bw_put(&bw, 1);
        while (pending > 0) { bw_put(&bw, 0); pending--; }
    }

    ctx_free(&ctx);
    free(toks);

    if (bw.overflow) return -1;
    size_t total_bytes = (bw.bit_pos + 7u) >> 3;
    return (total_bytes == 0) ? 1 : (int)total_bytes;
}

int whisper_tinylm_decompress(
    const whisper_tinylm_t *model,
    const uint8_t *comp_in,
    size_t comp_len,
    uint8_t *utf8_out,
    size_t out_cap
) {
    if (!model || !comp_in || comp_len == 0 || !utf8_out) return -1;

    wtlm_ctx_t ctx;
    if (ctx_init(&ctx, model) != 0) return -1;

    int32_t logits[WTLM_MAX_VOCAB];
    uint32_t cdf[WTLM_MAX_VOCAB + 1];

    tinylm_forward_one(model, &ctx, WHISPER_TLM_TOK_BOS, NULL, 0);
    tinylm_forward_one(model, &ctx, WHISPER_TLM_TOK_COMPRESS, logits, 0);

    size_t bit_pos = 0;
    size_t total_bits = comp_len * 8u;
    uint64_t value = 0;
    for (int i = 0; i < 48; i++) {
        uint8_t b = 0;
        if (bit_pos < total_bits) {
            b = (uint8_t)((comp_in[bit_pos >> 3] >> (7u - (bit_pos & 7u))) & 1u);
            bit_pos++;
        }
        value = (value << 1) | (uint64_t)b;
    }

    uint64_t low = 0;
    uint64_t high = WNC_TOP_MASK;
    size_t out_len = 0;
    const uint32_t V = model->vocab_size;

    for (size_t step_idx = 0; step_idx < out_cap + 16u; step_idx++) {
        build_compress_cdf(model, logits, cdf);

        uint64_t range = high - low + 1ULL;
        uint64_t step = range >> COMP_TOTAL_BITS;
        uint64_t scaled = (value - low) / step;
        if (scaled >= COMP_TOTAL_FREQ) scaled = COMP_TOTAL_FREQ - 1ULL;

        /* Binary search token t: cdf[t] <= scaled < cdf[t+1] */
        uint32_t lo_t = 0, hi_t = V - 1u;
        while (lo_t < hi_t) {
            uint32_t mid = (lo_t + hi_t + 1u) >> 1;
            if ((uint64_t)cdf[mid] <= scaled) {
                lo_t = mid;
            } else {
                hi_t = mid - 1u;
            }
        }
        uint16_t t = (uint16_t)lo_t;
        if (t == WHISPER_TLM_TOK_EOS) {
            ctx_free(&ctx);
            return (int)out_len;
        }

        if (t >= model->direct_char_start) {
            int nb = utf8_encode_one(model->token_scalars[t], utf8_out + out_len, out_cap - out_len);
            if (nb < 0) { ctx_free(&ctx); return -1; }
            out_len += (size_t)nb;
        } else if (t >= WHISPER_TLM_BYTE_OFFSET && t < model->direct_char_start) {
            if (out_len >= out_cap) { ctx_free(&ctx); return -1; }
            utf8_out[out_len++] = (uint8_t)(t - WHISPER_TLM_BYTE_OFFSET);
        } else {
            ctx_free(&ctx);
            return -1;
        }

        uint64_t c_lo = (uint64_t)cdf[t];
        uint64_t c_hi = (uint64_t)cdf[t + 1];
        high = (c_hi == COMP_TOTAL_FREQ) ? high : (low + step * c_hi - 1ULL);
        low  = low + step * c_lo;

        for (;;) {
            if ((low & WNC_HALF) == (high & WNC_HALF)) {
                /* top bit matched */
            } else if (low >= WNC_QUARTER && high < WNC_THREE_QUARTER) {
                low -= WNC_QUARTER;
                high -= WNC_QUARTER;
                value -= WNC_QUARTER;
            } else {
                break;
            }
            low = (low << 1) & WNC_TOP_MASK;
            high = ((high << 1) | 1ULL) & WNC_TOP_MASK;
            uint8_t b = 0;
            if (bit_pos < total_bits) {
                b = (uint8_t)((comp_in[bit_pos >> 3] >> (7u - (bit_pos & 7u))) & 1u);
                bit_pos++;
            }
            value = ((value << 1) | (uint64_t)b) & WNC_TOP_MASK;
        }

        tinylm_forward_one(model, &ctx, t, logits, 0);
        if (ctx.pos >= 400u) {
            ctx.pos = 0;
            tinylm_forward_one(model, &ctx, WHISPER_TLM_TOK_BOS, NULL, 0);
            tinylm_forward_one(model, &ctx, WHISPER_TLM_TOK_COMPRESS, logits, 0);
        }
    }

    ctx_free(&ctx);
    return -1;
}

/* =========================================================================
 * 2. Settled-Bit Persona-Conditioned Spoken Steganography Codec
 * ========================================================================= */

typedef struct {
    int32_t  logit;
    uint16_t tok;
} stego_cand_t;

/* Deterministic total-order comparison: higher logit first, lower tok ID on tie */
static int cand_better(stego_cand_t a, stego_cand_t b) {
    if (a.logit != b.logit) return a.logit > b.logit;
    return a.tok < b.tok;
}

static uint32_t build_spoken_cdf(
    const whisper_tinylm_t *m,
    const int32_t *logits,
    const uint16_t *history,
    int step_index,
    int allow_eos,
    int32_t eos_boost_q7,
    uint16_t *kept_toks, /* [STEGO_MAX_KEEP] */
    uint32_t *cdf_out    /* [STEGO_MAX_KEEP + 1], sum == STEGO_TOTAL_FREQ */
) {
    stego_cand_t cands[WTLM_MAX_VOCAB];
    uint32_t n_cands = 0;
    const uint32_t V = m->vocab_size;
    const uint16_t sp = (uint16_t)m->space_token_id;
    const uint16_t prev_token = (step_index > 0) ? history[step_index - 1] : 0;
    const int after_sep = (step_index > 0 && prev_token >= m->direct_char_start &&
                           is_leading_or_after_space_punct(m->token_scalars[prev_token]));

    /* Symmetric anti-repetition: 5-gram exact phrase block (never breaks 2/3-char Chinese words like '另外'/'已经')
       + gentle 24-token soft repeat penalty */
    uint8_t blocked[WTLM_MAX_VOCAB];
    uint8_t recent_cnt[WTLM_MAX_VOCAB];
    memset(blocked, 0, sizeof(blocked));
    memset(recent_cnt, 0, sizeof(recent_cnt));

    if (step_index >= 2 && history[step_index - 1] == history[step_index - 2]) {
        uint16_t rep = history[step_index - 1];
        if (rep < WTLM_MAX_VOCAB) blocked[rep] = 1;
    }
    if (step_index >= 4) {
        uint16_t h0 = history[step_index - 4];
        uint16_t h1 = history[step_index - 3];
        uint16_t h2 = history[step_index - 2];
        uint16_t h3 = history[step_index - 1];
        for (int p = 0; p + 4 < step_index; p++) {
            if (history[p] == h0 && history[p + 1] == h1 &&
                history[p + 2] == h2 && history[p + 3] == h3) {
                uint16_t banned = history[p + 4];
                if (banned < WTLM_MAX_VOCAB && banned != sp) {
                    blocked[banned] = 1;
                }
            }
        }
    }
    int win_start = (step_index > 24) ? (step_index - 24) : 0;
    for (int p = win_start; p < step_index; p++) {
        uint16_t ht = history[p];
        if (ht >= m->direct_char_start && ht < WTLM_MAX_VOCAB && !is_leading_or_after_space_punct(m->token_scalars[ht])) {
            if (recent_cnt[ht] < 3) recent_cnt[ht]++;
        }
    }

    /* Check raw character max logit & whether space/comma/EOS indicates a natural clause boundary */
    int32_t raw_best_char = -1000000;
    for (uint32_t t = m->direct_char_start; t < V; t++) {
        if (m->token_scalars[t] != 0 && !blocked[t]) {
            if (logits[t] > raw_best_char) raw_best_char = logits[t];
        }
    }
    int32_t raw_eos_gap = logits[WHISPER_TLM_TOK_EOS] - raw_best_char;
    /* True sentence end: model naturally predicts <EOS> near top choice (or safety valve at 45+ steps) */
    int at_clause_end = (raw_eos_gap >= -416) || (eos_boost_q7 >= 2048);

    if (allow_eos && !after_sep && step_index > 0 && at_clause_end) {
        stego_cand_t c;
        c.tok = WHISPER_TLM_TOK_EOS;
        c.logit = logits[WHISPER_TLM_TOK_EOS] + eos_boost_q7;
        cands[n_cands++] = c;
    }

    for (uint32_t t = m->direct_char_start; t < V; t++) {
        uint32_t sc = m->token_scalars[t];
        if (sc == 0) continue;
        if (blocked[t]) continue;
        if (step_index == 0 && is_leading_or_after_space_punct(sc)) continue;
        if (after_sep && is_leading_or_after_space_punct(sc)) continue;
        if (step_index > 0 && (uint16_t)t == prev_token && sc >= 0x4E00u && logits[t] < raw_best_char) continue;
        stego_cand_t c;
        c.tok = (uint16_t)t;
        c.logit = logits[t] - (int32_t)recent_cnt[t] * 32;
        cands[n_cands++] = c;
    }

    /* Fallback if 3-gram block excluded everything (practically impossible with 3832 chars) */
    if (n_cands == 0) {
        for (uint32_t t = m->direct_char_start; t < V; t++) {
            uint32_t sc = m->token_scalars[t];
            if (sc == 0 || is_leading_or_after_space_punct(sc)) continue;
            stego_cand_t c = { logits[t], (uint16_t)t };
            cands[n_cands++] = c;
            if (n_cands >= 16) break;
        }
    }

    /* Deterministic Ciura ShellSort: 100% platform-independent total ordering */
    static const uint32_t gaps[8] = { 701, 301, 132, 57, 23, 10, 4, 1 };
    for (int gi = 0; gi < 8; gi++) {
        uint32_t gap = gaps[gi];
        for (uint32_t i = gap; i < n_cands; i++) {
            stego_cand_t temp = cands[i];
            uint32_t j = i;
            while (j >= gap && cand_better(temp, cands[j - gap])) {
                cands[j] = cands[j - gap];
                j -= gap;
            }
            cands[j] = temp;
        }
    }

    int32_t max_l = cands[0].logit;
    /* Strict 3.75-logit raw lexical gate (-480 Q7) + balanced sibling equalizer (* 64 >> 7, top_p = 97%):
       - Locks deterministic mid-word completions (K=1 when diff < -480) for 100% lexical accuracy
       - Maximizes settled bits/char across all valid 2-char tile siblings (~2.2 bits/char)! */
    uint32_t cap_n = (n_cands < 20u) ? n_cands : 20u;
    uint32_t eligible_n = 0;
    uint64_t total_w = 0;
    for (uint32_t i = 0; i < cap_n; i++) {
        int32_t raw_diff = cands[i].logit - max_l;
        if (i >= 1u && raw_diff < -352) break;
        int32_t scaled_diff = (raw_diff * 64) >> 7;
        int32_t idx = clamp_i32(scaled_diff + WTLM_EXP_MAX_DELTA, 0, WTLM_EXP_MAX_DELTA);
        uint32_t w = (uint32_t)m->exp_lut_q15[idx];
        total_w += (uint64_t)w;
        eligible_n++;
    }
    if (total_w == 0) total_w = 1;

    uint32_t raw_w[STEGO_MAX_KEEP];
    uint64_t kept_sum_w = 0;
    uint32_t K = 0;

    for (uint32_t i = 0; i < eligible_n; i++) {
        int32_t scaled_diff = ((cands[i].logit - max_l) * 64) >> 7;
        int32_t idx = clamp_i32(scaled_diff + WTLM_EXP_MAX_DELTA, 0, WTLM_EXP_MAX_DELTA);
        uint32_t w = (uint32_t)m->exp_lut_q15[idx];
        if (w == 0) w = 1;
        kept_toks[K] = cands[i].tok;
        raw_w[K] = w;
        kept_sum_w += (uint64_t)w;
        K++;
        if (kept_sum_w * 100ULL >= total_w * 97ULL) {
            break;
        }
    }

    if (allow_eos && !after_sep && step_index > 0 && at_clause_end) {
        int has_eos = 0;
        for (uint32_t i = 0; i < K; i++) {
            if (kept_toks[i] == WHISPER_TLM_TOK_EOS) { has_eos = 1; break; }
        }
        if (!has_eos) {
            int32_t eos_l = logits[WHISPER_TLM_TOK_EOS] + eos_boost_q7;
            int32_t scaled_diff = ((eos_l - max_l) * 64) >> 7;
            int32_t idx = clamp_i32(scaled_diff + WTLM_EXP_MAX_DELTA, 0, WTLM_EXP_MAX_DELTA);
            uint32_t w = (uint32_t)m->exp_lut_q15[idx];
            if (w < 4096u) w = 4096u;
            if (K < STEGO_MAX_KEEP) {
                kept_toks[K] = WHISPER_TLM_TOK_EOS;
                raw_w[K] = w;
                kept_sum_w += (uint64_t)w;
                K++;
            } else {
                kept_sum_w -= (uint64_t)raw_w[K - 1];
                kept_toks[K - 1] = WHISPER_TLM_TOK_EOS;
                raw_w[K - 1] = w;
                kept_sum_w += (uint64_t)w;
            }
        }
    }

    uint32_t rem = STEGO_TOTAL_FREQ - K;
    uint32_t freq[STEGO_MAX_KEEP];
    uint32_t sum_f = 0;
    for (uint32_t i = 0; i < K; i++) {
        uint32_t f = 1u + (uint32_t)(((uint64_t)raw_w[i] * (uint64_t)rem) / kept_sum_w);
        freq[i] = f;
        sum_f += f;
    }
    freq[0] += (STEGO_TOTAL_FREQ - sum_f);

    cdf_out[0] = 0;
    for (uint32_t i = 0; i < K; i++) {
        cdf_out[i + 1] = cdf_out[i] + freq[i];
    }
    return K;
}

typedef struct {
    uint8_t *bytes;
    size_t   byte_cap;
    size_t   settled_bits;
    int      header_parsed;
    size_t   target_bits;
    int      invalid_header;
    int      post_target_steps;
} settled_tracker_t;

static void settled_push_bit(settled_tracker_t *st, uint8_t bit) {
    size_t b_idx = st->settled_bits >> 3;
    if (b_idx < st->byte_cap) {
        if ((st->settled_bits & 7u) == 0) {
            st->bytes[b_idx] = 0;
        }
        if (bit) {
            st->bytes[b_idx] |= (uint8_t)(1u << (7u - (st->settled_bits & 7u)));
        }
    }
    st->settled_bits++;

    if (!st->header_parsed && st->settled_bits == 24u) {
        uint16_t salt16 = ((uint16_t)st->bytes[0] << 8) | (uint16_t)st->bytes[1];
        uint16_t mask16 = whisper_tinylm_length_mask16(salt16);
        uint8_t b2 = st->bytes[2] ^ (uint8_t)(mask16 >> 8);
        if ((b2 & 0x80u) == 0) {
            st->header_parsed = 1;
            uint16_t plen = (uint16_t)b2;
            if (plen < 6u || (3u + (size_t)plen) > st->byte_cap) {
                st->invalid_header = 1;
            } else {
                st->target_bits = 24u + (size_t)plen * 8u;
            }
        }
    } else if (!st->header_parsed && st->settled_bits == 32u) {
        st->header_parsed = 1;
        uint16_t salt16 = ((uint16_t)st->bytes[0] << 8) | (uint16_t)st->bytes[1];
        uint16_t mask16 = whisper_tinylm_length_mask16(salt16);
        uint8_t b2 = st->bytes[2] ^ (uint8_t)(mask16 >> 8);
        uint8_t b3 = st->bytes[3] ^ (uint8_t)(mask16 & 0xFFu);
        uint16_t plen = (((uint16_t)(b2 & 0x7Fu)) << 8) | (uint16_t)b3;
        if (plen < 128u || plen > 4096u || (4u + (size_t)plen) > st->byte_cap) {
            st->invalid_header = 1;
        } else {
            st->target_bits = 32u + (size_t)plen * 8u;
        }
    }
}

static void compute_eos_policy(
    const settled_tracker_t *st,
    int *out_allow_eos,
    int32_t *out_eos_boost_q7
) {
    if (!st->header_parsed || st->invalid_header || st->settled_bits < st->target_bits) {
        *out_allow_eos = 0;
        *out_eos_boost_q7 = 0;
        return;
    }
    *out_allow_eos = 1;
    /* Smoothly encourage wrapping up at the very next natural clause boundary (within ~2..10 chars)
       without cutting off mid-word where lexical continuation has +12..+18 logit margin. */
    /* At a true clause boundary (guarded by at_clause_end), strongly prefer finishing cleanly;
       if 48+ steps pass without a boundary, reaches 2048 safety valve. */
    int32_t boost = 640 + st->post_target_steps * 32;
    if (boost > 2048) boost = 2048;
    *out_eos_boost_q7 = boost;
}

int whisper_tinylm_is_plausible_spoken(
    const whisper_tinylm_t *model,
    const uint8_t *utf8_text,
    size_t text_len
) {
    if (!model || !utf8_text || text_len < 12) return 0;
    size_t pos = 0;
    size_t char_count = 0;
    uint16_t prev_tok = 0;
    const uint16_t sp = (uint16_t)model->space_token_id;

    while (pos < text_len) {
        uint32_t sc = 0;
        int nb = utf8_decode_one(utf8_text + pos, text_len - pos, &sc);
        if (nb <= 0) return 0;
        int tok = hash_lookup(model, sc);
        if (tok < (int)model->direct_char_start) return 0;
        if (char_count == 0 && is_leading_or_after_space_punct(sc)) return 0;
        if (char_count > 0 && prev_tok >= model->direct_char_start &&
            is_leading_or_after_space_punct(model->token_scalars[prev_tok]) &&
            is_leading_or_after_space_punct(sc)) return 0;
        prev_tok = (uint16_t)tok;
        char_count++;
        pos += (size_t)nb;
    }
    if (prev_tok == sp) return 0;
    return (char_count >= 8u) ? 1 : 0;
}

int whisper_tinylm_encode_spoken(
    const whisper_tinylm_t *model,
    int persona_token,
    const uint8_t *siv_packet,
    size_t packet_len,
    uint16_t raw_payload_len,
    const uint8_t *tail_seed16,
    uint8_t *utf8_out,
    size_t out_cap
) {
    if (!model || !siv_packet || !utf8_out || out_cap < 16) return -1;
    if (persona_token < WHISPER_TLM_TOK_P_LIFE || persona_token > WHISPER_TLM_TOK_P_BIZ) return -1;
    size_t hdr_len = (raw_payload_len <= 127u) ? 3u : 4u;
    if (raw_payload_len < 6u || raw_payload_len > 4096u || packet_len != (hdr_len + (size_t)raw_payload_len)) return -1;

    uint16_t salt16 = ((uint16_t)siv_packet[0] << 8) | (uint16_t)siv_packet[1];
    wtlm_tail_prng_t rng;
    tail_prng_init(&rng, tail_seed16, salt16);

    size_t src_bit_pos = 0;
    size_t packet_bits = packet_len * 8u;

    uint8_t *settled_buf = (uint8_t *)calloc(packet_len + 64u, 1);
    if (!settled_buf) return -1;
    settled_tracker_t st;
    memset(&st, 0, sizeof(st));
    st.bytes = settled_buf;
    st.byte_cap = packet_len + 64u;

    wtlm_ctx_t ctx;
    if (ctx_init(&ctx, model) != 0) {
        free(settled_buf);
        return -1;
    }

    int32_t logits[WTLM_MAX_VOCAB];
    uint16_t kept_toks[STEGO_MAX_KEEP];
    uint32_t cdf[STEGO_MAX_KEEP + 1];

    tinylm_forward_one(model, &ctx, WHISPER_TLM_TOK_BOS, NULL, 1);
    tinylm_forward_one(model, &ctx, (uint16_t)persona_token, logits, 1);

    uint64_t value = 0;
    for (int i = 0; i < 48; i++) {
        uint8_t b;
        if (src_bit_pos < packet_bits) {
            b = (uint8_t)((siv_packet[src_bit_pos >> 3] >> (7u - (src_bit_pos & 7u))) & 1u);
            src_bit_pos++;
        } else {
            b = tail_prng_next_bit(&rng);
        }
        value = (value << 1) | (uint64_t)b;
    }

    uint64_t low = 0;
    uint64_t high = WNC_TOP_MASK;
    uint64_t pending = 0;
    size_t out_len = 0;
    uint16_t history[4096];

    for (int step_idx = 0; step_idx < 4096; step_idx++) {
        int allow_eos = 0;
        int32_t eos_boost = 0;
        compute_eos_policy(&st, &allow_eos, &eos_boost);

        uint32_t K = build_spoken_cdf(
            model, logits, history, step_idx, allow_eos, eos_boost, kept_toks, cdf
        );

        uint64_t range = high - low + 1ULL;
        uint64_t step = range >> STEGO_TOTAL_BITS;
        uint64_t scaled = (value - low) / step;
        if (scaled >= STEGO_TOTAL_FREQ) scaled = STEGO_TOTAL_FREQ - 1ULL;

        uint32_t chosen_idx = 0;
        for (uint32_t i = 0; i < K; i++) {
            if (scaled >= (uint64_t)cdf[i] && scaled < (uint64_t)cdf[i + 1]) {
                chosen_idx = i;
                break;
            }
        }
        uint16_t chosen_tok = kept_toks[chosen_idx];
        if (chosen_tok == WHISPER_TLM_TOK_EOS) {
            /* All target_bits were already settled before allow_eos became 1! */
            ctx_free(&ctx);
            free(settled_buf);
            if (out_len < out_cap) utf8_out[out_len] = '\0';
            return (int)out_len;
        }

        if (allow_eos) {
            st.post_target_steps++;
        }

        int nb = utf8_encode_one(model->token_scalars[chosen_tok], utf8_out + out_len, out_cap - 1u - out_len);
        if (nb < 0) {
            ctx_free(&ctx);
            free(settled_buf);
            return -1;
        }
        out_len += (size_t)nb;
        history[step_idx] = chosen_tok;

        uint64_t c_lo = (uint64_t)cdf[chosen_idx];
        uint64_t c_hi = (uint64_t)cdf[chosen_idx + 1];
        high = (c_hi == STEGO_TOTAL_FREQ) ? high : (low + step * c_hi - 1ULL);
        low  = low + step * c_lo;

        for (;;) {
            if ((low & WNC_HALF) == (high & WNC_HALF)) {
                uint8_t b = (uint8_t)((low >> 47) & 1ULL);
                settled_push_bit(&st, b);
                while (pending > 0) {
                    settled_push_bit(&st, (uint8_t)(b ^ 1u));
                    pending--;
                }
            } else if (low >= WNC_QUARTER && high < WNC_THREE_QUARTER) {
                pending++;
                low -= WNC_QUARTER;
                high -= WNC_QUARTER;
                value -= WNC_QUARTER;
            } else {
                break;
            }
            low = (low << 1) & WNC_TOP_MASK;
            high = ((high << 1) | 1ULL) & WNC_TOP_MASK;
            uint8_t nb_bit;
            if (src_bit_pos < packet_bits) {
                nb_bit = (uint8_t)((siv_packet[src_bit_pos >> 3] >> (7u - (src_bit_pos & 7u))) & 1u);
                src_bit_pos++;
            } else {
                nb_bit = tail_prng_next_bit(&rng);
            }
            value = ((value << 1) | (uint64_t)nb_bit) & WNC_TOP_MASK;
        }

        if (st.invalid_header) {
            ctx_free(&ctx);
            free(settled_buf);
            return -1;
        }

        tinylm_forward_one(model, &ctx, chosen_tok, logits, 1);
        if ((ctx.pos >= 320u && chosen_tok == (uint16_t)model->space_token_id) || ctx.pos >= 400u) {
            ctx.pos = 0;
            tinylm_forward_one(model, &ctx, WHISPER_TLM_TOK_BOS, NULL, 1);
            tinylm_forward_one(model, &ctx, (uint16_t)persona_token, logits, 1);
        }
    }

    ctx_free(&ctx);
    free(settled_buf);
    return -1;
}

int whisper_tinylm_decode_spoken(
    const whisper_tinylm_t *model,
    int persona_token,
    const uint8_t *utf8_spoken,
    size_t spoken_len,
    uint8_t *packet_out,
    size_t out_cap
) {
    if (!model || !utf8_spoken || !packet_out || out_cap < 9) return -1;
    if (persona_token < WHISPER_TLM_TOK_P_LIFE || persona_token > WHISPER_TLM_TOK_P_BIZ) return -1;
    if (!whisper_tinylm_is_plausible_spoken(model, utf8_spoken, spoken_len)) return -1;

    /* Tokenize direct chars */
    uint16_t *toks = (uint16_t *)malloc((spoken_len + 1u) * sizeof(uint16_t));
    if (!toks) return -1;
    size_t n_toks = 0;
    size_t pos = 0;
    while (pos < spoken_len) {
        uint32_t sc = 0;
        int nb = utf8_decode_one(utf8_spoken + pos, spoken_len - pos, &sc);
        if (nb <= 0) { free(toks); return -1; }
        int tok = hash_lookup(model, sc);
        if (tok < (int)model->direct_char_start) { free(toks); return -1; }
        toks[n_toks++] = (uint16_t)tok;
        pos += (size_t)nb;
    }

    settled_tracker_t st;
    memset(&st, 0, sizeof(st));
    st.bytes = packet_out;
    st.byte_cap = out_cap;

    wtlm_ctx_t ctx;
    if (ctx_init(&ctx, model) != 0) {
        free(toks);
        return -1;
    }

    int32_t logits[WTLM_MAX_VOCAB];
    uint16_t kept_toks[STEGO_MAX_KEEP];
    uint32_t cdf[STEGO_MAX_KEEP + 1];

    tinylm_forward_one(model, &ctx, WHISPER_TLM_TOK_BOS, NULL, 1);
    tinylm_forward_one(model, &ctx, (uint16_t)persona_token, logits, 1);

    uint64_t low = 0;
    uint64_t high = WNC_TOP_MASK;
    uint64_t pending = 0;

    for (size_t step_idx = 0; step_idx < n_toks; step_idx++) {
        int allow_eos = 0;
        int32_t eos_boost = 0;
        compute_eos_policy(&st, &allow_eos, &eos_boost);

        uint32_t K = build_spoken_cdf(
            model, logits, toks, (int)step_idx, allow_eos, eos_boost, kept_toks, cdf
        );

        uint16_t target_tok = toks[step_idx];
        int found_idx = -1;
        for (uint32_t i = 0; i < K; i++) {
            if (kept_toks[i] == target_tok) {
                found_idx = (int)i;
                break;
            }
        }
        if (found_idx < 0) {
            ctx_free(&ctx);
            free(toks);
            return -1;
        }

        if (allow_eos) {
            st.post_target_steps++;
        }
        uint64_t range = high - low + 1ULL;
        uint64_t step = range >> STEGO_TOTAL_BITS;
        uint64_t c_lo = (uint64_t)cdf[found_idx];
        uint64_t c_hi = (uint64_t)cdf[found_idx + 1];
        high = (c_hi == STEGO_TOTAL_FREQ) ? high : (low + step * c_hi - 1ULL);
        low  = low + step * c_lo;

        for (;;) {
            if ((low & WNC_HALF) == (high & WNC_HALF)) {
                uint8_t b = (uint8_t)((low >> 47) & 1ULL);
                settled_push_bit(&st, b);
                while (pending > 0) {
                    settled_push_bit(&st, (uint8_t)(b ^ 1u));
                    pending--;
                }
            } else if (low >= WNC_QUARTER && high < WNC_THREE_QUARTER) {
                pending++;
                low -= WNC_QUARTER;
                high -= WNC_QUARTER;
            } else {
                break;
            }
            low = (low << 1) & WNC_TOP_MASK;
            high = ((high << 1) | 1ULL) & WNC_TOP_MASK;
        }

        if (st.invalid_header) {
            ctx_free(&ctx);
            free(toks);
            return -1;
        }

        if (step_idx + 1u < n_toks) {
            tinylm_forward_one(model, &ctx, target_tok, logits, 1);
            if ((ctx.pos >= 320u && target_tok == (uint16_t)model->space_token_id) || ctx.pos >= 400u) {
                ctx.pos = 0;
                tinylm_forward_one(model, &ctx, WHISPER_TLM_TOK_BOS, NULL, 1);
                tinylm_forward_one(model, &ctx, (uint16_t)persona_token, logits, 1);
            }
        }
    }

    ctx_free(&ctx);
    free(toks);

    /* At end of message (where <EOS> was chosen by encoder), allow_eos MUST be true! */
    int final_allow_eos = 0;
    int32_t final_boost = 0;
    compute_eos_policy(&st, &final_allow_eos, &final_boost);
    if (!final_allow_eos) {
        return -1;
    }

    return (int)(st.target_bits >> 3);
}

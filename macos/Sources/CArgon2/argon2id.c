#include "argon2id.h"

#include <stdlib.h>
#include <string.h>

#if defined(__clang__)
#pragma clang optimize on
#endif

/* =========================================================================
 * Minimal RFC 7693 BLAKE2b Implementation
 * ========================================================================= */

typedef struct {
    uint64_t h[8];
    uint64_t t[2];
    uint64_t f[2];
    uint8_t buf[128];
    size_t buflen;
    size_t outlen;
} whisper_blake2b_state;

static const uint64_t blake2b_iv[8] = {
    0x6a09e667f3bcc908ULL, 0xbb67ae8584caa73bULL,
    0x3c6ef372fe94f82bULL, 0xa54ff53a5f1d36f1ULL,
    0x510e527fade682d1ULL, 0x9b05688c2b3e6c1fULL,
    0x1f83d9abfb41bd6bULL, 0x5be0cd19137e2179ULL
};

static const uint8_t blake2b_sigma[12][16] = {
    {  0,  1,  2,  3,  4,  5,  6,  7,  8,  9, 10, 11, 12, 13, 14, 15 },
    { 14, 10,  4,  8,  9, 15, 13,  6,  1, 12,  0,  2, 11,  7,  5,  3 },
    { 11,  8, 12,  0,  5,  2, 15, 13, 10, 14,  3,  6,  7,  1,  9,  4 },
    {  7,  9,  3,  1, 13, 12, 11, 14,  2,  6,  5, 10,  4,  0, 15,  8 },
    {  9,  0,  5,  7,  2,  4, 10, 15, 14,  1, 11, 12,  6,  8,  3, 13 },
    {  2, 12,  6, 10,  0, 11,  8,  3,  4, 13,  7,  5, 15, 14,  1,  9 },
    { 12,  5,  1, 15, 14, 13,  4, 10,  0,  7,  6,  3,  9,  2,  8, 11 },
    { 13, 11,  7, 14, 12,  1,  3,  9,  5,  0, 15,  4,  8,  6,  2, 10 },
    {  6, 15, 14,  9, 11,  3,  0,  8, 12,  2, 13,  7,  1,  4, 10,  5 },
    { 10,  2,  8,  4,  7,  6,  1,  5, 15, 11,  9, 14,  3, 12, 13,  0 },
    {  0,  1,  2,  3,  4,  5,  6,  7,  8,  9, 10, 11, 12, 13, 14, 15 },
    { 14, 10,  4,  8,  9, 15, 13,  6,  1, 12,  0,  2, 11,  7,  5,  3 }
};

static inline uint32_t load32(const void *src) {
    const uint8_t *p = (const uint8_t *)src;
    return ((uint32_t)p[0]) |
           ((uint32_t)p[1] << 8) |
           ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static inline uint64_t load64(const void *src) {
    const uint8_t *p = (const uint8_t *)src;
    return ((uint64_t)p[0]) |
           ((uint64_t)p[1] << 8) |
           ((uint64_t)p[2] << 16) |
           ((uint64_t)p[3] << 24) |
           ((uint64_t)p[4] << 32) |
           ((uint64_t)p[5] << 40) |
           ((uint64_t)p[6] << 48) |
           ((uint64_t)p[7] << 56);
}

static inline void store32(void *dst, uint32_t w) {
    uint8_t *p = (uint8_t *)dst;
    p[0] = (uint8_t)(w);
    p[1] = (uint8_t)(w >> 8);
    p[2] = (uint8_t)(w >> 16);
    p[3] = (uint8_t)(w >> 24);
}

static inline void store64(void *dst, uint64_t w) {
    uint8_t *p = (uint8_t *)dst;
    p[0] = (uint8_t)(w);
    p[1] = (uint8_t)(w >> 8);
    p[2] = (uint8_t)(w >> 16);
    p[3] = (uint8_t)(w >> 24);
    p[4] = (uint8_t)(w >> 32);
    p[5] = (uint8_t)(w >> 40);
    p[6] = (uint8_t)(w >> 48);
    p[7] = (uint8_t)(w >> 56);
}

static inline uint64_t rotr64(uint64_t w, unsigned c) {
    return (w >> c) | (w << (64 - c));
}

static void secure_wipe(void *ptr, size_t len) {
    if (!ptr || len == 0) return;
    volatile uint8_t *p = (volatile uint8_t *)ptr;
    while (len--) {
        *p++ = 0;
    }
}

static void blake2b_compress(whisper_blake2b_state *S, const uint8_t block[128]) {
    uint64_t m[16];
    uint64_t v[16];
    size_t i;

    for (i = 0; i < 16; ++i) {
        m[i] = load64(block + i * 8);
    }
    for (i = 0; i < 8; ++i) {
        v[i] = S->h[i];
        v[i + 8] = blake2b_iv[i];
    }

    v[12] ^= S->t[0];
    v[13] ^= S->t[1];
    v[14] ^= S->f[0];
    v[15] ^= S->f[1];

#define B2_G(r, idx, a, b, c, d) do { \
    a = a + b + m[blake2b_sigma[r][2 * (idx) + 0]]; \
    d = rotr64(d ^ a, 32); \
    c = c + d; \
    b = rotr64(b ^ c, 24); \
    a = a + b + m[blake2b_sigma[r][2 * (idx) + 1]]; \
    d = rotr64(d ^ a, 16); \
    c = c + d; \
    b = rotr64(b ^ c, 63); \
} while (0)

    for (i = 0; i < 12; ++i) {
        B2_G(i, 0, v[0], v[4], v[ 8], v[12]);
        B2_G(i, 1, v[1], v[5], v[ 9], v[13]);
        B2_G(i, 2, v[2], v[6], v[10], v[14]);
        B2_G(i, 3, v[3], v[7], v[11], v[15]);
        B2_G(i, 4, v[0], v[5], v[10], v[15]);
        B2_G(i, 5, v[1], v[6], v[11], v[12]);
        B2_G(i, 6, v[2], v[7], v[ 8], v[13]);
        B2_G(i, 7, v[3], v[4], v[ 9], v[14]);
    }

#undef B2_G

    for (i = 0; i < 8; ++i) {
        S->h[i] ^= v[i] ^ v[i + 8];
    }
}

static void blake2b_init(whisper_blake2b_state *S, size_t outlen) {
    size_t i;
    memset(S, 0, sizeof(*S));
    for (i = 0; i < 8; ++i) {
        S->h[i] = blake2b_iv[i];
    }
    S->h[0] ^= (0x01010000ULL ^ (uint64_t)outlen);
    S->outlen = outlen;
}

static void blake2b_increment_counter(whisper_blake2b_state *S, uint64_t inc) {
    S->t[0] += inc;
    if (S->t[0] < inc) {
        S->t[1] += 1;
    }
}

static void blake2b_update(whisper_blake2b_state *S, const void *pin, size_t inlen) {
    const uint8_t *in = (const uint8_t *)pin;
    if (inlen == 0 || !in) return;

    size_t left = S->buflen;
    size_t fill = 128 - left;
    if (inlen > fill) {
        S->buflen = 0;
        memcpy(S->buf + left, in, fill);
        blake2b_increment_counter(S, 128);
        blake2b_compress(S, S->buf);
        in += fill;
        inlen -= fill;
        while (inlen > 128) {
            blake2b_increment_counter(S, 128);
            blake2b_compress(S, in);
            in += 128;
            inlen -= 128;
        }
    }
    memcpy(S->buf + S->buflen, in, inlen);
    S->buflen += inlen;
}

static void blake2b_update_u32(whisper_blake2b_state *S, uint32_t v) {
    uint8_t le[4];
    store32(le, v);
    blake2b_update(S, le, 4);
}

static void blake2b_final(whisper_blake2b_state *S, uint8_t *out) {
    uint8_t buffer[64];
    size_t i;

    blake2b_increment_counter(S, (uint64_t)S->buflen);
    S->f[0] = UINT64_MAX;
    if (S->buflen < 128) {
        memset(S->buf + S->buflen, 0, 128 - S->buflen);
    }
    blake2b_compress(S, S->buf);

    for (i = 0; i < 8; ++i) {
        store64(buffer + i * 8, S->h[i]);
    }
    memcpy(out, buffer, S->outlen);
    secure_wipe(buffer, sizeof(buffer));
    secure_wipe(S, sizeof(*S));
}

static void blake2b_long(void *pout, size_t outlen, const void *pin, size_t inlen) {
    uint8_t *out = (uint8_t *)pout;
    whisper_blake2b_state S;
    uint8_t outlen_bytes[4];
    store32(outlen_bytes, (uint32_t)outlen);

    if (outlen <= 64) {
        blake2b_init(&S, outlen);
        blake2b_update(&S, outlen_bytes, 4);
        blake2b_update(&S, pin, inlen);
        blake2b_final(&S, out);
        return;
    }

    uint8_t out_buffer[64];
    uint8_t in_buffer[64];
    blake2b_init(&S, 64);
    blake2b_update(&S, outlen_bytes, 4);
    blake2b_update(&S, pin, inlen);
    blake2b_final(&S, out_buffer);

    memcpy(out, out_buffer, 32);
    out += 32;
    size_t toproduce = outlen - 32;

    while (toproduce > 64) {
        memcpy(in_buffer, out_buffer, 64);
        blake2b_init(&S, 64);
        blake2b_update(&S, in_buffer, 64);
        blake2b_final(&S, out_buffer);
        memcpy(out, out_buffer, 32);
        out += 32;
        toproduce -= 32;
    }

    memcpy(in_buffer, out_buffer, 64);
    blake2b_init(&S, toproduce);
    blake2b_update(&S, in_buffer, 64);
    blake2b_final(&S, out_buffer);
    memcpy(out, out_buffer, toproduce);

    secure_wipe(out_buffer, sizeof(out_buffer));
    secure_wipe(in_buffer, sizeof(in_buffer));
}

/* =========================================================================
 * RFC 9106 Argon2id Core
 * ========================================================================= */

#define ARGON2_BLOCK_SIZE 1024
#define ARGON2_QWORDS_IN_BLOCK 128
#define ARGON2_SYNC_POINTS 4
#define ARGON2_VERSION 0x13
#define ARGON2_TYPE_ID 2

typedef struct {
    uint64_t v[ARGON2_QWORDS_IN_BLOCK];
} argon2_block;

static inline uint64_t fBlaMka(uint64_t x, uint64_t y) {
    uint64_t m = 0xFFFFFFFFULL;
    uint64_t xy = (x & m) * (y & m);
    return x + y + 2ULL * xy;
}

#define G_ARGON(a, b, c, d) do { \
    (a) = fBlaMka((a), (b)); \
    (d) = rotr64((d) ^ (a), 32); \
    (c) = fBlaMka((c), (d)); \
    (b) = rotr64((b) ^ (c), 24); \
    (a) = fBlaMka((a), (b)); \
    (d) = rotr64((d) ^ (a), 16); \
    (c) = fBlaMka((c), (d)); \
    (b) = rotr64((b) ^ (c), 63); \
} while (0)

#define BLAKE2_ROUND_NOMSG(v0, v1, v2, v3, v4, v5, v6, v7, v8, v9, v10, v11, v12, v13, v14, v15) do { \
    G_ARGON(v0, v4,  v8, v12); \
    G_ARGON(v1, v5,  v9, v13); \
    G_ARGON(v2, v6, v10, v14); \
    G_ARGON(v3, v7, v11, v15); \
    G_ARGON(v0, v5, v10, v15); \
    G_ARGON(v1, v6, v11, v12); \
    G_ARGON(v2, v7,  v8, v13); \
    G_ARGON(v3, v4,  v9, v14); \
} while (0)

static void fill_block(const argon2_block *prev_block, const argon2_block *ref_block, argon2_block *next_block, int with_xor) {
    argon2_block blockR;
    argon2_block block_tmp;
    unsigned i;

    for (i = 0; i < ARGON2_QWORDS_IN_BLOCK; ++i) {
        blockR.v[i] = ref_block->v[i] ^ prev_block->v[i];
    }
    memcpy(&block_tmp, &blockR, sizeof(argon2_block));

    if (with_xor) {
        for (i = 0; i < ARGON2_QWORDS_IN_BLOCK; ++i) {
            block_tmp.v[i] ^= next_block->v[i];
        }
    }

    for (i = 0; i < 8; ++i) {
        BLAKE2_ROUND_NOMSG(
            blockR.v[16 * i +  0], blockR.v[16 * i +  1], blockR.v[16 * i +  2], blockR.v[16 * i +  3],
            blockR.v[16 * i +  4], blockR.v[16 * i +  5], blockR.v[16 * i +  6], blockR.v[16 * i +  7],
            blockR.v[16 * i +  8], blockR.v[16 * i +  9], blockR.v[16 * i + 10], blockR.v[16 * i + 11],
            blockR.v[16 * i + 12], blockR.v[16 * i + 13], blockR.v[16 * i + 14], blockR.v[16 * i + 15]
        );
    }

    for (i = 0; i < 8; ++i) {
        BLAKE2_ROUND_NOMSG(
            blockR.v[2 * i +   0], blockR.v[2 * i +   1], blockR.v[2 * i +  16], blockR.v[2 * i +  17],
            blockR.v[2 * i +  32], blockR.v[2 * i +  33], blockR.v[2 * i +  48], blockR.v[2 * i +  49],
            blockR.v[2 * i +  64], blockR.v[2 * i +  65], blockR.v[2 * i +  80], blockR.v[2 * i +  81],
            blockR.v[2 * i +  96], blockR.v[2 * i +  97], blockR.v[2 * i + 112], blockR.v[2 * i + 113]
        );
    }

    for (i = 0; i < ARGON2_QWORDS_IN_BLOCK; ++i) {
        next_block->v[i] = block_tmp.v[i] ^ blockR.v[i];
    }

    secure_wipe(&blockR, sizeof(blockR));
    secure_wipe(&block_tmp, sizeof(block_tmp));
}

static void next_addresses(argon2_block *address_block, argon2_block *input_block, const argon2_block *zero_block) {
    input_block->v[6] += 1;
    fill_block(zero_block, input_block, address_block, 0);
    fill_block(zero_block, address_block, address_block, 0);
}

static uint32_t index_alpha(
    uint32_t pass,
    uint32_t slice,
    uint32_t lane,
    uint32_t index,
    uint32_t segment_length,
    uint32_t lane_length,
    uint32_t pseudo_rand,
    uint32_t ref_lane
) {
    int same_lane = (ref_lane == lane);
    uint32_t reference_area_size;
    if (pass == 0) {
        if (slice == 0) {
            reference_area_size = index - 1;
        } else {
            if (same_lane) {
                reference_area_size = slice * segment_length + index - 1;
            } else {
                reference_area_size = slice * segment_length + ((index == 0) ? (uint32_t)(-1) : 0);
            }
        }
    } else {
        if (same_lane) {
            reference_area_size = lane_length - segment_length + index - 1;
        } else {
            reference_area_size = lane_length - segment_length + ((index == 0) ? (uint32_t)(-1) : 0);
        }
    }

    uint64_t relative_position = pseudo_rand;
    relative_position = (relative_position * relative_position) >> 32;
    relative_position = reference_area_size - 1 - ((reference_area_size * relative_position) >> 32);

    uint32_t start_position = 0;
    if (pass != 0) {
        start_position = (slice == ARGON2_SYNC_POINTS - 1) ? 0 : (slice + 1) * segment_length;
    }

    uint64_t absolute_position = (start_position + relative_position) % lane_length;
    return (uint32_t)absolute_position;
}

int whisper_argon2id_hash(
    const uint8_t *pwd, size_t pwdlen,
    const uint8_t *salt, size_t saltlen,
    const uint8_t *secret, size_t secretlen,
    const uint8_t *ad, size_t adlen,
    uint32_t t_cost,
    uint32_t m_cost_kib,
    uint32_t parallelism,
    uint8_t *out, size_t outlen
) {
    if (!out || outlen < 4 || outlen > UINT32_MAX) return -1;
    if (parallelism < 1 || parallelism > 0xFFFFFF) return -2;
    if (t_cost < 1) return -3;
    if (m_cost_kib < 8 * parallelism) return -4;
    if (pwdlen > 0 && !pwd) return -5;
    if (saltlen > 0 && !salt) return -6;
    if (secretlen > 0 && !secret) return -7;
    if (adlen > 0 && !ad) return -8;

    uint32_t memory_blocks = m_cost_kib;
    uint32_t segment_length = memory_blocks / (parallelism * ARGON2_SYNC_POINTS);
    uint32_t lane_length = segment_length * ARGON2_SYNC_POINTS;
    memory_blocks = lane_length * parallelism;

    argon2_block *memory = (argon2_block *)calloc((size_t)memory_blocks, sizeof(argon2_block));
    if (!memory) return -9;

    /* 1. Compute initial 64-byte H_0 */
    uint8_t blockhash[72];
    whisper_blake2b_state H0_state;
    blake2b_init(&H0_state, 64);
    blake2b_update_u32(&H0_state, parallelism);
    blake2b_update_u32(&H0_state, (uint32_t)outlen);
    blake2b_update_u32(&H0_state, m_cost_kib);
    blake2b_update_u32(&H0_state, t_cost);
    blake2b_update_u32(&H0_state, ARGON2_VERSION);
    blake2b_update_u32(&H0_state, ARGON2_TYPE_ID);
    blake2b_update_u32(&H0_state, (uint32_t)pwdlen);
    if (pwdlen > 0) blake2b_update(&H0_state, pwd, pwdlen);
    blake2b_update_u32(&H0_state, (uint32_t)saltlen);
    if (saltlen > 0) blake2b_update(&H0_state, salt, saltlen);
    blake2b_update_u32(&H0_state, (uint32_t)secretlen);
    if (secretlen > 0) blake2b_update(&H0_state, secret, secretlen);
    blake2b_update_u32(&H0_state, (uint32_t)adlen);
    if (adlen > 0) blake2b_update(&H0_state, ad, adlen);
    blake2b_final(&H0_state, blockhash);

    /* 2. Fill first two blocks of each lane */
    uint8_t block_bytes[ARGON2_BLOCK_SIZE];
    for (uint32_t l = 0; l < parallelism; ++l) {
        store32(blockhash + 68, l);

        store32(blockhash + 64, 0);
        blake2b_long(block_bytes, ARGON2_BLOCK_SIZE, blockhash, 72);
        for (size_t i = 0; i < ARGON2_QWORDS_IN_BLOCK; ++i) {
            memory[l * lane_length + 0].v[i] = load64(block_bytes + i * 8);
        }

        store32(blockhash + 64, 1);
        blake2b_long(block_bytes, ARGON2_BLOCK_SIZE, blockhash, 72);
        for (size_t i = 0; i < ARGON2_QWORDS_IN_BLOCK; ++i) {
            memory[l * lane_length + 1].v[i] = load64(block_bytes + i * 8);
        }
    }
    secure_wipe(blockhash, sizeof(blockhash));
    secure_wipe(block_bytes, sizeof(block_bytes));

    /* 3. Iterate passes, slices, and lanes */
    argon2_block zero_block;
    argon2_block address_block;
    argon2_block input_block;
    memset(&zero_block, 0, sizeof(zero_block));

    for (uint32_t pass = 0; pass < t_cost; ++pass) {
        for (uint32_t slice = 0; slice < ARGON2_SYNC_POINTS; ++slice) {
            for (uint32_t lane = 0; lane < parallelism; ++lane) {
                int data_independent = (pass == 0 && slice < ARGON2_SYNC_POINTS / 2);
                uint32_t starting_index = (pass == 0 && slice == 0) ? 2 : 0;

                if (data_independent) {
                    memset(&input_block, 0, sizeof(input_block));
                    input_block.v[0] = pass;
                    input_block.v[1] = lane;
                    input_block.v[2] = slice;
                    input_block.v[3] = memory_blocks;
                    input_block.v[4] = t_cost;
                    input_block.v[5] = ARGON2_TYPE_ID;
                    next_addresses(&address_block, &input_block, &zero_block);
                }

                uint32_t curr_offset = lane * lane_length + slice * segment_length + starting_index;
                uint32_t prev_offset = (curr_offset % lane_length == 0)
                    ? (curr_offset + lane_length - 1)
                    : (curr_offset - 1);

                for (uint32_t index = starting_index; index < segment_length; ++index, ++curr_offset, ++prev_offset) {
                    if (curr_offset % lane_length == 1) {
                        prev_offset = curr_offset - 1;
                    }

                    uint64_t pseudo_rand;
                    if (data_independent) {
                        uint32_t addr_idx = index % ARGON2_QWORDS_IN_BLOCK;
                        if (addr_idx == 0 && index > 0) {
                            next_addresses(&address_block, &input_block, &zero_block);
                        }
                        pseudo_rand = address_block.v[addr_idx];
                    } else {
                        pseudo_rand = memory[prev_offset].v[0];
                    }

                    uint32_t ref_lane = (uint32_t)((pseudo_rand >> 32) % parallelism);
                    if (pass == 0 && slice == 0) {
                        ref_lane = lane;
                    }

                    uint32_t ref_index = index_alpha(
                        pass, slice, lane, index,
                        segment_length, lane_length,
                        (uint32_t)(pseudo_rand & 0xFFFFFFFFULL),
                        ref_lane
                    );

                    argon2_block *ref_block = &memory[ref_lane * lane_length + ref_index];
                    argon2_block *curr_block = &memory[curr_offset];

                    fill_block(&memory[prev_offset], ref_block, curr_block, pass > 0 ? 1 : 0);
                }
            }
        }
    }

    /* 4. Finalize: XOR last column of all lanes and apply H' */
    argon2_block final_block;
    memcpy(&final_block, &memory[lane_length - 1], sizeof(argon2_block));
    for (uint32_t l = 1; l < parallelism; ++l) {
        uint32_t last_idx = l * lane_length + (lane_length - 1);
        for (size_t i = 0; i < ARGON2_QWORDS_IN_BLOCK; ++i) {
            final_block.v[i] ^= memory[last_idx].v[i];
        }
    }

    uint8_t final_bytes[ARGON2_BLOCK_SIZE];
    for (size_t i = 0; i < ARGON2_QWORDS_IN_BLOCK; ++i) {
        store64(final_bytes + i * 8, final_block.v[i]);
    }
    blake2b_long(out, outlen, final_bytes, ARGON2_BLOCK_SIZE);

    secure_wipe(&address_block, sizeof(address_block));
    secure_wipe(&input_block, sizeof(input_block));
    secure_wipe(&final_block, sizeof(final_block));
    secure_wipe(final_bytes, sizeof(final_bytes));
    secure_wipe(memory, (size_t)memory_blocks * sizeof(argon2_block));
    free(memory);
    return 0;
}

#ifndef WHISPER_ARGON2ID_H
#define WHISPER_ARGON2ID_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/// Computes RFC 9106 Argon2id (version 0x13, type = 2).
/// Returns 0 on success, non-zero on invalid parameters or allocation failure.
int whisper_argon2id_hash(
    const uint8_t *pwd, size_t pwdlen,
    const uint8_t *salt, size_t saltlen,
    const uint8_t *secret, size_t secretlen,
    const uint8_t *ad, size_t adlen,
    uint32_t t_cost,
    uint32_t m_cost_kib,
    uint32_t parallelism,
    uint8_t *out, size_t outlen
);

#ifdef __cplusplus
}
#endif

#endif
